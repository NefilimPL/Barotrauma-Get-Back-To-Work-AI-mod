using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;

namespace SmarterCrew
{
    internal readonly record struct WorkKey(string Task, ushort Target, string Variant = "");
    internal readonly record struct Reservation(string Resource, ushort Target, string Variant = "");

    internal enum WorkPriority { Routine, Important, Emergency }

    internal sealed record Work(WorkKey Key, Reservation Reserve, ISpatialEntity Target, Hull Room,
        Func<CrewObjective, AIObjective> Create, double Score, WorkPriority Priority, bool NeedsGear, bool NeedsSuit,
        int TimeLimit, IReadOnlyList<Reservation> OtherReservations, Func<bool> StillNeeded);

    internal static class CrewPlanner
    {
        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static GameSession session;
        private static double nextScan;
        private static double lastScan;
        private static double lastPlanningTick = double.NegativeInfinity;
        private static PlanningScan pending;
        private static readonly Dictionary<(Character, WorkKey), double> cooldowns = new();
        private static readonly Dictionary<(Submarine, string), double> lastUpgrade = new();
        public static double Now => clock.Elapsed.TotalSeconds;
        public static void Invalidate() => nextScan = Math.Min(nextScan, lastScan + 0.5);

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
            lastUpgrade.Clear();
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
            cooldowns[(order.character, work.Key)] = Now + (work.Key.Task == TaskCatalog.Patrol ? 30 : 8);
            order.Assign(null);
        }

        private sealed record Ship(HashSet<Submarine> Subs, Item[] Items, Hull[] Hulls, Gap[] Gaps,
            Item[] Repairs, Item[] LooseItems, Item[] StockEquipment, Item[] Fuel, Item[] Reactors, Item[] Pumps,
            Item[] Loadable, Item[] Deconstruction, Item[] Machines, Item[] Gear, Item[] Air);

        private sealed record Candidate(CrewObjective Crew, Work Work, WorkSafety Safety, bool CanGetGear, bool CanGetSuit);

