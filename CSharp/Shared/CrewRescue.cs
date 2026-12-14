using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;

namespace GetBackToWork
{
    internal sealed class CrewMedicalScan
    {
        private readonly ILookup<Identifier, Item> supplies;
        private readonly Dictionary<Character, Treatment> treatments = new();

        public CrewMedicalScan(Item[] items)
        {
            supplies = items.Where(item => item.Condition > 0).ToLookup(item => item.Prefab.Identifier);
        }

        public Treatment For(Character patient)
        {
            if (treatments.TryGetValue(patient, out var treatment)) { return treatment; }
            var suitability = new Dictionary<Identifier, float>();
            patient.CharacterHealth.GetSuitableTreatments(suitability, patient, checkTreatmentSuggestionThreshold: false,
                predictFutureDuration: 10f);
            var ids = suitability.Where(pair => pair.Value > 0).Select(pair => pair.Key).ToHashSet();
            treatment = new Treatment(patient, ids, ids.SelectMany(id => supplies[id]).ToArray());
            treatments.Add(patient, treatment);
            return treatment;
        }

        internal sealed record Treatment(Character Patient, HashSet<Identifier> Medicines, Item[] Sources)
        {
            private bool IsUsable(Item item) => !item.Removed && item.Condition > 0 && !item.OrderedToBeIgnored &&
                Medicines.Contains(item.Prefab.Identifier);

            private bool EquippedOrCarried(Character bot) =>
                AIObjectiveRescue.FindMedicalItem(bot.Inventory, IsUsable) != null;

            public bool HasMedicine(Character bot) => EquippedOrCarried(bot) || Patient.IsIncapacitated && EquippedOrCarried(Patient);

            public bool HasAccessibleMedicine(Character bot) => Sources.Any(item => IsUsable(item) && CrewPlanner.StockIsFree(item, bot));

            public Hull[] FindDestinations(Character bot, Character patient, Hull[] rooms, Character[] characters, WorkSafety safety)
            {
                var medics = characters.Where(medic => medic != bot && medic != patient && medic.IsMedic &&
                    medic.TeamID == bot.TeamID && !medic.IsDead && !medic.IsIncapacitated && medic.CurrentHull != null &&
                    (medic.IsPlayer || medic.AIController is HumanAIController ai &&
                        (!ai.ObjectiveManager.HasOrder<CrewObjective>() ||
                         SettingsStore.Current.IsAllowed("rescue", TaskCatalog.Role(medic)))))
                    .Select(medic => medic.CurrentHull);
                var stocked = Sources.Where(item => IsUsable(item) && item.GetRootInventoryOwner() is not Character &&
                    CrewPlanner.StockIsFree(item, bot)).Select(WorkSafety.RoomOf);
                var destinations = medics.Concat(stocked).Where(room => room != null).ToHashSet();
                if (destinations.Contains(patient.CurrentHull) && safety.RoomSafe(patient.CurrentHull)) { return Array.Empty<Hull>(); }
                var safeRooms = rooms.Where(room => room != patient.CurrentHull && safety.RoomSafe(room));
                if (safety.RoomSafe(patient.CurrentHull))
                {
                    safeRooms = safeRooms.Where(destinations.Contains);
                }
                return safeRooms.OrderByDescending(destinations.Contains)
                    .ThenBy(room => WorkSafety.Distance(patient.WorldPosition, room.WorldPosition)).Take(5).ToArray();
            }
        }
    }

    internal static class CrewRescue
    {
        public static bool HasProtection(Character character, bool suit, int minAir) => suit
            ? HumanAIController.HasDivingSuit(character, minAir)
            : HumanAIController.HasDivingGear(character, minAir);

        private static bool Fits(Item item, Character wearer, bool suit) =>
            item.Condition > 0 && !item.Removed && !item.OrderedToBeIgnored &&
            (!suit && item.HasTag(Tags.LightDivingGear) || item.HasTag(Tags.HeavyDivingGear) &&
             AIObjectiveFindDivingGear.IsSuitablePressureProtection(item, Tags.HeavyDivingGear, wearer));

        private static InvSlotType Slot(Item item) => item.HasTag(Tags.HeavyDivingGear) ? InvSlotType.OuterClothes : InvSlotType.Head;

        internal static Item FindTank(Character rescuer, Character patient, Item[] tanks, int minAir, bool localOnly) =>
            tanks.Where(item => !item.Removed && !item.OrderedToBeIgnored && item.ConditionPercentage >= minAir &&
                    item.Container?.HasTag(Tags.DivingGear) != true &&
                    (item.GetRootInventoryOwner() == patient || CrewPlanner.StockIsFree(item, rescuer)) &&
                    (!localOnly || item.GetRootInventoryOwner() == rescuer || item.GetRootInventoryOwner() == patient ||
                     rescuer.CanInteractWith(item)))
                .OrderBy(item => WorkSafety.Distance(rescuer.WorldPosition, item.WorldPosition)).FirstOrDefault();

