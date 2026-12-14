#if LEGACY_SMARTER_CREW
using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using HarmonyLib;

namespace SmarterCrew
{
    internal static class StockPlanner
    {
        private static readonly AccessTools.FieldRef<Fabricator, System.Collections.Immutable.ImmutableDictionary<uint, FabricationRecipe>>
            Recipes = AccessTools.FieldRefAccess<Fabricator, System.Collections.Immutable.ImmutableDictionary<uint, FabricationRecipe>>("fabricationRecipes");
        private static readonly AccessTools.FieldRef<Fabricator, Dictionary<uint, int>>
            Limits = AccessTools.FieldRefAccess<Fabricator, Dictionary<uint, int>>("fabricationLimits");
        private static readonly AccessTools.FieldRef<Fabricator, FabricationRecipe>
            CurrentRecipe = AccessTools.FieldRefAccess<Fabricator, FabricationRecipe>("fabricatedItem");
        private static readonly Action<Fabricator, FabricationRecipe, Character, bool> Start =
            AccessTools.MethodDelegate<Action<Fabricator, FabricationRecipe, Character, bool>>(
                AccessTools.Method(typeof(Fabricator), "StartFabricating", new[] { typeof(FabricationRecipe), typeof(Character), typeof(bool) }));

        public static void Offer(CrewObjective crew, Submarine home, Item[] items, Item[] stations, WorkSafety safety, string key,
            Action<ISpatialEntity, Func<CrewObjective, AIObjective>, double, string, string, int, IReadOnlyList<Reservation>> offer)
        {
            Character bot = crew.character;
            CrewSettings settings = crew.Settings;
            CrewSettings.TryReadAssignments(settings.StockTargets, 1, 50, out var targets);
            if (key == TaskCatalog.Fabricate)
            {
                var supplies = items.Where(i => CountsAsStock(i) && (i.GetRootInventoryOwner() is not Character || ownerIsFriendly(i)))
                    .ToLookup(i => i.Prefab.Identifier.Value, StringComparer.OrdinalIgnoreCase);
                var availableMaterials = items.Where(i => IsMaterial(i, bot) && safety.RoomSafe(WorkSafety.RoomOf(i))).ToArray();
                var machines = stations.Where(i => i.GetComponent<Fabricator>() != null && safety.RoomSafe(i.CurrentHull) &&
                    i.IsInteractable(bot) && !UserAt(i, bot)).OrderBy(i => WorkSafety.Distance(i.WorldPosition, bot.WorldPosition)).Take(5);
                foreach (var station in machines)
                {
                    var machine = station.GetComponent<Fabricator>();
                    if (machine.IsActive || !machine.InputContainer.Inventory.IsEmpty()) { continue; }
                    foreach (var pair in targets)
                    {
                        string id = pair.Key;
                        var existing = supplies[id].ToArray();
                        if (stations.Any(i => i.GetComponent<Fabricator>() is Fabricator active &&
                            active.IsActive && CurrentRecipe(active)?.TargetItemPrefabIdentifier == id)) { continue; }
                        bool upgrade = existing.Length >= pair.Value &&
                            CrewSettings.Tokens(settings.UpgradeItems).Contains(id, StringComparer.OrdinalIgnoreCase);
                        if (existing.Length >= pair.Value && !upgrade) { continue; }
                        if (upgrade && !CrewPlanner.UpgradeDue(home, id, settings.UpgradeSeconds)) { continue; }
                        int bestQuality = existing.Select(i => i.Quality).DefaultIfEmpty(0).Max();
                        foreach (var recipe in Recipes(machine).Values.Where(r => r.TargetItemPrefabIdentifier == id)
                            .OrderByDescending(r => r.Quality ?? 0).ThenBy(r => r.RequiredTime))
                        {
                            if (!RecipeAllowed(machine, recipe, bot) ||
                                upgrade && (recipe.Amount != 1 || QualityFloor(recipe, bot) <= bestQuality)) { continue; }
                            Item[] ingredients = Ingredients(recipe, availableMaterials, bot, station);
                            if (ingredients == null) { continue; }
                            double urgency = upgrade ? -22 : existing.Length == 0 ? 11 : 0;
                            if (!upgrade && id == "weldingtool" && Gap.GapList.Any(g => WorkSafety.SameShip(g.Submarine, home) &&
                                g.Open > 0.05f && !g.IsRoomToRoom)) { urgency += 23; }
                            offer(station, c => new FabricateObjective(bot, c.objectiveManager, machine, recipe, ingredients,
                                () => StillNeeded(bot, home, id, pair.Value, upgrade, bestQuality, settings.UpgradeSeconds),
                                () => { if (upgrade) { CrewPlanner.MarkUpgrade(home, id); } }),
                                urgency, "fabrication", id, 100, ingredients.Select(i => new Reservation("item", i.ID))
                                    .Append(new Reservation("station", station.ID)).ToArray());
                            break;
                        }
                    }
                }
                bool ownerIsFriendly(Item item) => item.GetRootInventoryOwner() is Character owner && HumanAIController.IsFriendly(bot, owner);
                return;
            }

            var recyclables = CrewSettings.Tokens(settings.RecycleItems).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var usable = items.Where(i => i.ConditionPercentage > 10 && !InMachineInput(i) && recyclables.Contains(i.Prefab.Identifier.Value)
                && (i.GetRootInventoryOwner() is not Character holder || HumanAIController.IsFriendly(bot, holder)))
                .GroupBy(i => i.Prefab.Identifier.Value, StringComparer.OrdinalIgnoreCase);
            var deconstructors = stations.Where(i => i.GetComponent<Deconstructor>() is { IsActive: false } deconstructor &&
                deconstructor.InputContainer.Inventory.IsEmpty() && safety.RoomSafe(i.CurrentHull) &&
                i.IsInteractable(bot) && !UserAt(i, bot)).ToArray();
            foreach (var group in usable)
            {
                int keep = targets.TryGetValue(group.Key, out int limit) ? limit : 1;
                if (group.Count() <= keep) { continue; }
                int best = group.Max(i => i.Quality);
                foreach (var candidate in group.Where(i => i.AllowDeconstruct && i.Prefab.DeconstructItems.Length > 0 &&
                    i.GetRootInventoryOwner() is not Character && CrewPlanner.StockIsFree(i, bot) &&
                    i.OwnInventory?.IsEmpty() != false && (i.Quality < best || settings.RecycleUnneededStock))
                    .OrderBy(i => i.Quality).ThenBy(i => i.ConditionPercentage))
                {
                    var station = deconstructors.OrderBy(i => WorkSafety.Distance(i.WorldPosition, candidate.WorldPosition)).FirstOrDefault();
                    if (station == null) { break; }
                    offer(candidate, c => new RecycleObjective(bot, c.objectiveManager, station.GetComponent<Deconstructor>(),
                        candidate, () => StillSurplus(bot, home, candidate, keep, settings.RecycleUnneededStock)),
                        -4, "item", "", 75, new[] { new Reservation("station", station.ID) });
                    break;
                }
            }
        }

