#if LEGACY_SMARTER_CREW
using System;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace SmarterCrew
{
    internal static class CombatBehavior
    {
        private const float RetreatRange = 450f;
        private const float FiringRange = 850f;

        internal static bool Hostile(Character bot, Character target) => target != bot && HumanAIController.IsActive(target) &&
            !target.IsHandcuffed && !HumanAIController.IsFriendly(bot, target);

        internal static bool IsWeapon(Item item) => item.Condition > 0 &&
            (item.GetComponent<RangedWeapon>()?.CombatPriority > 0 || item.GetComponent<MeleeWeapon>()?.CombatPriority > 0);

        internal static bool IsEquipment(Item item) => IsWeapon(item) ||
            item.HasTag("armor".ToIdentifier()) || item.HasTag("helmet".ToIdentifier());

        internal static bool IsAmmoFor(RangedWeapon gun, Item item) => item.Condition > 0 && item != gun.Item &&
            gun.Item.GetComponents<ItemContainer>().Any(container => container.ShouldBeContained(item, out _));

        internal static bool CanFire(Character bot, RangedWeapon gun) => gun.Item.Condition > 0 &&
            (!gun.IsEmpty(bot) || bot.Inventory?.FindItem(item => IsAmmoFor(gun, item), recursive: true) != null);

        private static bool IsAutomatic(Character bot) => CrewPlugin.Active &&
            bot?.AIController is HumanAIController ai && ai.ObjectiveManager.GetOrder<CrewObjective>()?.Available == true;

        private static bool AvoidCombat(Character bot) => TaskCatalog.Role(bot) is "mechanic" or "engineer" or "medicaldoctor";

        internal static bool ShouldEngage(Character bot, Character enemy, Character[] hostiles)
        {
            if (!AvoidCombat(bot)) { return true; }
            if (bot.CurrentHull == null || enemy.CurrentHull == null ||
                bot.CurrentHull != enemy.CurrentHull && Vector2.DistanceSquared(bot.WorldPosition, enemy.WorldPosition) > 550f * 550f)
            {
                return false;
            }

            var safety = new WorkSafety(bot, SettingsStore.Current);
            var ai = (HumanAIController)bot.AIController;
            var nearby = hostiles.Where(c => c.CurrentHull == bot.CurrentHull ||
                (c.CurrentHull != null && Vector2.DistanceSquared(bot.WorldPosition, c.WorldPosition) < 550f * 550f)).ToArray();
            if (nearby.Length >= 3 && bot.Inventory?.FindItem(IsWeapon, recursive: true) != null) { return true; }
            return !ai.VisibleHulls.Any(room => room != bot.CurrentHull && room.Submarine?.TeamID == bot.TeamID &&
                room.Rect.Width > 100 && safety.RoomSafe(room) &&
                nearby.All(c => c.CurrentHull != room && Math.Abs(c.WorldPosition.X - bot.WorldPosition.X) > 60 &&
                    (Math.Sign(c.WorldPosition.X - bot.WorldPosition.X) != Math.Sign(room.WorldPosition.X - bot.WorldPosition.X) ||
                     Math.Abs(room.WorldPosition.X - bot.WorldPosition.X) < Math.Abs(c.WorldPosition.X - bot.WorldPosition.X))) &&
                safety.Evaluate(room, room, "fightintruders").allowed);
        }

        internal static void ApplyCombatPolicy(HumanAIController __instance, ref AIObjectiveCombat.CombatMode mode, Character target)
        {
            Character bot = __instance.Character;
            if (target == null || !AvoidCombat(bot) || !IsAutomatic(bot) || !Hostile(bot, target) ||
                mode is not (AIObjectiveCombat.CombatMode.Offensive or AIObjectiveCombat.CombatMode.Defensive)) { return; }
            if (!ShouldEngage(bot, target, Character.CharacterList.Where(c => Hostile(bot, c)).ToArray()))
            {
                mode = AIObjectiveCombat.CombatMode.Retreat;
            }
        }

        internal static void FavorUsableRangedWeapon(AIObjectiveCombat __instance, ItemComponent weapon, ref float __result)
        {
            if (__result > 0 && weapon is RangedWeapon gun && IsAutomatic(__instance.character) && CanFire(__instance.character, gun))
            {
                __result += 100f;
            }
        }

        internal static bool PositionForRangedCombat(AIObjectiveCombat __instance, float deltaTime)
        {
            Character bot = __instance.character;
            Character enemy = __instance.Enemy;
            if (__instance.Mode == AIObjectiveCombat.CombatMode.Retreat || enemy == null || !IsAutomatic(bot) ||
                __instance.WeaponComponent is not RangedWeapon gun || gun.IsEmpty(bot)) { return true; }

            Vector2 away = bot.WorldPosition - enemy.WorldPosition;
            float distance = away.LengthSquared();
            if (distance > FiringRange * FiringRange ||
                distance > RetreatRange * RetreatRange && !bot.CanSeeTarget(enemy)) { return true; }
            __instance.RemoveFollowTarget();
            var ai = (HumanAIController)bot.AIController;
            ai.SteeringManager.Reset();
            if (distance >= RetreatRange * RetreatRange || bot.IsClimbing || away == Vector2.Zero) { return false; }

            if (bot.AnimController.InWater)
            {
                ai.SteeringManager.SteeringManual(deltaTime, Vector2.Normalize(away));
                ai.SteeringManager.SteeringAvoid(deltaTime, 5f, 2f);
                __instance.isMoving = true;
            }
            else if (bot.CurrentHull is Hull room)
            {
                float step = Math.Sign(away.X);
                if (step < 0 && bot.WorldPosition.X > room.WorldRect.Left + 55f ||
                    step > 0 && bot.WorldPosition.X < room.WorldRect.Right - 55f)
                {
                    ai.SteeringManager.SteeringManual(deltaTime, new Vector2(step, 0));
                    ai.AutoFaceMovement = false;
                    ai.FaceTarget(enemy);
                    __instance.isMoving = true;
                }
            }
            return false;
        }
    }
}
#endif