        internal static IEnumerable<Item> PatientGear(Character rescuer, Character patient, Item[] gear, bool suit,
            int minAir, bool allowEmpty, bool localOnly)
        {
            var available = (rescuer.Inventory?.AllItems ?? Enumerable.Empty<Item>())
                .Concat(patient.Inventory?.AllItems ?? Enumerable.Empty<Item>()).Concat(gear).Distinct();
            return available.Where(item => Fits(item, patient, suit) &&
                    (allowEmpty || WorkSafety.HasAir(item, minAir)) &&
                    (item.GetRootInventoryOwner() == patient || CrewPlanner.StockIsFree(item, rescuer)) &&
                    (item.GetRootInventoryOwner() != rescuer || !rescuer.HasEquippedItem(item)) &&
                    (!localOnly || item.GetRootInventoryOwner() is Character || rescuer.CanInteractWith(item)))
                .OrderByDescending(item => WorkSafety.HasAir(item, minAir))
                .ThenBy(item => WorkSafety.Distance(rescuer.WorldPosition, item.WorldPosition));
        }

        internal static Item ReplacementSuit(Character rescuer, Item[] gear, int minAir) =>
            gear.Where(item => Fits(item, rescuer, suit: true) && WorkSafety.HasAir(item, minAir) &&
                    !rescuer.HasEquippedItem(item) && CrewPlanner.StockIsFree(item, rescuer))
                .OrderBy(item => WorkSafety.Distance(rescuer.WorldPosition, item.WorldPosition)).FirstOrDefault();

        public static bool CanEquip(Character rescuer, Character patient, Item[] gear, Item[] tanks, bool suit)
        {
            if (rescuer == patient || patient.Inventory == null) { return false; }
            int minAir = SettingsStore.Current.MinOxygen;
            bool hasTank = FindTank(rescuer, patient, tanks, minAir, localOnly: false) != null;
            if (PatientGear(rescuer, patient, gear, suit, minAir, hasTank, localOnly: false).Any()) { return true; }
            return !suit && rescuer.Inventory?.AllItems.Any(item => rescuer.HasEquippedItem(item) &&
                item.HasTag(Tags.LightDivingGear) && WorkSafety.HasAir(item, minAir)) == true &&
                ReplacementSuit(rescuer, gear, minAir) != null;
        }

        public static bool TryEquip(Character rescuer, Character patient, Item gear, Item tank, bool suit, int minAir)
        {
            if (!Fits(gear, patient, suit) || !patient.IsIncapacitated || !rescuer.CanInteractWith(patient)) { return false; }
            if (!WorkSafety.HasAir(gear, minAir))
            {
                var container = gear.OwnInventory;
                if (container == null || tank == null) { return false; }
                foreach (var empty in container.AllItems.Where(item => item.HasTag(Tags.OxygenSource) &&
                    item.ConditionPercentage < minAir).ToArray())
                {
                    empty.Drop(rescuer);
                }
                if (!container.TryPutItem(tank, rescuer)) { return false; }
            }
            return patient.Inventory.TryPutItem(gear, rescuer, new[] { Slot(gear) }, allowReplacingIntactLimb: false);
        }
    }

    internal sealed class CrewAidObjective : AIObjective
    {
        private readonly Character patient;
        private readonly Item[] gear;
        private readonly Item[] tanks;
        private Item spareMask;
        private AIObjectiveGetItem fetch;
        private AIObjectiveGoTo approach;

        public CrewAidObjective(CrewObjective root, Character patient, Item[] gear, Item[] tanks)
            : base(root.character, root.objectiveManager, 1)
        {
            this.patient = patient;
            this.gear = gear;
            this.tanks = tanks;
        }

        public override Identifier Identifier { get; set; } = TaskCatalog.Gear.ToIdentifier();
        public override bool KeepDivingGearOn => true;
        protected override bool CheckObjectiveState() => IsCompleted;