        public static bool UserAt(Item station, Character bot) =>
            Character.CharacterList.Any(c => c != bot && HumanAIController.IsActive(c) && c.IsAnySelectedItem(station));

        private static bool CountsAsStock(Item item) => !InMachineInput(item) &&
            (item.ConditionPercentage > 10 || item.Prefab.Identifier == "oxygentank");

        private static bool InMachineInput(Item item)
        {
            for (var inventory = item.ParentInventory; inventory?.Owner is Item container; inventory = container.ParentInventory)
            {
                if (container.GetComponent<Fabricator>()?.InputContainer.Inventory == inventory ||
                    container.GetComponent<Deconstructor>()?.InputContainer.Inventory == inventory) { return true; }
            }
            return false;
        }

        private static bool StillSurplus(Character bot, Submarine home, Item candidate, int keep, bool allowEqual)
        {
            if (candidate.Removed || candidate.ConditionPercentage <= 10 || !candidate.AllowDeconstruct ||
                candidate.Prefab.DeconstructItems.Length == 0 || candidate.OwnInventory?.IsEmpty() == false ||
                InMachineInput(candidate)) { return false; }
            var matching = Item.ItemList.Where(item => !item.Removed && item.ConditionPercentage > 10 && !InMachineInput(item) &&
                item.Prefab.Identifier == candidate.Prefab.Identifier && WorkSafety.SameShip(item.Submarine, home) &&
                (item.GetRootInventoryOwner() is not Character holder || HumanAIController.IsFriendly(bot, holder))).ToArray();
            return matching.Length > keep && (allowEqual || matching.Any(item => item.Quality > candidate.Quality));
        }

