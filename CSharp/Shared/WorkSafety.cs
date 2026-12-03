using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace SmarterCrew
{
    internal sealed class WorkSafety
    {
        private readonly Character bot;
        private readonly HumanAIController ai;
        private readonly CrewSettings settings;
        private readonly Dictionary<Hull, (bool reachable, bool air, bool suit, double distance)> paths = new();

        public WorkSafety(Character bot, CrewSettings settings)
        {
            this.bot = bot;
            ai = (HumanAIController)bot.AIController;
            this.settings = settings;
        }

        public static bool SameShip(Submarine a, Submarine b) =>
            a != null && b != null && a.TeamID == b.TeamID && !a.Info.IsOutpost && (a == b || a.GetConnectedSubs().Contains(b));

        public static Hull RoomOf(ISpatialEntity target)
        {
            return target switch
            {
                Hull hull => hull,
                Character character => character.CurrentHull,
                Item item => (item.GetRootInventoryOwner() as Character)?.CurrentHull ?? item.RootContainer?.CurrentHull ?? item.CurrentHull,
                Gap gap => gap.linkedTo.OfType<Hull>().LastOrDefault(),
                _ => null
            };
        }

        public static bool FireIn(Hull hull) => hull?.FireCount > 0;

        public bool NeedsAir(Hull room, out bool suit)
        {
            bool nativeNeed = ai.NeedsDivingGear(room, out suit);
            return nativeNeed || room == null || room.WaterPercentage >= settings.FloodPercent || room.OxygenPercentage < settings.MinOxygen;
        }

        public bool HasGear(bool suit) => suit
            ? HumanAIController.HasDivingSuit(bot, settings.MinOxygen)
            : HumanAIController.HasDivingGear(bot, settings.MinOxygen);

        public AIObjective PrepareGear(bool suit, AIObjectiveManager manager)
        {
            var gear = bot.Inventory?.FindItem(item => bot.HasEquippedItem(item) &&
                ((!suit && item.HasTag(Tags.LightDivingGear)) || (item.HasTag(Tags.HeavyDivingGear) &&
                    AIObjectiveFindDivingGear.IsSuitablePressureProtection(item, Tags.HeavyDivingGear, bot))), recursive: true);
            var container = gear?.GetComponent<ItemContainer>();
            if (container == null || HasAir(gear, settings.MinOxygen))
            {
                return new AIObjectiveFindDivingGear(bot, suit, manager);
            }
            var refill = new AIObjectiveContainItem(bot, Tags.OxygenSource, container, manager)
            {
                ConditionLevel = settings.MinOxygen,
                AllowToFindDivingGear = false,
                RemoveExistingWhenNecessary = true,
                TargetSlot = container.HasSubContainers ? container.FindSuitableSubContainerIndex(Tags.OxygenSource) : null
            };
            refill.RemoveExistingPredicate = item => item.HasTag(Tags.OxygenSource) && refill.IsInTargetSlot(item);
            return refill;
        }

        public static bool HasAir(Item item, int min) =>
            item.OwnInventory?.AllItems.Any(tank => tank.HasTag(Tags.OxygenSource) && tank.ConditionPercentage >= min) == true;

        public bool RoomSafe(Hull room) => room != null && !FireIn(room) && !NeedsAir(room, out _);

        public bool CanWorkAt(Hull room, string task)
        {
            if (room == null) { return task == "return" || task == "exploreoutside" || task == "assaultenemy"; }
            if (FireIn(room) && task != "extinguishfires" && task != "rescue") { return false; }
            if (task == "operateweapons" && !RoomSafe(room)) { return false; }
            return !NeedsAir(room, out bool suit) || HasGear(suit);
        }

        public (bool allowed, bool gear, bool suit, double distance, int danger) Evaluate(ISpatialEntity target, Hull room, string task,
            bool findRoute = true)
        {
            if (target == null) { return (true, false, false, 0, 0); }
            double distance = Distance(bot.WorldPosition, target.WorldPosition);
            if (room == null)
            {
                return task == "return" || task == "exploreoutside" || task == "assaultenemy"
                    ? (true, false, false, distance, settings.DangerPenalty)
                    : default;
            }

            bool fire = FireIn(room);
            if ((fire && task != "extinguishfires" && task != "rescue") ||
                (task == "operateweapons" && !RoomSafe(room))) { return default; }
            bool air = NeedsAir(room, out bool suit);
            if (findRoute && bot.CurrentHull != null && room != bot.CurrentHull)
            {
                if (!paths.TryGetValue(room, out var route))
                {
                    route = FindRoute(room);
                    paths.Add(room, route);
                }
                if (!route.reachable) { return default; }
                distance = Math.Max(distance, route.distance);
                air |= route.air;
                suit |= route.suit;
            }
            return (true, air && !HasGear(suit), suit, distance, fire ? settings.DangerPenalty : 0);
        }

        private (bool reachable, bool air, bool suit, double distance) FindRoute(Hull destination)
        {
            var path = ai.PathSteering?.PathFinder?.FindPath(bot.SimPosition,
                Submarine.GetRelativeSimPosition(bot, destination), bot.Submarine,
                startNodeFilter: n => n.Waypoint.CurrentHull == bot.CurrentHull,
                endNodeFilter: n => n.Waypoint.CurrentHull == destination,
                nodeFilter: n => n.Waypoint.CurrentHull != null &&
                    (n.Waypoint.CurrentHull == destination || n.Waypoint.CurrentHull == bot.CurrentHull || !FireIn(n.Waypoint.CurrentHull)),
                startHull: bot.CurrentHull);
            if (path == null || path.Unreachable) { return default; }
            Vector2 previous = bot.WorldPosition;
            double distance = 0;
            bool air = false;
            bool suit = false;
            foreach (var waypoint in path.Nodes)
            {
                distance += Distance(previous, waypoint.WorldPosition);
                previous = waypoint.WorldPosition;
                if (waypoint.CurrentHull == bot.CurrentHull) { continue; }
                air |= NeedsAir(waypoint.CurrentHull, out bool needsSuit);
                suit |= needsSuit;
            }
            distance += Distance(previous, destination.WorldPosition);
            return (true, air, suit, distance);
        }

        public static double Distance(Vector2 a, Vector2 b) =>
            Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) * 1.65;
    }
}
