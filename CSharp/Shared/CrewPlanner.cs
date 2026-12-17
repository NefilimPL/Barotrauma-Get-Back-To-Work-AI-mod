using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace GetBackToWork
{
    internal readonly record struct WorkKey(string Task, ushort Target, string Variant = "");
    internal readonly record struct Reservation(string Resource, ushort Target, string Variant = "");

    internal enum WorkPriority { Background, Routine, Important, Emergency }

    internal sealed record Work(WorkKey Key, Reservation Reserve, ISpatialEntity Target, Hull Room,
        Func<CrewObjective, AIObjective> Create, double Score, WorkPriority Priority, bool NeedsGear, bool NeedsSuit,
        int TimeLimit, IReadOnlyList<Reservation> OtherReservations, Func<bool> StillNeeded);

    internal static class CrewPlanner
    {
        private const float ReactorRefuelThreshold = 5f;
        private const float MinimumFuelGain = 5f;
        private const float TurretManningRangeMeters = 200f;

        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static GameSession session;
        private static double nextScan;
        private static double lastScan;
        private static double lastPlanningTick = double.NegativeInfinity;
        private static PlanningScan pending;
        private static readonly Dictionary<(Character, WorkKey), double> cooldowns = new();
        public static double Now => clock.Elapsed.TotalSeconds;
        public static void Invalidate() => nextScan = Math.Min(nextScan, lastScan + 0.25);

        public static void SettingsChanged()
        {
            pending = null;
            nextScan = 0;
        }

        public static void Clear()
        {
            foreach (var bot in Character.CharacterList)
            {
                if (bot.AIController is not HumanAIController ai) { continue; }
                foreach (var order in ai.ObjectiveManager.CurrentOrders)
                {
                    if (order.Objective is CrewObjective crew) { crew.Assign(null); }
                }
            }
            session = null;
            nextScan = 0;
            lastScan = double.NegativeInfinity;
            lastPlanningTick = double.NegativeInfinity;
            pending = null;
            cooldowns.Clear();
        }

        public static void SkipTemporarily(CrewObjective order, Work work)
        {
            if (work == null) { return; }
            cooldowns[(order.character, work.Key)] = Now + 18;
            order.Assign(null);
            Invalidate();
        }

        public static void Finished(CrewObjective order, Work work)
        {
            if (work == null) { return; }
            cooldowns[(order.character, work.Key)] = Now + 8;
            order.Assign(null);
            Invalidate();
        }

        private sealed record Ship(HashSet<Submarine> Subs, Hull[] Hulls, Gap[] Gaps,
            Item[] Repairs, Item[] LooseItems, Item[] StockEquipment, Item[] Fuel, Item[] WeldingFuel, Item[] Reactors, Item[] Pumps, Item[] Batteries,
            Item[] Loadable, Item[] Deconstruction, Item[] Planters, Item[] Turrets, Item[] Gear, Item[] Air, CrewMedicalScan Medical)
        {
            public readonly Dictionary<Item, (ItemContainer Storage, double Score)[]> CleanupDestinations = new();
        }

        private sealed record Candidate(CrewObjective Crew, Work Work, WorkSafety Safety, bool CanGetGear, bool CanGetSuit,
            ItemContainer Destination, Func<bool> CanStart);

        private sealed record PlanningScan(CrewObjective[] Crew, Character[] Characters, Item[] Items, Hull[] Hulls, Gap[] Gaps, AITarget[] Noises)
        {
            public readonly Dictionary<Submarine, Ship> Ships = new();
            public readonly List<Candidate> Candidates = new();
            public int NextBot;
            public IEnumerator<Candidate> Ranked;
            public readonly HashSet<CrewObjective> Assigned = new();
        }

        public static void Update()
        {
            var current = GameMain.GameSession;
            if (session != current)
            {
                Clear();
                session = current;
            }
            double now = Now;
            if (session == null || lastPlanningTick == Timing.TotalTime || pending == null && now < nextScan) { return; }
            lastPlanningTick = Timing.TotalTime;
            if (pending == null)
            {
                lastScan = now;
                nextScan = now + SettingsStore.Current.ScanSeconds;
                foreach (var key in cooldowns.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray())
                {
                    cooldowns.Remove(key);
                }
                var bots = Character.CharacterList.ToArray();
                var active = bots.Where(bot => bot.AIController is HumanAIController)
                    .SelectMany(bot => ((HumanAIController)bot.AIController).ObjectiveManager.CurrentOrders)
                    .Select(order => order.Objective).OfType<CrewObjective>().Where(crew => crew.Available).ToArray();
                if (active.Length == 0) { return; }
                pending = new PlanningScan(active, bots, Item.ItemList.Where(item => !item.Removed && item.Submarine != null).ToArray(),
                    Hull.HullList.Where(hull => !hull.Removed).ToArray(),
                    Gap.GapList.Where(gap => !gap.Removed && !gap.IsRoomToRoom && gap.Open > 0.01f).ToArray(),
                    AITarget.List.Where(noise => noise.SoundRange > 0f && noise.Entity is Item item &&
                        item.HasTag(Tags.ProvocativeToHumanAI) && !noise.ShouldBeIgnored()).ToArray());
            }

            var scan = pending;
            int batchEnd = Math.Min(scan.NextBot + 3, scan.Crew.Length);
            while (scan.NextBot < batchEnd)
            {
                var crew = scan.Crew[scan.NextBot++];
                if (!crew.Available) { continue; }
                Character bot = crew.character;
                Submarine home = bot.Submarine?.TeamID == bot.TeamID && !bot.Submarine.Info.IsOutpost
                    ? bot.Submarine : crew.OrderGiver?.Submarine;
                if (home == null || home.TeamID != bot.TeamID || home.Info.IsOutpost) { home = Submarine.MainSub; }
                if (home == null || home.TeamID != bot.TeamID) { continue; }
                if (!scan.Ships.TryGetValue(home, out Ship ship))
                {
                    var subs = home.GetConnectedSubs().Append(home).Where(sub => sub.TeamID == home.TeamID && !sub.Info.IsOutpost).ToHashSet();
                    var onboard = scan.Items.Where(i => subs.Contains(i.Submarine)).ToArray();
                    ship = new Ship(subs, scan.Hulls.Where(h => subs.Contains(h.Submarine)).ToArray(),
                        scan.Gaps.Where(g => subs.Contains(g.Submarine)).ToArray(),
                        onboard.Where(i => !i.IsFullCondition && i.Repairables.Any()).ToArray(),
                        onboard.Where(CrewCleanupObjective.IsLoosePickup).ToArray(),
                        onboard.Where(i => i.HasTag("weapon".ToIdentifier()) || i.HasTag("weldingequipment".ToIdentifier())).ToArray(),
                        onboard.Where(i => i.HasTag(Tags.ReactorFuel) && i.Condition > 0).ToArray(),
                        onboard.Where(i => i.HasTag(Tags.WeldingFuel) && i.Condition > 0).ToArray(),
                        onboard.Where(i => i.GetComponent<ReactorBase>() != null).ToArray(),
                        onboard.Where(i => i.GetComponent<Pump>() != null).ToArray(),
                        onboard.Where(i => i.GetComponent<PowerContainer>() is { OutputDisabled: false }).ToArray(),
                        onboard.Where(i => i.GetComponent<ItemContainer>() != null).ToArray(),
                        Item.DeconstructItems.Where(i => subs.Contains(i.Submarine)).ToArray(),
                        onboard.Where(i => i.GetComponent<Planter>() != null).ToArray(),
                        onboard.Where(i => i.GetComponent<Turret>() != null).ToArray(),
                        onboard.Where(i => i.HasTag(Tags.LightDivingGear) || i.HasTag(Tags.HeavyDivingGear)).ToArray(),
                        onboard.Where(i => i.HasTag(Tags.OxygenSource)).ToArray(), new CrewMedicalScan(onboard));
                    foreach (var sub in subs) { scan.Ships[sub] = ship; }
                }
                BuildCandidates(crew, home, ship, scan.Characters, scan.Noises, scan.Candidates);
            }
            if (scan.NextBot < scan.Crew.Length) { return; }
            if (AssignCandidates(scan)) { pending = null; }
        }

        private static bool AssignCandidates(PlanningScan scan)
        {
            var reserved = new HashSet<Reservation>();
            foreach (var crew in scan.Crew)
            {
                if (!crew.Available || crew.Work is not Work work) { continue; }
                reserved.Add(work.Reserve);
                reserved.UnionWith(work.OtherReservations);
            }
            scan.Ranked ??= scan.Candidates.OrderByDescending(p => p.Work.Priority).ThenByDescending(p => p.Work.Score)
                .ThenBy(p => p.Crew.character.ID).ThenBy(p => p.Work.Key.Target).GetEnumerator();
            int remainingRoutes = 8;
            int remainingCandidates = 128;
            while (remainingRoutes > 0 && remainingCandidates-- > 0)
            {
                if (!scan.Ranked.MoveNext())
                {
                    scan.Ranked.Dispose();
                    return true;
                }
                var pick = scan.Ranked.Current;
                var previous = pick.Crew.Work;
                Work work = pick.Work;
                if (scan.Assigned.Contains(pick.Crew) || !pick.Crew.Available || !pick.Crew.Settings.IsAllowed(work.Key.Task, TaskCatalog.Role(pick.Crew.character)) || work.Target is Entity { Removed: true } ||
                    !pick.Crew.CanTakeWork(work.Priority) || cooldowns.ContainsKey((pick.Crew.character, work.Key)) ||
                    (reserved.Contains(work.Reserve) && previous?.Reserve != work.Reserve) ||
                    work.OtherReservations.Any(r => reserved.Contains(r) && previous?.OtherReservations.Contains(r) != true)) { continue; }
                if (pick.CanStart?.Invoke() == false || work.StillNeeded?.Invoke() == false) { continue; }
                if (previous?.Key == work.Key && previous.OtherReservations.SequenceEqual(work.OtherReservations))
                {
                    scan.Assigned.Add(pick.Crew);
                    pick.Crew.Promote(work.Priority);
                    continue;
                }
                remainingRoutes -= pick.Destination == null ? 1 : 2;
                var path = pick.Safety.Evaluate(work.Room == null ? null : work.Target, work.Room, work.Key.Task);
                if (!path.allowed) { continue; }
                bool needsGear = path.gear;
                bool needsSuit = path.suit;
                if (pick.Destination is ItemContainer destination)
                {
                    var destinationPath = pick.Safety.Evaluate(destination.Item, WorkSafety.RoomOf(destination.Item), work.Key.Task);
                    if (!destinationPath.allowed || work.Key.Task == "cleanupitems" && destinationPath.gear) { continue; }
                    needsGear |= destinationPath.gear;
                    needsSuit |= destinationPath.suit;
                }
                if (needsGear && !(needsSuit ? pick.CanGetSuit : pick.CanGetGear)) { continue; }
                if (previous != null)
                {
                    reserved.Remove(previous.Reserve);
                    reserved.ExceptWith(previous.OtherReservations);
                }
                reserved.Add(work.Reserve);
                reserved.UnionWith(work.OtherReservations);
                scan.Assigned.Add(pick.Crew);
                pick.Crew.Assign(work with { NeedsGear = needsGear, NeedsSuit = needsSuit });
            }
            return false;
        }

        private static void BuildCandidates(CrewObjective crew, Submarine home, Ship ship, Character[] characters,
            AITarget[] noises, List<Candidate> picks)
        {
            if (!crew.CanTakeWork(WorkPriority.Emergency)) { return; }
            Character bot = crew.character;
            bool IsOurs(Submarine sub) => sub != null && ship.Subs.Contains(sub);
            var hulls = ship.Hulls;
            string role = TaskCatalog.Role(bot);
            var hostiles = characters.Where(enemy => Hostile(bot, enemy)).ToArray();
            var unsafeHulls = hostiles.Where(enemy => enemy.CurrentHull != null).Select(enemy => enemy.CurrentHull).ToHashSet();
            var safety = new WorkSafety(bot, crew.Settings, unsafeHulls);
            bool IsFree(Item i) => StockIsFree(i, bot);
            bool canGetAir = ship.Air.Any(i => i.ConditionPercentage >= crew.Settings.MinOxygen && IsFree(i));
            bool canGetSuit = canGetAir && ship.Gear.Any(i => i.Condition > 0 && i.HasTag(Tags.HeavyDivingGear) && IsFree(i));
            bool canGetGear = canGetSuit || canGetAir && ship.Gear.Any(i => i.Condition > 0 && IsFree(i));
            bool canTakeRoutineWork = crew.CanTakeWork(WorkPriority.Routine);

            foreach (string key in TaskCatalog.Automatic)
            {
                if (!crew.Settings.IsAllowed(key, role)) { continue; }
                string optionName = TaskCatalog.Option(key);
                var prefab = TaskCatalog.Prefab(key);
                if (prefab?.IgnoreAtOutpost == true && Level.Loaded?.Type == LevelData.LevelType.Outpost) { continue; }
                if (!canTakeRoutineWork && key is "repairsystems" or "repairmechanical" or "repairelectrical" or "cleanupitems" or
                    "deconstructitems" or "loaditems" or "refuelitems" or "pumpwater" or "chargebatteries" or "gardening" or
                    "inspectnoises" or "reportfire" or "reportbreach" or "reportintruders" or "reportballastflora" or
                    "reportbrokendevices" or "requestfirstaid") { continue; }
                switch (key)
                {
                    case "fixleaks":
                        var welders = ship.StockEquipment.Where(i => i.HasTag("weldingequipment".ToIdentifier()) && i.Condition > 0 &&
                            (i.GetRootInventoryOwner() == bot || IsFree(i))).ToArray();
                        bool Loaded(Item i) => i.OwnInventory?.AllItems.Any(t => t.HasTag(Tags.WeldingFuel) && t.Condition > 0) == true;
                        bool hasWelder = welders.Any(i => i.GetRootInventoryOwner() == bot && Loaded(i));
                        if (!hasWelder && (welders.Length == 0 || !welders.Any(Loaded) && !ship.WeldingFuel.Any(IsFree))) { break; }
                        foreach (var gap in Nearby(ship.Gaps.Where(g => AIObjectiveFixLeaks.IsValidTarget(g, bot))))
                        {
                            Offer(gap, c => new AIObjectiveFixLeak(gap, bot, c.objectiveManager, isPriority: true),
                                urgency: gap.Open * 8, missingTool: !hasWelder, priority: WorkPriority.Important,
                                stillNeeded: () => gap.Open > 0.01f);
                        }
                        break;
                    case "extinguishfires":
                        foreach (var hull in Nearby(hulls.Where(h => AIObjectiveExtinguishFires.IsValidTarget(h, bot))))
                        {
                            Offer(hull, c => new AIObjectiveExtinguishFire(bot, hull, c.objectiveManager), urgency: hull.FireCount * 4,
                                priority: WorkPriority.Emergency, stillNeeded: () => hull.FireCount > 0);
                        }
                        break;
                    case "rescue":
                    case TaskCatalog.Gear:
                    case TaskCatalog.Evacuate:
                        foreach (var patient in Nearby(characters.Where(c => IsOurs(c.Submarine) && CanRescue(c))))
                        {
                            OfferPatient(patient, key);
                        }
                        break;
                    case "fightintruders":
                        bool armed = bot.Inventory?.FindItem(IsWeapon, recursive: true) != null;
                        foreach (var enemy in Nearby(hostiles.Where(c => c.CurrentHull != null && IsOurs(c.Submarine) &&
                            AIObjectiveFightIntruders.IsValidTarget(c, bot, false))))
                        {
                            if (bot.IsSecurity && !armed && bot.CurrentHull != enemy.CurrentHull) { continue; }
                            Offer(enemy, c => new AIObjectiveCombat(bot, enemy, AIObjectiveCombat.CombatMode.Offensive, c.objectiveManager),
                                urgency: bot.IsSecurity ? 35 : 0, resource: "hostile", priority: WorkPriority.Emergency,
                                stillNeeded: () => Hostile(bot, enemy) && IsOurs(enemy.Submarine));
                        }
                        break;
                    case "repairsystems":
                    case "repairmechanical":
                    case "repairelectrical":
                        Identifier skill = key == "repairsystems" ? Identifier.Empty : prefab.AppropriateSkill;
                        foreach (var item in Nearby(ship.Repairs.Where(i => AIObjectiveRepairItems.IsValidTarget(i, bot) &&
                            (skill.IsEmpty || i.Repairables.Any(r => r.RequiredSkills.Any(req => req.Identifier == skill))))))
                        {
                            bool specialty = item.Repairables.Any(r => r.RequiredSkills.Any(skill =>
                                role == "engineer" && skill.Identifier == "electrical" || role == "mechanic" && skill.Identifier == "mechanical"));
                            Offer(item, c => new AIObjectiveRepairItem(bot, item, c.objectiveManager, isPriority: true),
                                resource: "repair", urgency: (100 - item.ConditionPercentage) * 0.10 + (specialty ? 12 : 0));
                        }
                        break;
                    case "operateweapons":
                        if (prefab != null && HasHostileNearSonar(bot, home, characters))
                        {
                            foreach (var turret in Nearby(ship.Turrets.Where(i => i.HasAccess(bot))))
                            {
                                Controller station = turret.FindController(tags: prefab.ControllerTags);
                                ItemComponent component = turret.GetComponent<Turret>();
                                if (station == null || component == null || !safety.RoomSafe(station.Item.CurrentHull) ||
                                    !station.Item.IsInteractable(bot) ||
                                    characters.Any(actor => actor != bot && actor.IsAnySelectedItem(station.Item)) ||
                                    HumanAIController.IsItemTargetedBySomeone(station, bot.TeamID, out var other) && other != bot) { continue; }
                                Offer(station.Item, c => Vanilla(c, prefab, optionName, turret), resource: "station", limit: 120,
                                    priority: WorkPriority.Important, stillNeeded: () =>
                                        HasHostileNearSonar(bot, station.Item.Submarine, Character.CharacterList));
                            }
                        }
                        break;
                    case "pumpwater":
                        foreach (var item in Nearby(ship.Pumps.Where(i => i.GetComponent<Pump>() is Pump pump &&
                            i.CurrentHull != null && (optionName == "pumpout"
                                ? i.CurrentHull.WaterPercentage >= 15 && (!pump.IsOn || pump.FlowPercentage >= 0)
                                : optionName == "stoppumping" ? pump.IsOn : !pump.IsOn || pump.FlowPercentage <= 0))))
                        {
                            Offer(item, c => Vanilla(c, prefab, optionName, item));
                        }
                        break;
                    case "operatereactor":
                        foreach (var item in ship.Reactors)
                        {
                            var reactor = item.GetComponent<ReactorBase>();
                            var container = item.GetComponent<ItemContainer>();
                            if (container == null || !ReactorAvailable()) { continue; }

                            float remaining = FuelLeft();
                            if (remaining <= ReactorRefuelThreshold && AllowsRefueling())
                            {
                                foreach (var rod in ship.Fuel.Where(i => CanUseRod(i, remaining))
                                    .OrderByDescending(i => i.ConditionPercentage > ReactorRefuelThreshold)
                                    .ThenBy(i => WorkSafety.Distance(bot.WorldPosition, i.WorldPosition)).Take(4))
                                {
                                    Offer(item, c => new AIObjectiveMoveItem(bot, rod, c.objectiveManager, targetContainer: container)
                                    {
                                        Equip = true,
                                        DropIfFails = false,
                                        RemoveExistingWhenNecessary = true,
                                        RemoveExistingPredicate = i => i.HasTag(Tags.ReactorFuel) &&
                                            i.ConditionPercentage <= ReactorRefuelThreshold,
                                        RemoveExistingMax = 1,
                                        StoreRemovedItems = true,
                                        AllowToFindDivingGear = true
                                    }, resource: "station", variant: $"fuel:{rod.ID}", urgency: remaining == 0 ? 50 : 8,
                                        priority: remaining == 0 ? WorkPriority.Emergency : WorkPriority.Important,
                                        otherReservations: new[] { new Reservation("item", rod.ID) },
                                        stillNeeded: () => ReactorAvailable() && AllowsRefueling() && CanUseRod(rod, FuelLeft()));
                                }
                            }
                            if (remaining > 0 && !reactor.PowerOn && !reactor.CurrentlyControlledBySignals && !reactor.LastUserWasPlayer &&
                                (!HumanAIController.IsItemTargetedBySomeone(reactor, bot.TeamID, out var operatorBot) || operatorBot == bot))
                            {
                                Offer(item, c => Vanilla(c, prefab, "powerup", item), resource: "station", variant: "power",
                                    priority: WorkPriority.Important, stillNeeded: () => ReactorAvailable() &&
                                        !reactor.PowerOn && !reactor.CurrentlyControlledBySignals && !reactor.LastUserWasPlayer);
                            }

                            bool ReactorAvailable() => !item.Removed && item.Condition > 0 && item.HasAccess(bot) &&
                                !container.Inventory.Locked &&
                                !Character.CharacterList.Any(actor => actor.IsPlayer && actor.IsAnySelectedItem(item));

                            bool AllowsRefueling() => reactor.PowerOn || !reactor.CurrentlyControlledBySignals;

                            bool CanUseRod(Item rod, float fuelLeft) => CanRefuelWith(fuelLeft, rod.ConditionPercentage) &&
                                rod.ParentInventory != container.Inventory && rod.Container?.GetComponent<ReactorBase>() == null &&
                                IsFree(rod) && container.ShouldBeContained(rod, out _);

                            float FuelLeft() => container.Inventory.AllItems.Where(i => i.HasTag(Tags.ReactorFuel))
                                .Select(i => i.ConditionPercentage).DefaultIfEmpty(0).Max();
                        }
                        break;
                    case "return":
                        if (bot.CurrentHull == null || !IsOurs(bot.Submarine))
                        {
                            Offer(bot, c => Vanilla(c, prefab, optionName), resource: "return", ignoreTargetRoom: true,
                                priority: WorkPriority.Important, stillNeeded: () => bot.CurrentHull == null || !IsOurs(bot.Submarine));
                        }
                        break;
                    case "findweapon":
                        if (bot.Inventory == null || !hostiles.Any(c => c.CurrentHull != null && IsOurs(c.Submarine)) ||
                            bot.Inventory.FindItem(IsWeapon, recursive: true) != null) { break; }
                        foreach (var weapon in Nearby(ship.StockEquipment.Where(i =>
                            i.GetRootInventoryOwner() is not Character && !i.Illegitimate && IsWeapon(i) && IsFree(i))))
                        {
                            Offer(weapon, c => new AIObjectiveGetItem(bot, weapon, c.objectiveManager, equip: true)
                            { MustBeSpecificItem = true }, urgency: 24, resource: "item", priority: WorkPriority.Important,
                                stillNeeded: () => IsWeapon(weapon) && StockIsFree(weapon, bot),
                                canStart: () => bot.Inventory.FindItem(IsWeapon, recursive: true) == null);
                        }
                        break;
                    case "cleanupitems":
                        if (!crew.CanTakeWork(WorkPriority.Background)) { break; }
                        var lockers = ship.Loadable.Select(i => i.GetComponent<ItemContainer>())
                            .Where(storage => CrewCleanupObjective.CanUseStorage(storage, bot) &&
                                safety.RoomSafe(WorkSafety.RoomOf(storage.Item))).ToHashSet();
                        if (lockers.Count == 0) { break; }
                        int plannedItems = 0;
                        var carried = crew.CleanupCargo;
                        var loose = ship.LooseItems.Where(i => CanClean(i, bot))
                            .OrderBy(i => WorkSafety.Distance(bot.WorldPosition, i.WorldPosition));
                        IEnumerable<Item> cleanupTargets = carried != null && StockIsFree(carried, bot) &&
                            !Item.DeconstructItems.Contains(carried) ? new[] { carried } : loose;
                        foreach (var item in cleanupTargets)
                        {
                            var choices = FindCleanupDestinations(ship, item).Where(choice => lockers.Contains(choice.Storage)).Take(4).ToArray();
                            if (choices.Length == 0) { continue; }
                            foreach (var choice in choices)
                            {
                                var storage = choice.Storage;
                                var locker = storage.Item.RootContainer ?? storage.Item;
                                Offer(item, c => new CrewCleanupObjective(item, bot, c.objectiveManager, storage),
                                    resource: "item", variant: $"storage:{storage.Item.ID}",
                                    priority: WorkPriority.Background, urgency: choice.Score + (item == carried ? 75 : 0),
                                    otherReservations: new[] { new Reservation("item", locker.ID) },
                                    stillNeeded: () => item.ParentInventory == null || item.GetRootInventoryOwner() == bot,
                                    destination: storage,
                                    canStart: () => CrewCleanupObjective.CanUseStorage(storage, bot) &&
                                        CrewCleanupObjective.StorageScore(storage, item) > 0);
                            }
                            if (++plannedItems == 7) { break; }
                        }
                        break;
                    case "deconstructitems":
                        var deconstructors = ship.Loadable.Select(i => i.GetComponent<Deconstructor>())
                            .OfType<Deconstructor>().ToArray();
                        if (deconstructors.Length == 0) { break; }
                        int plannedDeconstruction = 0;
                        foreach (var item in ship.Deconstruction.Where(IsFree)
                            .OrderBy(item => WorkSafety.Distance(bot.WorldPosition, item.WorldPosition)))
                        {
                            var machines = deconstructors.Where(d => CanLoadDeconstructor(d, item, bot))
                                .OrderBy(d => WorkSafety.Distance(item.WorldPosition, d.Item.WorldPosition)).Take(4).ToArray();
                            if (machines.Length == 0) { continue; }
                            foreach (var machine in machines)
                            {
                                Offer(item, c => CreateDeconstruction(item, bot, c.objectiveManager, machine), resource: "item",
                                    otherReservations: new[] { new Reservation("item", machine.Item.ID) },
                                    stillNeeded: () => Item.DeconstructItems.Contains(item) && IsFree(item) &&
                                        !machine.Item.Removed && machine.Item.HasAccess(bot),
                                    destination: machine.InputContainer,
                                    canStart: () => CanLoadDeconstructor(machine, item, bot));
                            }
                            if (++plannedDeconstruction == 7) { break; }
                        }
                        break;
                    case "loaditems":
                    case "refuelitems":
                        if (prefab == null) { break; }
                        IEnumerable<Identifier> options = optionName == "" && prefab.Options.Length > 0
                            ? prefab.Options : new[] { optionName.ToIdentifier() };
                        foreach (Identifier option in options)
                        {
                            var tags = prefab.GetTargetItems(option);
                            var condition = key == "refuelitems" || option == "turretammo"
                                ? AIObjectiveLoadItems.ItemCondition.Empty : AIObjectiveLoadItems.ItemCondition.Full;
                            foreach (var item in Nearby(ship.Loadable.Where(i => AIObjectiveLoadItems.IsValidTarget(i, bot, tags, condition))))
                            {
                                Offer(item, c => new AIObjectiveLoadItem(item, tags, condition, option, bot, c.objectiveManager,
                                    priorityModifier: 1), resource: "supply", variant: option.Value);
                            }
                        }
                        break;
                    case "chargebatteries":
                        if (!crew.CanTakeWork(WorkPriority.Background)) { break; }
                        foreach (var item in Nearby(ship.Batteries.Where(i => i.GetComponent<PowerContainer>() is PowerContainer battery &&
                            CanAdjustBattery(battery, bot) && NeedsChargeChange(battery, optionName))))
                        {
                            var battery = item.GetComponent<PowerContainer>();
                            Offer(item, c => new AIObjectiveOperateItem(battery, bot, c.objectiveManager, optionName.ToIdentifier(), requireEquip: false)
                            {
                                Override = true
                            }, resource: "station", priority: WorkPriority.Background,
                                stillNeeded: () => CanAdjustBattery(battery, bot),
                                canStart: () => NeedsChargeChange(battery, optionName));
                        }
                        break;
                    case "gardening":
                        foreach (var item in Nearby(ship.Planters.Where(i => NeedsGardening(i, bot))))
                        {
                            Offer(item, c => CreateGardening(item.GetComponent<Planter>(), bot, c.objectiveManager), resource: "station",
                                stillNeeded: () => AIObjectiveGardening.IsValidTarget(item, bot) && !UserAt(item, bot),
                                canStart: () => NeedsGardening(item, bot));
                        }
                        break;
                    case "escapehandcuffs":
                        if (bot.IsHandcuffed)
                        {
                            Offer(bot, c => new AIObjectiveEscapeHandcuffs(bot, c.objectiveManager,
                                shouldSwitchTeams: false, beginInstantly: true), ignoreTargetRoom: true,
                                priority: WorkPriority.Emergency, stillNeeded: () => bot.IsHandcuffed);
                        }
                        break;
                    case "inspectnoises":
                        if (bot.CurrentHull == null) { break; }
                        foreach (var noise in noises)
                        {
                            if (noise.Entity is not Item source ||
                                source.GetRootInventoryOwner() is not Character enemy ||
                                enemy.CurrentHull is not Hull heard || !IsOurs(heard.Submarine) ||
                                !Hostile(bot, enemy) || !noise.IsWithinSector(bot.WorldPosition)) { continue; }
                            float audible = noise.SoundRange * ((HumanAIController)bot.AIController).Hearing;
                            if (bot.CurrentHull.GetApproximateDistance(bot.WorldPosition, enemy.WorldPosition, heard, audible, 2f) > audible) { continue; }
                            var lookout = heard.ConnectedGaps.SelectMany(gap => gap.linkedTo.OfType<Hull>())
                                .Where(room => room != heard && room != bot.CurrentHull && safety.RoomSafe(room))
                                .MinBy(room => WorkSafety.Distance(bot.WorldPosition, room.WorldPosition));
                            if (lookout == null) { continue; }
                            Offer(lookout, c => new AIObjectiveGoTo(lookout, bot, c.objectiveManager) { CloseEnough = 120f },
                                limit: 20, stillNeeded: () => !lookout.Removed && bot.CurrentHull != lookout);
                        }
                        break;
                    case "reportfire":
                    case "reportbreach":
                    case "reportintruders":
                    case "reportballastflora":
                    case "reportbrokendevices":
                    case "requestfirstaid":
                        if (bot.CurrentHull is Hull visible && bot.SpeechImpediment < 100f &&
                            Reports.NeedsReport(key, bot, visible, hostiles, ship.Repairs))
                        {
                            Offer(visible, c => new CrewActionObjective(bot, c.objectiveManager,
                                () => Reports.Send(prefab, bot, visible)), resource: key,
                                limit: 3, stillNeeded: () => bot.CurrentHull == visible && Reports.CanSend(key, visible));
                        }
                        break;
                }

                void OfferPatient(Character patient, string task)
                {
                    var treatment = ship.Medical.For(patient);
                    var room = patient.CurrentHull;
                    if (room == null || !patient.IsIncapacitated && task != "rescue") { return; }
                    bool needsAir = safety.NeedsAir(room, out bool suit);
                    bool canBreathe = !needsAir || CrewRescue.HasProtection(patient, suit, crew.Settings.MinOxygen);
                    bool immediate = treatment.HasMedicine(bot) || patient.Oxygen < 0 && canBreathe;
                    bool equipped = safety.HasGear(suit);
                    double urgency = patient.IsIncapacitated ? 22 : Math.Clamp(1 - patient.Vitality / Math.Max(1f, patient.MaxVitality), 0, 1) * 12;
                    var priority = patient.IsIncapacitated ? WorkPriority.Emergency : WorkPriority.Important;
                    bool StillNeedsHelp() => !patient.IsDead && !patient.Removed && CanRescue(patient);

                    if (task == TaskCatalog.Gear)
                    {
                        if (canBreathe || !needsAir || !CrewRescue.CanEquip(bot, patient, ship.Gear, ship.Air, suit)) { return; }
                        Offer(patient, c => new CrewAidObjective(c, patient, ship.Gear, ship.Air),
                            urgency + 14, resource: "patient", priority: WorkPriority.Emergency,
                            stillNeeded: () => StillNeedsHelp() && patient.IsIncapacitated &&
                                safety.NeedsAir(patient.CurrentHull, out bool heavy) &&
                                !CrewRescue.HasProtection(patient, heavy, crew.Settings.MinOxygen));
                        return;
                    }

                    if (task == TaskCatalog.Evacuate)
                    {
                        if (patient == bot || immediate && safety.RoomSafe(room) ||
                            !patient.IsIncapacitated || !safety.RoomSafe(room) && !equipped && !(suit ? canGetSuit : canGetGear)) { return; }
                        var destinations = treatment.FindDestinations(bot, patient, hulls, characters, safety);
                        if (destinations.Length == 0) { return; }
                        Offer(patient, c => new CrewEvacuateObjective(c, patient, destinations),
                            urgency + (safety.RoomSafe(room) ? 1 : 12), resource: "patient", priority: priority,
                            stillNeeded: () => StillNeedsHelp() && patient.IsIncapacitated);
                        return;
                    }

                    if (!canBreathe && patient.IsIncapacitated &&
                        crew.Settings.IsAllowed(TaskCatalog.Gear, role) &&
                        CrewRescue.CanEquip(bot, patient, ship.Gear, ship.Air, suit)) { return; }
                    if (!immediate && !treatment.HasAccessibleMedicine(bot) && patient.Oxygen >= 0) { return; }
                    Offer(patient, c => new AIObjectiveRescue(bot, patient, c.objectiveManager),
                        urgency + (immediate ? 22 : 0), resource: "patient", priority: priority,
                        missingTool: !immediate, stillNeeded: StillNeedsHelp);
                }

                void Offer(ISpatialEntity target, Func<CrewObjective, AIObjective> create, double urgency = 0,
                           string resource = null, string variant = "", int limit = 70, bool missingTool = false,
                           bool ignoreTargetRoom = false, IReadOnlyList<Reservation> otherReservations = null,
                           WorkPriority priority = WorkPriority.Routine, Func<bool> stillNeeded = null,
                           ItemContainer destination = null, Func<bool> canStart = null)
                {
                    if (!crew.CanTakeWork(priority)) { return; }
                    ushort id = target is Entity entity ? entity.ID : bot.ID;
                    var workKey = new WorkKey(key, id, variant);
                    if (cooldowns.ContainsKey((bot, workKey))) { return; }
                    Hull room = ignoreTargetRoom ? null : WorkSafety.RoomOf(target);
                    var path = safety.Evaluate(ignoreTargetRoom ? null : target, room, key, findRoute: false);
                    if (!path.allowed || path.gear && !(path.suit ? canGetSuit : canGetGear)) { return; }
                    double penalty = path.danger + (path.gear ? 18 : 0) + (missingTool ? 26 : 0);
                    double score = 100 - TaskCatalog.Priority(key) + TaskCatalog.RoleBonus(key, role) +
                        60 / (1 + path.distance / 650) - penalty + urgency;
                    var reservation = new Reservation(resource ?? key, id);
                    var candidate = new Work(workKey, reservation, target, room, create, score, priority, path.gear, path.suit,
                        limit, otherReservations ?? Array.Empty<Reservation>(), stillNeeded);
                    picks.Add(new Candidate(crew, candidate, safety, canGetGear, canGetSuit, destination, canStart));
                }
            }

            IEnumerable<T> Nearby<T>(IEnumerable<T> targets) where T : ISpatialEntity =>
                targets.OrderBy(t => WorkSafety.Distance(bot.WorldPosition, t.WorldPosition)).Take(7);

            bool CanRescue(Character patient)
            {
                if (patient.CurrentHull == null || unsafeHulls.Contains(patient.CurrentHull)) { return false; }
                if (AIObjectiveRescueAll.IsValidTarget(patient, bot, out _, onlyTreatAutomaticallyIfMedicOrOrdered: false))
                {
                    return true;
                }
                // Vanilla rejects unsafe rooms for autonomous rescue. Acquiring protective gear is an explicit part of this order.
                if (patient == bot || patient.IsDead || patient.Removed || patient.IsPet || patient.IsInstigator ||
                    patient.InvisibleTimer > 0 || !patient.IsIncapacitated || patient.CurrentHull == null ||
                    !HumanAIController.IsFriendly(bot, patient, onlySameTeam: true) || bot.GetDamageDoneByAttacker(patient) > 0 ||
                    patient.SelectedBy is Character rescuer && rescuer != bot)
                {
                    return false;
                }
                return !safety.RoomSafe(patient.CurrentHull) &&
                    !hostiles.Any(other => other.CurrentHull == patient.CurrentHull);
            }
        }

        private static bool CanClean(Item item, Character bot) =>
            item.ParentInventory == null && StockIsFree(item, bot) &&
            AIObjectiveCleanupItems.IsValidTarget(item, bot, checkInventory: true, allowUnloading: false);

        private static bool CanRefuelWith(float remaining, float spare) =>
            remaining <= ReactorRefuelThreshold && spare > 0 && (remaining == 0 || spare - remaining >= MinimumFuelGain);

        private static bool CanAdjustBattery(PowerContainer battery, Character bot) =>
            battery.Item.Condition > 0f && !battery.OutputDisabled && battery.Item.HasAccess(bot) && !UserAt(battery.Item, bot) &&
            battery.Item.Connections?.Any(connection => connection.Name == "set_rate" && connection.Wires.Count > 0) != true;

        private static bool NeedsChargeChange(PowerContainer battery, string option)
        {
            if (option == "stopcharging") { return battery.RechargeSpeed > 0f; }
            float requested = battery.MaxRechargeSpeed * 0.5f;
            float available = MathUtils.RoundTowardsClosest(requested, Math.Max(battery.MaxRechargeSpeed * 0.1f, 1f));
            return battery.RechargeSpeed + 0.05f < Math.Min(requested, available);
        }

        private static bool NeedsGardening(Item item, Character bot) =>
            AIObjectiveGardening.IsValidTarget(item, bot) && !UserAt(item, bot) &&
            AIObjectiveGardening.GetTargetPriority(item, bot) > 0f;

        private static AIObjectiveGardeningSpecificPlant CreateGardening(Planter planter, Character bot, AIObjectiveManager manager) =>
            new AIObjectiveGardeningSpecificPlant(bot, manager, planter) { Repeat = false };

        private static AIObjectiveDeconstructItem CreateDeconstruction(Item item, Character bot, AIObjectiveManager manager, Deconstructor machine) =>
            new AIObjectiveDeconstructItem(item, bot, manager) { deconstructor = machine };

        private static bool CanLoadDeconstructor(Deconstructor machine, Item target, Character bot) =>
            machine.Item.Condition > 0f && StockIsFree(machine.Item, bot) &&
            machine.InputContainer is ItemContainer input && !input.Inventory.Locked &&
            (input.Inventory.Contains(target) || input.Inventory.CanBePut(target)) &&
            (!target.Prefab.DeconstructItems.Any() || target.Prefab.DeconstructItems.Any(output => output.IsValidDeconstructor(machine.Item)));

        private static (ItemContainer Storage, double Score)[] FindCleanupDestinations(Ship ship, Item item)
        {
            if (ship.CleanupDestinations.TryGetValue(item, out var destinations)) { return destinations; }
            destinations = ship.Loadable.Select(i => i.GetComponent<ItemContainer>())
                .Select(storage => (Storage: storage, Score: CrewCleanupObjective.StorageScore(storage, item)))
                .Where(choice => choice.Score > 0).OrderByDescending(choice => choice.Score).ToArray();
            ship.CleanupDestinations.Add(item, destinations);
            return destinations;
        }

        public static AIObjective Vanilla(CrewObjective root, OrderPrefab prefab, string option, Item item = null)
        {
            if (prefab == null) { return null; }
            var order = new Order(prefab, option.ToIdentifier(), item, item == null ? null : prefab.GetTargetItemComponent(item), root.OrderGiver);
            if (item != null && prefab.UseController && order.ConnectedController == null) { return null; }
            return root.objectiveManager.CreateObjective(order, isSubObjective: true);
        }

        public static bool StockIsFree(Item item, Character bot)
        {
            if (item.Removed || !item.HasAccess(bot) || item.GetRootInventoryOwner() is Character owner && owner != bot) { return false; }
            for (var inventory = item.ParentInventory; inventory != null;)
            {
                if (inventory.Locked) { return false; }
                if (inventory.Owner is not Item container) { break; }
                if (!container.HasAccess(bot) || container.HasTag("idcard".ToIdentifier()) ||
                    container.GetComponent<ItemContainer>()?.HasRequiredItems(bot, addMessage: false) == false) { return false; }
                inventory = container.ParentInventory;
            }
            return true;
        }

        public static bool UserAt(Item item, Character bot) =>
            Character.CharacterList.Any(actor => actor != bot && actor.IsAnySelectedItem(item));

        private static bool IsWeapon(Item item) => item.Condition > 0 && item.HasTag("weapon".ToIdentifier());

        private static bool HasHostileNearSonar(Character bot, Submarine home, IEnumerable<Character> characters)
        {
            float radius = TurretManningRangeMeters / Physics.DisplayToRealWorldRatio;
            float radiusSquared = radius * radius;
            foreach (var sonar in Sonar.SonarList)
            {
                if (sonar.Item is not { Removed: false, Condition: > 0, Submarine: Submarine sub, body: null } ||
                    !WorkSafety.SameShip(home, sub) || !sonar.IsActive || !sonar.HasPower || sonar.Range <= 0 ||
                    GetSonarCenter(sonar, sub) is not Vector2 center) { continue; }

                if (characters.Any(enemy => enemy is { Removed: false, CurrentHull: null } && Hostile(bot, enemy) &&
                    Vector2.DistanceSquared(center, enemy.WorldPosition) <= radiusSquared))
                {
                    return true;
                }
            }
            return false;
        }

        private static Vector2? GetSonarCenter(Sonar sonar, Submarine sub)
        {
            if (!sonar.UseTransducers) { return sub.WorldPosition; }
            Vector2 sum = Vector2.Zero;
            int count = 0;
            foreach (var transducer in sonar.ConnectedTransducers)
            {
                var sensor = transducer.Item;
                if (sensor.Removed || sensor.Condition <= 0) { continue; }
                if (!sonar.CenterOnTransducers && sensor.Submarine is Submarine sensorSub)
                {
                    return sensorSub.WorldPosition;
                }
                sum += sensor.WorldPosition;
                count++;
            }
            return count > 0 ? sum / count : null;
        }

        private static bool Hostile(Character bot, Character target) => target != bot && HumanAIController.IsActive(target) &&
            !target.IsHandcuffed && !HumanAIController.IsFriendly(bot, target);
    }
}