        private static bool IsMaterial(Item item, Character bot) =>
            CrewPlanner.StockIsFree(item, bot) && item.GetComponent<Pickable>() != null &&
            item.OwnInventory?.IsEmpty() != false && item.RootContainer?.GetComponent<Fabricator>() == null &&
            item.RootContainer?.GetComponent<Deconstructor>() == null;

        private static int QualityFloor(FabricationRecipe recipe, Character bot)
        {
            if (recipe.Quality.HasValue) { return recipe.Quality.Value; }
            if (recipe.TargetItem.ConfigElement.GetChildElement("Quality") == null || bot.Info == null) { return 0; }
            var tags = recipe.TargetItem.Tags.Append(recipe.TargetItemPrefabIdentifier).Distinct();
            return Math.Clamp((int)(bot.GetStatValue(StatTypes.IncreaseFabricationQuality, includeSaved: false) +
                tags.Sum(tag => bot.Info.GetSavedStatValue(StatTypes.IncreaseFabricationQuality, tag))), 0, 3);
        }

        private static bool StillNeeded(Character bot, Submarine home, string id, int target, bool upgrade, int bestQuality, int interval)
        {
            var relevant = Item.ItemList.Where(i => !i.Removed && WorkSafety.SameShip(i.Submarine, home)).ToArray();
            if (relevant.Any(i => i.GetComponent<Fabricator>() is Fabricator machine && machine.IsActive &&
                CurrentRecipe(machine)?.TargetItemPrefabIdentifier == id)) { return false; }
            var matching = relevant.Where(i => CountsAsStock(i) && i.Prefab.Identifier == id &&
                (i.GetRootInventoryOwner() is not Character owner || HumanAIController.IsFriendly(bot, owner))).ToArray();
            return upgrade
                ? CrewPlanner.UpgradeDue(home, id, interval) && matching.Length >= target && matching.Max(i => i.Quality) <= bestQuality
                : matching.Length < target;
        }

        private static Item[] Ingredients(FabricationRecipe recipe, Item[] materials, Character bot, Item station)
        {
            var chosen = new HashSet<Item>();
            foreach (var requirement in recipe.RequiredItems.OrderBy(r => r.ItemPrefabs.Count()).ThenByDescending(r => r.Amount))
            {
                var matching = materials.Where(i => !chosen.Contains(i) && requirement.MatchesItem(i) &&
                    requirement.IsConditionSuitable(i.ConditionPercentage))
                    .OrderBy(i => WorkSafety.Distance(i.WorldPosition, station.WorldPosition) +
                        WorkSafety.Distance(i.WorldPosition, bot.WorldPosition))
                    .Take(requirement.Amount).ToArray();
                if (matching.Length != requirement.Amount) { return null; }
                chosen.UnionWith(matching);
            }
            return chosen.ToArray();
        }

        public static bool RecipeAllowed(Fabricator machine, FabricationRecipe recipe, Character bot) =>
            recipe.RequiredMoney == 0 && !recipe.HideForNonTraitors && !machine.MissingRequiredRecipe(recipe, bot) &&
            (!Limits(machine).TryGetValue(recipe.RecipeHash, out int limit) || limit > 0) &&
            recipe.Amount <= 50 && (recipe.OutCondition > 0.1f || recipe.TargetItemPrefabIdentifier == "oxygentank") &&
            machine.OutputContainer.Inventory.CanProbablyBePut(recipe.TargetItem);

        public static bool Begin(Fabricator machine, FabricationRecipe recipe, Character bot)
        {
            if (machine.IsActive || !RecipeAllowed(machine, recipe, bot)) { return false; }
            machine.AmountToFabricate = 1;
            Start(machine, recipe, bot, true);
            return machine.IsActive;
        }
    }

    internal sealed class FabricateObjective : AIObjective
    {
        private readonly Fabricator machine;
        private readonly FabricationRecipe recipe;
        private readonly Item[] ingredients;
        private readonly Func<bool> stillNeeded;
        private readonly Action started;