        private sealed record PlanningScan(CrewObjective[] Crew, Character[] Characters, Item[] Items, Hull[] Hulls, Gap[] Gaps)
        {
            public readonly Dictionary<Submarine, Ship> Ships = new();
            public readonly List<Candidate> Candidates = new();
            public int NextBot;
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
                    Gap.GapList.Where(gap => !gap.Removed && !gap.IsRoomToRoom && gap.Open > 0.01f).ToArray());
            }

            var scan = pending;
            int batchEnd = Math.Min(scan.NextBot + 2, scan.Crew.Length);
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
                    ship = new Ship(subs, onboard, scan.Hulls.Where(h => subs.Contains(h.Submarine)).ToArray(),
                        scan.Gaps.Where(g => subs.Contains(g.Submarine)).ToArray(),
                        onboard.Where(i => !i.IsFullCondition && i.Repairables.Any()).ToArray(),
                        onboard.Where(i => i.ParentInventory == null || i.ParentInventory.Owner is Character { IsDead: true }).ToArray(),
                        onboard.Where(i => CombatBehavior.IsEquipment(i) || i.HasTag("weldingequipment".ToIdentifier())).ToArray(),
                        onboard.Where(i => i.HasTag(Tags.ReactorFuel) && i.Condition > 0).ToArray(),
                        onboard.Where(i => i.GetComponent<ReactorBase>() != null).ToArray(), onboard.Where(i => i.GetComponent<Pump>() != null).ToArray(),
                        onboard.Where(i => i.GetComponent<ItemContainer>() != null).ToArray(),
                        Item.DeconstructItems.Where(i => subs.Contains(i.Submarine)).ToArray(),
                        onboard.Where(i => i.GetComponent<Fabricator>() != null || i.GetComponent<Deconstructor>() != null).ToArray(),
                        onboard.Where(i => i.HasTag(Tags.LightDivingGear) || i.HasTag(Tags.HeavyDivingGear)).ToArray(),
                        onboard.Where(i => i.HasTag(Tags.OxygenSource)).ToArray());
                    foreach (var sub in subs) { scan.Ships[sub] = ship; }
                }
                BuildCandidates(crew, home, ship, scan.Characters, scan.Candidates);
            }
            if (scan.NextBot < scan.Crew.Length) { return; }
            pending = null;
            AssignCandidates(scan);
        }

        private static void AssignCandidates(PlanningScan scan)
        {
            var reserved = new HashSet<Reservation>();
            foreach (var crew in scan.Crew)
            {
                if (!crew.Available || crew.Work is not Work work) { continue; }
                reserved.Add(work.Reserve);
                reserved.UnionWith(work.OtherReservations);
            }
            var assigned = new HashSet<CrewObjective>();
            foreach (var pick in scan.Candidates.OrderByDescending(p => p.Work.Priority).ThenByDescending(p => p.Work.Score)
                .ThenBy(p => p.Crew.character.ID).ThenBy(p => p.Work.Key.Target))
            {
                var previous = pick.Crew.Work;
                Work work = pick.Work;
                if (assigned.Contains(pick.Crew) || !pick.Crew.Available || work.Target is Entity { Removed: true } ||
                    (previous != null && previous.Priority >= work.Priority) ||
                    (reserved.Contains(work.Reserve) && previous?.Reserve != work.Reserve) ||
                    work.OtherReservations.Any(r => reserved.Contains(r) && previous?.OtherReservations.Contains(r) != true)) { continue; }
                if (work.StillNeeded?.Invoke() == false) { continue; }
                if (previous?.Key == work.Key && previous.OtherReservations.SequenceEqual(work.OtherReservations))
                {
                    assigned.Add(pick.Crew);
                    pick.Crew.Promote(work.Priority);
                    continue;
                }
                var path = pick.Safety.Evaluate(work.Room == null ? null : work.Target, work.Room, work.Key.Task);
                if (!path.allowed || path.gear && !(path.suit ? pick.CanGetSuit : pick.CanGetGear)) { continue; }
                if (previous != null)
                {
                    reserved.Remove(previous.Reserve);
                    reserved.ExceptWith(previous.OtherReservations);
                }
                reserved.Add(work.Reserve);
                reserved.UnionWith(work.OtherReservations);
                assigned.Add(pick.Crew);
                pick.Crew.Assign(work with { NeedsGear = path.gear, NeedsSuit = path.suit });
            }
        }

        private static void BuildCandidates(CrewObjective crew, Submarine home, Ship ship, Character[] characters,
            List<Candidate> picks)
        {
            Character bot = crew.character;
            bool IsOurs(Submarine sub) => sub != null && ship.Subs.Contains(sub);
            var items = ship.Items;
            var hulls = ship.Hulls;
            var safety = new WorkSafety(bot, crew.Settings);
            string role = TaskCatalog.Role(bot);
            var hostiles = characters.Where(enemy => CombatBehavior.Hostile(bot, enemy)).ToArray();
            bool AnyHostileOutside() => hostiles.Any(enemy => enemy.CurrentHull == null &&
                WorkSafety.Distance(enemy.WorldPosition, home.WorldPosition) <= crew.Settings.HostileRange);
            bool IsFree(Item i) => StockIsFree(i, bot);
            bool canGetAir = ship.Air.Any(i => i.ConditionPercentage >= crew.Settings.MinOxygen && IsFree(i));
            bool canGetSuit = canGetAir && ship.Gear.Any(i => i.Condition > 0 && i.HasTag(Tags.HeavyDivingGear) && IsFree(i));
            bool canGetGear = canGetSuit || canGetAir && ship.Gear.Any(i => i.Condition > 0 && IsFree(i));

            foreach (string key in TaskCatalog.Keys)
            {
                if (crew.Identifier.Value != TaskCatalog.Auto && crew.Identifier.Value != key) { continue; }
                TaskRule rule = TaskCatalog.Rule(crew.Settings, key);
                if (!rule.Enabled) { continue; }
                var prefab = TaskCatalog.Prefab(key);
                if (prefab?.IgnoreAtOutpost == true && Level.Loaded?.Type == LevelData.LevelType.Outpost) { continue; }
                if (crew.Work != null && (crew.Work.Priority == WorkPriority.Emergency || key is TaskCatalog.Gear or TaskCatalog.Oxygen or
                    TaskCatalog.Fabricate or TaskCatalog.Recycle or TaskCatalog.Patrol or "repairsystems" or "cleanupitems" or
                    "deconstructitems" or "loaditems" or "refuelitems" or "pumpwater" or "chargebatteries" or "gardening" or "steer")) { continue; }
                switch (key)
                {
                    case "fixleaks":
                        var welders = ship.StockEquipment.Where(i => i.HasTag("weldingequipment".ToIdentifier()) && i.Condition > 0 &&
                            (i.GetRootInventoryOwner() == bot || IsFree(i))).ToArray();
                        if (welders.Length == 0) { break; }
                        bool hasWelder = welders.Any(i => i.GetRootInventoryOwner() == bot && i.OwnInventory?.AllItems.Any(t => t.HasTag(Tags.WeldingFuel) && t.Condition > 0) == true);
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
                        foreach (var patient in Nearby(characters.Where(c => IsOurs(c.Submarine) &&
                            CanRescue(c))))
                        {
                            Offer(patient, c => new AIObjectiveRescue(bot, patient, c.objectiveManager),
                                urgency: patient.IsIncapacitated ? 22 : Math.Clamp(1 - patient.Vitality / Math.Max(1f, patient.MaxVitality), 0, 1) * 12,
                                priority: patient.IsIncapacitated ? WorkPriority.Emergency : WorkPriority.Important,
                                stillNeeded: () => !patient.IsDead);
                        }
                        break;
                    case "fightintruders":
                        bool armed = bot.Inventory?.FindItem(CombatBehavior.IsWeapon, recursive: true) != null;
                        foreach (var enemy in Nearby(hostiles.Where(c => c.CurrentHull != null && IsOurs(c.Submarine) &&
                            AIObjectiveFightIntruders.IsValidTarget(c, bot, false))))
                        {
                            if (bot.IsSecurity && !armed && bot.CurrentHull != enemy.CurrentHull) { continue; }
                            if (!CombatBehavior.ShouldEngage(bot, enemy, hostiles)) { continue; }
                            Offer(enemy, c => new AIObjectiveCombat(bot, enemy, AIObjectiveCombat.CombatMode.Offensive, c.objectiveManager),
                                urgency: bot.IsSecurity ? 35 : 0, resource: "hostile", priority: WorkPriority.Emergency,
                                stillNeeded: () => CombatBehavior.Hostile(bot, enemy) && IsOurs(enemy.Submarine));
                        }
                        break;
                    case "repairsystems":
                        foreach (var item in Nearby(ship.Repairs.Where(i => AIObjectiveRepairItems.IsValidTarget(i, bot))))
                        {
                            bool specialty = item.Repairables.Any(r => r.RequiredSkills.Any(skill =>
                                role == "engineer" && skill.Identifier == "electrical" || role == "mechanic" && skill.Identifier == "mechanical"));
                            Offer(item, c => new AIObjectiveRepairItem(bot, item, c.objectiveManager, isPriority: true),
                                resource: "repair", urgency: (100 - item.ConditionPercentage) * 0.10 + (specialty ? 12 : 0));
                        }
                        break;
                    case "operateweapons":
                        if (AnyHostileOutside())
                        {
                            foreach (var turret in Nearby(Matching(prefab)))
                            {
                                Controller station = turret.FindController(tags: prefab.ControllerTags);
                                ItemComponent component = turret.GetComponent<Turret>();
                                if (station == null || component == null || !safety.RoomSafe(station.Item.CurrentHull) ||
                                    !station.Item.IsInteractable(bot) ||
                                    characters.Any(actor => actor != bot && actor.IsAnySelectedItem(station.Item)) ||
                                    HumanAIController.IsItemTargetedBySomeone(station, bot.TeamID, out var other) && other != bot) { continue; }
                                Offer(station.Item, c => Vanilla(c, prefab, rule.Option, turret), resource: "station", limit: 120,
                                    priority: WorkPriority.Important, stillNeeded: () => Character.CharacterList.Any(enemy =>
                                        CombatBehavior.Hostile(bot, enemy) && enemy.CurrentHull == null &&
                                        WorkSafety.Distance(enemy.WorldPosition, home.WorldPosition) <= crew.Settings.HostileRange));
                            }
                        }
                        break;
                    case "pumpwater":
                        foreach (var item in Nearby(ship.Pumps.Where(i => i.GetComponent<Pump>() is Pump pump &&
                            i.CurrentHull != null && (rule.Option == "pumpout"
                                ? i.CurrentHull.WaterPercentage >= 15 && (!pump.IsOn || pump.FlowPercentage >= 0)
                                : rule.Option == "stoppumping" ? pump.IsOn : !pump.IsOn || pump.FlowPercentage <= 0))))
                        {
                            Offer(item, c => Vanilla(c, prefab, rule.Option, item));
                        }
                        break;
                    case "operatereactor":
                        foreach (var item in ship.Reactors)
                        {
                            var reactor = item.GetComponent<ReactorBase>();
                            var container = item.GetComponent<ItemContainer>();
                            if (container == null || item.Condition <= 0 ||
                                characters.Any(actor => actor.IsPlayer && actor.IsAnySelectedItem(item))) { continue; }

                            float remaining = FuelLeft();
                            if (remaining <= 5 && (reactor.PowerOn || !reactor.CurrentlyControlledBySignals))
                            {
                                foreach (var rod in ship.Fuel.Where(i => i.ConditionPercentage > remaining && i.ParentInventory != container.Inventory &&
                                    i.Container?.GetComponent<ReactorBase>() == null && IsFree(i) &&
                                    container.ShouldBeContained(i, out _)).OrderBy(i => WorkSafety.Distance(bot.WorldPosition, i.WorldPosition)).Take(4))
                                {
                                    Offer(item, c => new AIObjectiveMoveItem(bot, rod, c.objectiveManager, targetContainer: container)
                                    {
                                        Equip = true,
                                        DropIfFails = false,
                                        RemoveExistingWhenNecessary = true,
                                        RemoveExistingPredicate = i => i.HasTag(Tags.ReactorFuel) && i.ConditionPercentage <= 5,
                                        RemoveExistingMax = 1,
                                        StoreRemovedItems = true,
                                        AllowToFindDivingGear = true
                                    }, resource: "station", variant: $"fuel:{rod.ID}", urgency: remaining == 0 ? 50 : 8,
                                        priority: remaining == 0 ? WorkPriority.Emergency : WorkPriority.Important,
                                        otherReservations: new[] { new Reservation("item", rod.ID) },
                                        stillNeeded: () => reactor.Item.Condition > 0 && FuelLeft() <= 5);
                                }
                            }
                            if (remaining > 0 && !reactor.PowerOn && !reactor.CurrentlyControlledBySignals && !reactor.LastUserWasPlayer &&
                                (!HumanAIController.IsItemTargetedBySomeone(reactor, bot.TeamID, out var operatorBot) || operatorBot == bot))
                            {
                                Offer(item, c => Vanilla(c, prefab, "powerup", item), resource: "station", variant: "power",
                                    priority: WorkPriority.Important, stillNeeded: () => !reactor.PowerOn && !reactor.CurrentlyControlledBySignals);
                            }

                            float FuelLeft() => container.Inventory.AllItems.Where(i => i.HasTag(Tags.ReactorFuel))
                                .Select(i => i.ConditionPercentage).DefaultIfEmpty(0).Max();
                        }
                        break;
                    case "return":
                        if (bot.CurrentHull == null || !IsOurs(bot.Submarine))
                        {
                            Offer(bot, c => Vanilla(c, prefab, rule.Option), resource: "return", ignoreTargetRoom: true,
                                priority: WorkPriority.Important, stillNeeded: () => bot.CurrentHull == null || !IsOurs(bot.Submarine));
                        }
                        break;
                    case "findweapon":
                        if (bot.Inventory == null || !bot.IsSecurity && !hostiles.Any(c => c.CurrentHull != null && IsOurs(c.Submarine))) { break; }
                        var carried = bot.Inventory.FindAllItems(CombatBehavior.IsWeapon, recursive: true).ToArray();
                        if (carried.Length == 0) { GetEquipment(CombatBehavior.IsWeapon, 32, equip: true); }
                        if (bot.IsSecurity)
                        {
                            foreach (string tag in new[] { "armor", "helmet" })
                            {
                                if (bot.Inventory.FindItem(i => i.HasTag(tag.ToIdentifier()), recursive: true) == null)
                                {
                                    GetEquipment(i => i.HasTag(tag.ToIdentifier()), 0, equip: true);
                                }
                            }
                        }
                        foreach (var gun in carried.Select(i => i.GetComponent<RangedWeapon>()).OfType<RangedWeapon>())
                        {
                            if (!CombatBehavior.CanFire(bot, gun))
                            {
                                GetEquipment(i => CombatBehavior.IsAmmoFor(gun, i), 20, equip: false, source: items);
                            }
                        }
                        break;
                    case "cleanupitems":
                        foreach (var item in Nearby(ship.LooseItems.Where(i => CanClean(i, bot))))
                        {
                            Offer(item, c => new CrewCleanupObjective(item, bot, c.objectiveManager), resource: "item",
                                urgency: item.ParentInventory?.Owner is Character { IsDead: true } ? 8 : 0,
                                stillNeeded: () => item.ParentInventory == null ||
                                    item.ParentInventory.Owner is Character owner && (owner.IsDead || owner == bot));
                        }
                        break;
                    case "deconstructitems":
                        foreach (var item in Nearby(ship.Deconstruction.Where(IsFree)))
                        {
                            Offer(item, c => new AIObjectiveDeconstructItem(item, bot, c.objectiveManager), resource: "item");
                        }
                        break;
                    case TaskCatalog.Patrol:
                        foreach (var hull in hulls.Where(h => h != bot.CurrentHull && safety.RoomSafe(h))
                            .OrderByDescending(h => WorkSafety.Distance(bot.WorldPosition, h.WorldPosition)).Take(5))
                        {
                            Offer(hull, c => new AIObjectiveGoTo(hull, bot, c.objectiveManager,
                                getDivingGearIfNeeded: false) { CloseEnough = 120f });
                        }
                        break;
                    case TaskCatalog.Gear:
                        safety.NeedsAir(bot.CurrentHull, out bool needsSuit);
                        if (!safety.HasGear(needsSuit) && (needsSuit ? canGetSuit : canGetGear) &&
                            (crew.Identifier.Value == key || hulls.Any(h => h.WaterPercentage >= crew.Settings.FloodPercent)))
                        {
                            Offer(bot, c => safety.PrepareGear(needsSuit, c.objectiveManager), ignoreTargetRoom: true);
                        }
                        break;
                    case TaskCatalog.Oxygen:
                        if (ship.Air.Count(i => i.ConditionPercentage > 50) >= 4 &&
                            crew.Identifier.Value != key) { break; }
                        var loader = TaskCatalog.Prefab("loaditems");
                        var oxygenOption = "oxygentanks".ToIdentifier();
                        if (loader == null || !ship.Air.Any(i => IsFree(i) && i.ConditionPercentage < 70)) { break; }
                        var oxygenTags = loader.GetTargetItems(oxygenOption);
                        foreach (var station in Nearby(ship.Loadable.Where(i => AIObjectiveLoadItems.IsValidTarget(i, bot, oxygenTags,
                            AIObjectiveLoadItems.ItemCondition.Full))))
                        {
                            Offer(station, c => new AIObjectiveLoadItem(station, oxygenTags, AIObjectiveLoadItems.ItemCondition.Full,
                                oxygenOption, bot, c.objectiveManager, priorityModifier: 1), resource: "supply");
                        }
                        break;
                    case TaskCatalog.Fabricate:
                    case TaskCatalog.Recycle:
                        StockPlanner.Offer(crew, home, items, ship.Machines, safety, key,
                            (target, create, urgency, resource, variant, limit, claims) =>
                                Offer(target, create, urgency, resource, variant, limit, otherReservations: claims));
                        break;
                    case "loaditems":
                    case "refuelitems":
                        if (prefab == null) { break; }
                        IEnumerable<Identifier> options = rule.Option == "" && prefab.Options.Length > 0
                            ? prefab.Options : new[] { rule.Option.ToIdentifier() };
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
                        foreach (var item in Nearby(items.Where(i => i.GetComponent<PowerContainer>() is { OutputDisabled: false } battery &&
                            i.Condition > 0 && i.HasAccess(bot) && NeedsChargeChange(battery))))
                        {
                            var battery = item.GetComponent<PowerContainer>();
                            Offer(item, c => new AIObjectiveOperateItem(battery, bot, c.objectiveManager, rule.Option.ToIdentifier(), requireEquip: false)
                            {
                                Override = true,
                                completionCondition = () => !NeedsChargeChange(battery)
                            }, resource: "station", stillNeeded: () => NeedsChargeChange(battery) && !StockPlanner.UserAt(item, bot));
                        }
                        break;
                    case "gardening":
                    case "steer":
                        foreach (var item in Nearby(Matching(prefab).Where(i => i.HasAccess(bot) && !StockPlanner.UserAt(i, bot))))
                        {
                            Offer(item, c => Vanilla(c, prefab, rule.Option, item), resource: "station",
                                limit: key == "steer" ? 150 : 75, stillNeeded: () => !StockPlanner.UserAt(item, bot));
                        }
                        break;
                }

                bool NeedsChargeChange(PowerContainer battery) =>
                    rule.Option == "stopcharging" ? battery.RechargeRatio > 0f : battery.RechargeRatio < 0.5f;

                void GetEquipment(Func<Item, bool> filter, int urgency, bool equip, Item[] source = null)
                {
                    foreach (var item in Nearby((source ?? ship.StockEquipment).Where(i =>
                        i.GetRootInventoryOwner() is not Character && !i.Illegitimate && i.Condition > 0 && filter(i) && IsFree(i))))
                    {
                        Offer(item, c => new AIObjectiveGetItem(bot, item, c.objectiveManager, equip) { MustBeSpecificItem = true },
                            urgency, resource: "item", priority: bot.IsSecurity ? WorkPriority.Important : WorkPriority.Routine,
                            stillNeeded: () => item.GetRootInventoryOwner() is not Character owner || owner == bot);
                    }
                }

                void Offer(ISpatialEntity target, Func<CrewObjective, AIObjective> create, double urgency = 0,
                           string resource = null, string variant = "", int limit = 70, bool missingTool = false,
                           bool ignoreTargetRoom = false, IReadOnlyList<Reservation> otherReservations = null,
                           WorkPriority priority = WorkPriority.Routine, Func<bool> stillNeeded = null)
                {
                    if (crew.Work != null && crew.Work.Priority >= priority) { return; }
                    ushort id = target is Entity entity ? entity.ID : bot.ID;
                    var workKey = new WorkKey(key, id, variant);
                    if (cooldowns.ContainsKey((bot, workKey))) { return; }
                    Hull room = ignoreTargetRoom ? null : WorkSafety.RoomOf(target);
                    var path = safety.Evaluate(ignoreTargetRoom ? null : target, room, key, findRoute: false);
                    if (!path.allowed || path.gear && !(path.suit ? canGetSuit : canGetGear)) { return; }
                    double penalty = path.danger + (path.gear ? crew.Settings.GearPenalty : 0) +
                        (missingTool ? crew.Settings.GearPenalty * 0.5 : 0);
                    double score = rule.Score(crew.Settings, role, path.distance, penalty, urgency);
                    Reservation reservation = key == TaskCatalog.Fabricate
                        ? new Reservation(resource ?? key, ship.Subs.Min(sub => sub.ID), variant)
                        : new Reservation(resource ?? key, id);
                    var candidate = new Work(workKey, reservation, target, room, create, score, priority, path.gear, path.suit,
                        limit, otherReservations ?? Array.Empty<Reservation>(), stillNeeded);
                    picks.Add(new Candidate(crew, candidate, safety, canGetGear, canGetSuit));
                }
            }

            IEnumerable<T> Nearby<T>(IEnumerable<T> targets) where T : ISpatialEntity =>
                targets.OrderBy(t => WorkSafety.Distance(bot.WorldPosition, t.WorldPosition)).Take(7);
            IEnumerable<Item> Matching(OrderPrefab prefab) => prefab?.GetMatchingItems(home, false, bot.TeamID, bot)
                .Where(i => IsOurs(i.Submarine)) ?? Enumerable.Empty<Item>();

            bool CanRescue(Character patient)
            {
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

        private static bool CanClean(Item item, Character bot)
        {
            if (item.Removed || item.DontCleanUp || item.Illegitimate || item.IgnoreByAI(bot) || Item.DeconstructItems.Contains(item) ||
                !item.GetComponents<Pickable>().Any(component => component is not Door && component.CanBePicked)) { return false; }
            if (item.ParentInventory == null) { return StockIsFree(item, bot); }
            if (item.ParentInventory is not CharacterInventory inventory || inventory.Owner is not Character { IsDead: true } ||
                inventory.Locked || !item.HasAccess(bot)) { return false; }
            int index = inventory.FindIndex(item);
            return index >= 0 && inventory.SlotTypes[index] is not
                (InvSlotType.Card or InvSlotType.HealthInterface or InvSlotType.RightLegProsthetic or InvSlotType.LeftLegProsthetic or
                 InvSlotType.RightHandProsthetic or InvSlotType.LeftHandProsthetic);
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

        public static bool UpgradeDue(Submarine sub, string id, int interval) =>
            !lastUpgrade.TryGetValue((sub, id), out double previous) || Now - previous >= interval;
        public static void MarkUpgrade(Submarine sub, string id) => lastUpgrade[(sub, id)] = Now;
    }
}
