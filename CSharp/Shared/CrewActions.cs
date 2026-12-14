using System;
using System.Linq;
using Barotrauma;

namespace SmarterCrew
{
    internal sealed class CrewCleanupObjective : AIObjectiveCleanupItem
    {
        public CrewCleanupObjective(Item item, Character bot, AIObjectiveManager manager) : base(item, bot, manager) { }

        protected override bool CheckObjectiveState()
        {
            if (item.ParentInventory?.Owner is Character { IsDead: true })
            {
                Abandon = item.IgnoreByAI(character) || Item.DeconstructItems.Contains(item) || !item.HasAccess(character);
                return false;
            }
            return base.CheckObjectiveState();
        }
    }

    internal sealed class CrewActionObjective : AIObjective
    {
        private readonly Hull hull;
        private readonly Func<bool> action;

        public CrewActionObjective(Character bot, AIObjectiveManager manager, Hull hull, Func<bool> action)
            : base(bot, manager, 1)
        {
            this.hull = hull;
            this.action = action;
        }

        public override Identifier Identifier { get; set; } = "smartercrew_report".ToIdentifier();
        protected override bool CheckObjectiveState() => false;
        protected override void Act(float deltaTime)
        {
            if (hull == null || hull.Removed) { Abandon = true; return; }
            if (character.CurrentHull == hull) { IsCompleted = action(); return; }
            AddSubObjective(new AIObjectiveGoTo(hull, character, objectiveManager));
        }
    }

    internal static class CrewRescue
    {
        internal static void EquipPatient(AIObjective __instance)
        {
            if (__instance is not AIObjectiveRescue rescue || rescue.SourceObjective is not CrewObjective) { return; }
            var character = rescue.character;
            var patient = rescue.Target;
            CrewSettings settings = SettingsStore.Current;
            if (patient.Inventory != null && settings.EquipPatients && patient != character && !patient.Removed && !patient.IsDead &&
                patient.IsIncapacitated && character.CanInteractWith(patient) &&
                (patient.SelectedBy == null || patient.SelectedBy == character))
            {
                var safety = new WorkSafety(character, settings);
                if (safety.NeedsAir(patient.CurrentHull, out bool suit) &&
                    !(suit ? HumanAIController.HasDivingSuit(patient, settings.MinOxygen) :
                        HumanAIController.HasDivingGear(patient, settings.MinOxygen)))
                {
                    bool Useful(Item item)
                    {
                        if (item.Condition <= 0 || !WorkSafety.HasAir(item, settings.MinOxygen)) { return false; }
                        if (!suit && item.HasTag(Tags.LightDivingGear)) { return true; }
                        if (!suit && patient.OxygenAvailable < 30f && patient.CurrentHull?.LethalPressure <= 0) { return false; }
                        return item.HasTag(Tags.HeavyDivingGear) &&
                            AIObjectiveFindDivingGear.IsSuitablePressureProtection(item, Tags.HeavyDivingGear, patient);
                    }
                    var gear = patient.Inventory.AllItems.Concat(character.Inventory.AllItems)
                        .Where(i => Useful(i) && !i.OrderedToBeIgnored && !character.HasEquippedItem(i))
                        .OrderByDescending(i => !suit && i.HasTag(Tags.LightDivingGear)).FirstOrDefault();
                    if (gear == null)
                    {
                        gear = Item.ItemList.Where(i => WorkSafety.RoomOf(i) == patient.CurrentHull &&
                            i.GetRootInventoryOwner() is not Character && Useful(i) && CrewPlanner.StockIsFree(i, character) &&
                            character.CanInteractWith(i)).OrderByDescending(i => !suit && i.HasTag(Tags.LightDivingGear)).FirstOrDefault();
                    }
                    if (gear != null)
                    {
                        patient.Inventory.TryPutItem(gear, character,
                            new[] { InvSlotType.Head, InvSlotType.OuterClothes }, allowReplacingIntactLimb: false);
                    }
                }
            }
        }
    }
}