        public FabricateObjective(Character bot, AIObjectiveManager manager, Fabricator machine, FabricationRecipe recipe,
            Item[] ingredients, Func<bool> stillNeeded, Action started) : base(bot, manager, 1)
        {
            this.machine = machine;
            this.recipe = recipe;
            this.ingredients = ingredients;
            this.stillNeeded = stillNeeded;
            this.started = started;
        }

        public override Identifier Identifier { get; set; } = TaskCatalog.Fabricate.ToIdentifier();
        protected override bool CheckObjectiveState() => false;
        protected override void Act(float deltaTime)
        {
            var safety = new WorkSafety(character, SettingsStore.Current);
            if (!stillNeeded() || machine.Item.Removed || machine.IsActive || StockPlanner.UserAt(machine.Item, character) ||
                !safety.RoomSafe(machine.Item.CurrentHull) || !machine.InputContainer.Inventory.IsEmpty())
            {
                Abandon = true;
                return;
            }

            var missing = ingredients.FirstOrDefault(i => i.GetRootInventoryOwner() != character);
            if (missing != null)
            {
                if (!CrewPlanner.StockIsFree(missing, character) || !safety.RoomSafe(WorkSafety.RoomOf(missing)))
                {
                    Abandon = true;
                    return;
                }
                AddSubObjective(new AIObjectiveGetItem(character, missing, objectiveManager, equip: false) { MustBeSpecificItem = true });
                return;
            }

            if (!character.CanInteractWith(machine.Item))
            {
                AddSubObjective(new AIObjectiveGoTo(machine.Item, character, objectiveManager, getDivingGearIfNeeded: false));
                return;
            }

            var inventory = machine.InputContainer.Inventory;
            var moved = new List<Item>();
            foreach (var material in ingredients)
            {
                if (!CrewPlanner.StockIsFree(material, character) || !inventory.TryPutItem(material, character))
                {
                    Restore();
                    Abandon = true;
                    return;
                }
                moved.Add(material);
            }
            if (!StockPlanner.Begin(machine, recipe, character))
            {
                Restore();
                Abandon = true;
                return;
            }
            started();
            IsCompleted = true;

            void Restore()
            {
                foreach (Item item in moved)
                {
                    if (!character.Inventory.TryPutItem(item, character, CharacterInventory.AnySlot)) { item.Drop(character); }
                }
            }
        }
    }

    internal sealed class RecycleObjective : AIObjective
    {
        private readonly Deconstructor machine;
        private readonly Item item;
        private readonly Func<bool> stillSurplus;

        public RecycleObjective(Character bot, AIObjectiveManager manager, Deconstructor machine, Item item, Func<bool> stillSurplus)
            : base(bot, manager, 1)
        {
            this.machine = machine;
            this.item = item;
            this.stillSurplus = stillSurplus;
        }

        public override Identifier Identifier { get; set; } = TaskCatalog.Recycle.ToIdentifier();
        protected override bool CheckObjectiveState() => false;
        protected override void Act(float deltaTime)
        {
            var safety = new WorkSafety(character, SettingsStore.Current);
            var inventory = machine.InputContainer.Inventory;
            if (machine.Item.Removed || !safety.RoomSafe(machine.Item.CurrentHull) || !stillSurplus() || machine.IsActive ||
                !inventory.IsEmpty() || StockPlanner.UserAt(machine.Item, character) || !CrewPlanner.StockIsFree(item, character))
            {
                Abandon = true;
                return;
            }
            if (item.GetRootInventoryOwner() != character)
            {
                AddSubObjective(new AIObjectiveGetItem(character, item, objectiveManager, equip: false) { MustBeSpecificItem = true });
                return;
            }
            if (!character.CanInteractWith(machine.Item))
            {
                AddSubObjective(new AIObjectiveGoTo(machine.Item, character, objectiveManager, getDivingGearIfNeeded: false));
                return;
            }
            if (!inventory.TryPutItem(item, character))
            {
                Abandon = true;
                return;
            }
            machine.SetActive(true, character, createNetworkEvent: true);
            IsCompleted = true;
        }
    }
}
#endif