        protected override void Act(float deltaTime)
        {
            var settings = SettingsStore.Current;
            var safety = new WorkSafety(character, settings);
            if (patient.Removed || patient.IsDead || !patient.IsIncapacitated ||
                !safety.NeedsAir(patient.CurrentHull, out bool suit)) { IsCompleted = true; return; }
            if (!safety.CanWorkAt(patient.CurrentHull, TaskCatalog.Gear)) { Abandon = true; return; }
            if (CrewRescue.HasProtection(patient, suit, settings.MinOxygen)) { IsCompleted = true; return; }
            if (patient.SelectedBy is Character other && other != character) { Abandon = true; return; }

            int minAir = settings.MinOxygen;
            var localTank = CrewRescue.FindTank(character, patient, tanks, minAir, localOnly: true);
            var ready = CrewRescue.PatientGear(character, patient, gear, suit, minAir, localTank != null, localOnly: true).FirstOrDefault();
            if (ready != null && !character.CanInteractWith(patient))
            {
                TryAddSubObjective(ref approach, () => new AIObjectiveGoTo(patient, character, objectiveManager,
                    getDivingGearIfNeeded: false) { CloseEnough = 80f }, onAbandon: () => Abandon = true);
                return;
            }
            if (ready != null && CrewRescue.TryEquip(character, patient, ready, localTank, suit, minAir))
            {
                IsCompleted = true;
                return;
            }

            if (!suit)
            {
                spareMask ??= character.Inventory?.AllItems.FirstOrDefault(item => character.HasEquippedItem(item) &&
                    item.HasTag(Tags.LightDivingGear) && WorkSafety.HasAir(item, minAir));
                if (spareMask != null && safety.HasGear(suit: true) && character.CanInteractWith(patient) &&
                    CrewRescue.TryEquip(character, patient, spareMask, null, suit, minAir))
                {
                    IsCompleted = true;
                    return;
                }
                if (spareMask != null && !safety.HasGear(suit: true))
                {
                    var replacement = CrewRescue.ReplacementSuit(character, gear, minAir);
                    if (replacement != null) { Fetch(replacement, equip: true); return; }
                }
            }

            var tank = localTank ?? CrewRescue.FindTank(character, patient, tanks, minAir, localOnly: false);
            var supply = CrewRescue.PatientGear(character, patient, gear, suit, minAir, tank != null, localOnly: false)
                .FirstOrDefault(item => item.GetRootInventoryOwner() is not Character &&
                    safety.CanWorkAt(WorkSafety.RoomOf(item), TaskCatalog.Gear));
            if (supply != null) { Fetch(supply, equip: false); return; }
            if (localTank == null && tank != null && tank.GetRootInventoryOwner() is not Character)
            {
                Fetch(tank, equip: false);
                return;
            }
            if (!character.CanInteractWith(patient))
            {
                TryAddSubObjective(ref approach, () => new AIObjectiveGoTo(patient, character, objectiveManager,
                    getDivingGearIfNeeded: false) { CloseEnough = 80f }, onAbandon: () => Abandon = true);
                return;
            }
            Abandon = true;
        }

        private void Fetch(Item item, bool equip)
        {
            var safety = new WorkSafety(character, SettingsStore.Current);
            if (!safety.CanWorkAt(WorkSafety.RoomOf(item), TaskCatalog.Gear)) { Abandon = true; return; }
            TryAddSubObjective(ref fetch, () => new AIObjectiveGetItem(character, item, objectiveManager, equip)
            { MustBeSpecificItem = true }, onAbandon: () => Abandon = true);
        }
    }

    internal sealed class CrewEvacuateObjective : AIObjective
    {
        private readonly Character patient;
        private readonly Hull[] destinations;
        private Hull destination;
        private AIObjectiveGoTo move;

        public CrewEvacuateObjective(CrewObjective root, Character patient, Hull[] destinations)
            : base(root.character, root.objectiveManager, 1)
        {
            this.patient = patient;
            this.destinations = destinations;
        }

        public override Identifier Identifier { get; set; } = TaskCatalog.Evacuate.ToIdentifier();
        public override bool KeepDivingGearOn => true;
        public override bool ForceRun => true;
        protected override bool CheckObjectiveState() => destination != null && patient.CurrentHull == destination;

        protected override void Act(float deltaTime)
        {
            var safety = new WorkSafety(character, SettingsStore.Current);
            if (patient.IsDead || patient.Removed || !patient.IsIncapacitated ||
                !safety.CanWorkAt(patient.CurrentHull, TaskCatalog.Evacuate) ||
                patient.SelectedBy is Character other && other != character)
            {
                Abandon = true;
                return;
            }
            if (CheckObjectiveState()) { IsCompleted = true; return; }
            if (!character.CanInteractWith(patient))
            {
                GoTo(patient);
                return;
            }
            destination = destinations.FirstOrDefault(room => !room.Removed && safety.CanDragTo(room, patient));
            if (destination == null) { Abandon = true; return; }
            character.SelectCharacter(patient);
            GoTo(destination);
        }

        private void GoTo(ISpatialEntity target)
        {
            var route = new WorkSafety(character, SettingsStore.Current);
            TryAddSubObjective(ref move, () => new AIObjectiveGoTo(target, character, objectiveManager,
                getDivingGearIfNeeded: false)
            {
                CloseEnough = 65f,
                ExtraNodeFilter = node => route.IsDragRouteRoom(node.Waypoint.CurrentHull, target is Hull ? patient : null),
                AbortCondition = _ =>
                {
                    var safety = new WorkSafety(character, SettingsStore.Current);
                    return patient.Removed || patient.IsDead || !patient.IsIncapacitated ||
                        !safety.CanWorkAt(character.CurrentHull, TaskCatalog.Evacuate) ||
                        destination != null && !safety.RoomSafe(destination);
                }
            }, onCompleted: () => RemoveSubObjective(ref move), onAbandon: () => Abandon = true);
        }

        public override void OnDeselected()
        {
            if (character.SelectedCharacter == patient) { character.DeselectCharacter(); }
            base.OnDeselected();
        }
    }
}
