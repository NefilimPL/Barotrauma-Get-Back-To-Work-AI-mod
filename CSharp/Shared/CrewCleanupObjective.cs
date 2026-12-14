using Barotrauma;
using Barotrauma.Items.Components;

namespace GetBackToWork
{
    internal sealed class CrewCleanupObjective : AIObjectiveCleanupItem
    {
        public CrewCleanupObjective(Item item, Character bot, AIObjectiveManager manager, ItemContainer storage)
            : base(item, bot, manager)
        {
            PreferredContainer = storage;
        }

        public bool Delivered => !item.Removed && PreferredContainer.Inventory.Contains(item);
        public bool Carrying => !item.Removed && item.IsOwnedBy(character);

        protected override bool CheckObjectiveState() => Delivered || base.CheckObjectiveState();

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
