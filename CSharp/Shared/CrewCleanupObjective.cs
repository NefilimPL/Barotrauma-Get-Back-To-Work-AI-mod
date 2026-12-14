using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;

namespace GetBackToWork
{
    internal sealed class CrewCleanupObjective : AIObjective
    {
        private readonly Item item;
        private readonly ItemContainer storage;
        private AIObjectiveGetItem pickup;
        private AIObjectiveGoTo approach;

        public CrewCleanupObjective(Item item, Character bot, AIObjectiveManager manager, ItemContainer storage)
            : base(bot, manager, 1f)
        {
            this.item = item;
            this.storage = storage;
        }

        public override Identifier Identifier { get; set; } = "cleanup item".ToIdentifier();
        public override bool KeepDivingGearOn => true;
        protected override bool RequireBothHandsAvailable => true;
        public bool Delivered => !item.Removed && storage.Inventory.Contains(item);
        public bool Carrying => !item.Removed && item.IsOwnedBy(character);

        protected override bool CheckObjectiveState() => Delivered;

        protected override void Act(float deltaTime)
        {
            if (item.Removed || item.IgnoreByAI(character) || Item.DeconstructItems.Contains(item) ||
                !CanUseStorage(storage, character) || !storage.Inventory.CanBePut(item))
            {
                Abandon = true;
                return;
            }

            if (!Carrying)
            {
                if (item.ParentInventory != null) { Abandon = true; return; }
                bool equip = !item.AllowedSlots.Contains(InvSlotType.Any);
                TryAddSubObjective(ref pickup, () => new AIObjectiveGetItem(character, item, objectiveManager, equip)
                    { MustBeSpecificItem = true }, onAbandon: () => Abandon = true);
                return;
            }

            var safety = new WorkSafety(character, SettingsStore.Current);
            if (!safety.CanWorkAt(WorkSafety.RoomOf(storage.Item), "cleanupitems"))
            {
                Abandon = true;
                return;
            }
            if (!character.CanInteractWith(storage.Item, checkLinked: false))
            {
                TryAddSubObjective(ref approach, () => new AIObjectiveGoTo(storage.Item, character, objectiveManager,
                    getDivingGearIfNeeded: false)
                {
                    requiredCondition = () => character.CanInteractWith(storage.Item, checkLinked: false),
                    AbortCondition = _ => !Carrying || !CanUseStorage(storage, character) ||
                        !safety.CanWorkAt(WorkSafety.RoomOf(storage.Item), "cleanupitems")
                }, onAbandon: () => Abandon = true);
                return;
            }

            if (storage.Inventory.TryPutItem(item, character)) { IsCompleted = true; }
            else { Abandon = true; }
        }

        public override void OnDeselected()
        {
            if (Delivered) { HumanAIController?.ReequipUnequipped(); }
            base.OnDeselected();
        }

        public static bool IsLoosePickup(Item item) =>
            item.ParentInventory == null && !item.DontCleanUp &&
            item.GetComponents<Pickable>().Any(component => component is not Door && component.CanBePicked && !component.IsAttached);

        public static bool CanUseStorage(ItemContainer storage, Character bot)
        {
            var locker = storage.Item;
            var root = locker.RootContainer ?? locker;
            return locker.Condition > 0f && !locker.IsClaimedByBallastFlora && !storage.Inventory.Locked &&
                root.GetComponent<Fabricator>() == null && root.GetComponent<Deconstructor>() == null &&
                locker.GetRootInventoryOwner() is not Character && CrewPlanner.StockIsFree(locker, bot) &&
                storage.HasRequiredItems(bot, addMessage: false);
        }

        public static double StorageScore(ItemContainer storage, Item item)
        {
            if (storage.Item == item || storage.Item.RootContainer == item ||
                !storage.ShouldBeContained(item, out bool restricted) || !storage.Inventory.CanBePut(item))
            {
                return 0;
            }

            double preference;
            if (restricted) { preference = 10; }
            else if (item.IsContainerPreferred(storage, out bool hasPreference, out bool secondary))
            {
                preference = hasPreference ? (secondary ? 2 : 5) : 1;
            }
            else if (!hasPreference) { preference = 1; }
            else if (storage.Item.HasTag(Tags.FallbackLocker)) { preference = 0.5; }
            else { return 0; }

            double distance = WorkSafety.Distance(item.WorldPosition, storage.Item.WorldPosition);
            return preference / (1 + distance / 900);
        }
    }
}
