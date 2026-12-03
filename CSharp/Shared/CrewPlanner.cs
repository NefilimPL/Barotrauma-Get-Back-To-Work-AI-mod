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

    internal sealed record Work(WorkKey Key, Reservation Reserve, ISpatialEntity Target, Hull Room,
        Func<CrewObjective, AIObjective> Create, double Score, bool NeedsGear, bool NeedsSuit, int TimeLimit, IReadOnlyList<Reservation> OtherReservations);

    internal static class CrewPlanner
    {
        private static readonly Stopwatch clock = Stopwatch.StartNew();
        private static GameSession session;
        private static double nextScan;
        private static readonly Dictionary<(Character, WorkKey), double> cooldowns = new();
        private static readonly Dictionary<(Submarine, string), double> lastUpgrade = new();
        public static double Now => clock.Elapsed.TotalSeconds;
        public static void Invalidate() => nextScan = 0;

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
            Invalidate();
        }

        public static void Update()
        {
            var current = GameMain.GameSession;
            if (session != current)
            {
                Clear();
                session = current;
            }
            if (session == null || Now < nextScan) { return; }
            CrewSettings settings = SettingsStore.Current;
            nextScan = Now + settings.ScanSeconds;
            foreach (var key in cooldowns.Where(pair => pair.Value <= Now).Select(pair => pair.Key).ToArray())
            {
                cooldowns.Remove(key);
            }
            var bots = Character.CharacterList.ToArray();
            var active = bots.Where(bot => bot.AIController is HumanAIController)
                .SelectMany(bot => ((HumanAIController)bot.AIController).ObjectiveManager.CurrentOrders)
                .Select(order => order.Objective).OfType<CrewObjective>().Where(crew => crew.Available).ToArray();
            if (active.Length == 0) { return; }

            var items = Item.ItemList.Where(item => !item.Removed && item.Submarine != null).ToArray();
            var hulls = Hull.HullList.Where(hull => !hull.Removed).ToArray();
            var gaps = Gap.GapList.Where(gap => !gap.Removed && !gap.IsRoomToRoom && gap.Open > 0.01f).ToArray();
            var keys = TaskCatalog.Keys.ToArray();
            var picks = new List<(CrewObjective crew, Work work)>();
            foreach (CrewObjective crew in active)
            {
                BuildCandidates(crew, items, hulls, gaps, bots, keys, picks);
            }
            var reserved = new HashSet<Reservation>();
            var assignments = new Dictionary<CrewObjective, Work>();
            foreach (var pick in picks.OrderByDescending(p => p.work.Score)
                .ThenBy(p => p.crew.character.ID).ThenBy(p => p.work.Key.Target))
            {
                if (assignments.ContainsKey(pick.crew) || reserved.Contains(pick.work.Reserve) ||
                    pick.work.OtherReservations.Any(reserved.Contains)) { continue; }
                reserved.Add(pick.work.Reserve);
                reserved.UnionWith(pick.work.OtherReservations);
                assignments.Add(pick.crew, pick.work);
            }
            foreach (var crew in active)
            {
                assignments.TryGetValue(crew, out Work next);
                crew.Assign(next);
            }
        }

        private static void BuildCandidates(CrewObjective crew, Item[] allItems, Hull[] allHulls, Gap[] gaps,
            Character[] characters, string[] keys, List<(CrewObjective, Work)> picks)
        {
            Character bot = crew.character;
            Submarine home = bot.Submarine?.TeamID == bot.TeamID && !bot.Submarine.Info.IsOutpost
                ? bot.Submarine : crew.OrderGiver?.Submarine;
            if (home?.TeamID != bot.TeamID || home.Info.IsOutpost) { home = Submarine.MainSub; }
            if (home == null) { return; }
            var mySub = home.GetConnectedSubs().Append(home).Where(sub => sub.TeamID == bot.TeamID && !sub.Info.IsOutpost).ToHashSet();
            if (mySub.Count == 0) { return; }
            bool IsOurs(Submarine sub) => sub != null && mySub.Contains(sub) && !sub.Info.IsOutpost;
            var items = allItems.Where(i => IsOurs(i.Submarine)).ToArray();
            var hulls = allHulls.Where(h => IsOurs(h.Submarine)).ToArray();
            var safety = new WorkSafety(bot, crew.Settings);
            string role = TaskCatalog.Role(bot);
            bool AnyHostileOutside() => characters.Any(enemy => Hostile(enemy) && enemy.CurrentHull == null &&
                WorkSafety.Distance(enemy.WorldPosition, home.WorldPosition) <= crew.Settings.HostileRange);
            bool Hostile(Character target) => target != bot && HumanAIController.IsActive(target) &&
                !target.IsHandcuffed && !HumanAIController.IsFriendly(bot, target);
            bool IsFree(Item i) => StockIsFree(i, bot);

            foreach (string key in keys)
            {
                if (crew.Identifier.Value != TaskCatalog.Auto && crew.Identifier.Value != key) { continue; }
                TaskRule rule = TaskCatalog.Rule(crew.Settings, key);
                if (!rule.Allows(role) || TaskCatalog.Manual.Contains(key)) { continue; }
                var prefab = TaskCatalog.Prefab(key);
                if (prefab?.IgnoreAtOutpost == true && Level.Loaded?.Type == LevelData.LevelType.Outpost) { continue; }
                switch (key)
                {
                    case "fixleaks":
                        var welders = items.Where(i => i.HasTag("weldingequipment".ToIdentifier()) && i.Condition > 0 &&
                            (i.GetRootInventoryOwner() == bot || IsFree(i))).ToArray();
                        if (welders.Length == 0) { break; }
                        bool hasWelder = welders.Any(i => i.GetRootInventoryOwner() == bot && i.OwnInventory?.AllItems.Any(t => t.HasTag(Tags.WeldingFuel) && t.Condition > 0) == true);
                        foreach (var gap in Nearby(gaps.Where(g => IsOurs(g.Submarine) && AIObjectiveFixLeaks.IsValidTarget(g, bot))))
                        {
                            Offer(gap, c => new AIObjectiveFixLeak(gap, bot, c.objectiveManager, isPriority: true),
                                urgency: gap.Open * 8, missingTool: !hasWelder);
                        }
                        break;
                    case "extinguishfires":
                        foreach (var hull in Nearby(hulls.Where(h => AIObjectiveExtinguishFires.IsValidTarget(h, bot))))
                        {
                            Offer(hull, c => new AIObjectiveExtinguishFire(bot, hull, c.objectiveManager), urgency: hull.FireCount * 4);
                        }
                        break;
                    case "rescue":
                        foreach (var patient in Nearby(characters.Where(c => IsOurs(c.Submarine) &&
                            CanRescue(c))))
                        {
                            Offer(patient, c => new AIObjectiveRescue(bot, patient, c.objectiveManager),
                                urgency: patient.IsIncapacitated ? 22 : Math.Clamp(1 - patient.Vitality / Math.Max(1f, patient.MaxVitality), 0, 1) * 12);
                        }
                        break;
                    case "fightintruders":
                    case "assaultenemy":
                        foreach (var enemy in Nearby(characters.Where(c => Hostile(c) && c.CurrentHull != null &&
                            (key == "assaultenemy" || IsOurs(c.Submarine)) &&
                            AIObjectiveFightIntruders.IsValidTarget(c, bot, key == "assaultenemy"))))
                        {
                            Offer(enemy, c => new AIObjectiveCombat(bot, enemy, AIObjectiveCombat.CombatMode.Offensive, c.objectiveManager),
                                resource: "hostile");
                        }
                        break;
                    case "repairsystems":
                    case "repairmechanical":
                    case "repairelectrical":
                        foreach (var item in Nearby(items.Where(i => AIObjectiveRepairItems.IsValidTarget(i, bot) &&
                            (key == "repairsystems" || i.GetComponents<Repairable>().Any(r =>
                                r.RequiredSkills.Any(s => s.Identifier == prefab.AppropriateSkill))))))
                        {
                            Offer(item, c => new AIObjectiveRepairItem(bot, item, c.objectiveManager, isPriority: true),
                                resource: "repair", urgency: (100 - item.ConditionPercentage) * 0.10);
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
                                Offer(station.Item, c => Vanilla(c, prefab, rule.Option, turret), resource: "station", limit: 120);
                            }
                        }
                        break;
                    case "pumpwater":
                        foreach (var item in Nearby(Matching(prefab).Where(i => i.GetComponent<Pump>() is Pump pump &&
                            i.CurrentHull != null && (rule.Option == "pumpout"
                                ? i.CurrentHull.WaterPercentage >= 15 && (!pump.IsOn || pump.FlowPercentage >= 0)
                                : rule.Option == "stoppumping" ? pump.IsOn : !pump.IsOn || pump.FlowPercentage <= 0))))
                        {
                            Offer(item, c => Vanilla(c, prefab, rule.Option, item));
                        }
                        break;
                    case "operatereactor":
                        foreach (var item in Nearby(Matching(prefab)))
                        {
                            ItemComponent component = prefab.GetTargetItemComponent(item);
                            if (HumanAIController.IsItemTargetedBySomeone(component, bot.TeamID, out var operatorBot) && operatorBot != bot ||
                                characters.Any(actor => actor != bot && actor.IsAnySelectedItem(item))) { continue; }
                            Offer(item, c => Vanilla(c, prefab, rule.Option, item), resource: "station", limit: 150);
                        }
                        break;
                    case "return":
                        if (bot.CurrentHull == null || !IsOurs(bot.Submarine))
                        {
                            Offer(bot, c => Vanilla(c, prefab, rule.Option), resource: "return", ignoreTargetRoom: true);
                        }
                        break;
                    case "follow":
                        if (HumanAIController.IsActive(crew.OrderGiver) && crew.OrderGiver != bot)
                        {
                            Offer(crew.OrderGiver, c => Vanilla(c, prefab, rule.Option), limit: 120);
                        }
                        break;
                    case "wait":
                        if (bot.CurrentHull != null && safety.RoomSafe(bot.CurrentHull))
                        {
                            Offer(bot, c => Vanilla(c, prefab, rule.Option), limit: 120);
                        }
                        break;
                    case "findweapon":
                        if (bot.Inventory == null || (role != "securityofficer" && !characters.Any(Hostile))) { break; }
                        bool Armed() => bot.Inventory.AllItems.Any(i => i.HasTag(Tags.Weapon) && i.Condition > 0);
                        if (!Armed()) { GetTagged(Tags.Weapon, 8, true); }
                        if (role == "securityofficer")
                        {
                            if (!bot.Inventory.AllItems.Any(i => i.HasTag("armor".ToIdentifier()))) { GetTagged("armor".ToIdentifier(), -12, true); }
                            if (!bot.Inventory.AllItems.Any(i => i.HasTag("helmet".ToIdentifier()))) { GetTagged("helmet".ToIdentifier(), -15, true); }
                            if (bot.Inventory.AllItems.Any(i => i.Prefab.Identifier == "revolver") &&
                                !bot.Inventory.AllItems.Any(i => i.HasTag("revolverammo".ToIdentifier())))
                            {
                                GetTagged("revolverammo".ToIdentifier(), -5, false);
                            }
                        }
                        break;
                    case "cleanupitems":
                        foreach (var item in Nearby(items.Where(i => i.ParentInventory == null &&
                            i.GetComponent<Pickable>() != null && IsFree(i) && i.AllowStealing && i.Condition > 0)))
                        {
                            Offer(item, c => new AIObjectiveCleanupItem(item, bot, c.objectiveManager), resource: "item");
                        }
                        break;
                    case "deconstructitems":
                        foreach (var item in Nearby(items.Where(i => Item.DeconstructItems.Contains(i) && IsFree(i))))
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
                        if (!safety.HasGear(needsSuit) && (crew.Identifier.Value == key || hulls.Any(h => h.WaterPercentage >= crew.Settings.FloodPercent)))
                        {
                            Offer(bot, c => safety.PrepareGear(needsSuit, c.objectiveManager), ignoreTargetRoom: true);
                        }
                        break;
                    case TaskCatalog.Oxygen:
                        if (items.Count(i => i.HasTag(Tags.OxygenSource) && i.ConditionPercentage > 50) >= 4 &&
                            crew.Identifier.Value != key) { break; }
                        var loader = TaskCatalog.Prefab("loaditems");
                        var oxygenOption = "oxygentanks".ToIdentifier();
                        var oxygenTags = loader.GetTargetItems(oxygenOption);
                        foreach (var station in Nearby(items.Where(i => AIObjectiveLoadItems.IsValidTarget(i, bot, oxygenTags,
                            AIObjectiveLoadItems.ItemCondition.Full))))
                        {
                            if (items.Any(i => IsFree(i) && i.HasTag(Tags.OxygenSource) && i.ConditionPercentage < 70))
                            {
                                Offer(station, c => new AIObjectiveLoadItem(station, oxygenTags, AIObjectiveLoadItems.ItemCondition.Full,
                                    oxygenOption, bot, c.objectiveManager, priorityModifier: 1), resource: "supply");
                            }
                        }
                        break;
                    case TaskCatalog.Fabricate:
                    case TaskCatalog.Recycle:
                        StockPlanner.Offer(crew, home, items, safety, key,
                            (target, create, urgency, resource, variant, limit, claims) =>
                                Offer(target, create, urgency, resource, variant, limit, otherReservations: claims));
                        break;
                    default:
                        if (prefab == null) { break; }
                        if (prefab.IsReport)
                        {
                            foreach (var hull in Nearby(hulls.Where(h => ReportNeeded(key, h) &&
                                !session.CrewManager.ActiveOrders.Any(a => a.Order.Identifier == prefab.Identifier && a.Order.TargetEntity == h))))
                            {
                                Offer(hull, c => new CrewActionObjective(bot, c.objectiveManager, hull, () =>
                                    session.CrewManager.AddOrder(new Order(prefab, hull, null, bot), prefab.FadeOutTime)));
                            }
                            break;
                        }
                        if (key == "loaditems" || key == "refuelitems")
                        {
                            IEnumerable<Identifier> options = rule.Option == "" && prefab.Options.Length > 0
                                ? prefab.Options : new[] { rule.Option.ToIdentifier() };
                            foreach (Identifier option in options)
                            {
                                var tags = prefab.GetTargetItems(option);
                                var condition = key == "refuelitems" || option == "turretammo"
                                    ? AIObjectiveLoadItems.ItemCondition.Empty : AIObjectiveLoadItems.ItemCondition.Full;
                                foreach (var item in Nearby(items.Where(i => AIObjectiveLoadItems.IsValidTarget(i, bot, tags, condition))))
                                {
                                    Offer(item, c => new AIObjectiveLoadItem(item, tags, condition, option, bot, c.objectiveManager,
                                        priorityModifier: 1), resource: "supply", variant: option.Value);
                                }
                            }
                            break;
                        }
                        var matching = Nearby(Matching(prefab)).ToArray();
                        foreach (var item in matching)
                        {
                            Offer(item, c => Vanilla(c, prefab, rule.Option, item), limit: 75);
                        }
                        if (matching.Length == 0 && !prefab.MustSetTarget &&
                            (prefab.CanBeGeneralized || key == "prepareforexpedition" || key == "prepareforboarding"))
                        {
                            Offer(bot, c => Vanilla(c, prefab, rule.Option), ignoreTargetRoom: true);
                        }
                        break;
                }

                void GetTagged(Identifier tag, int urgency, bool equip)
                {
                    foreach (var item in Nearby(items.Where(i => i.GetRootInventoryOwner() is not Character && IsFree(i) &&
                        i.Condition > 0 && i.HasTag(tag))))
                    {
                        Offer(item, c => new AIObjectiveGetItem(bot, item, c.objectiveManager, equip) { MustBeSpecificItem = true },
                            urgency, resource: "item");
                    }
                }

                void Offer(ISpatialEntity target, Func<CrewObjective, AIObjective> create, double urgency = 0,
                           string resource = null, string variant = "", int limit = 70, bool missingTool = false,
                           bool ignoreTargetRoom = false, IReadOnlyList<Reservation> otherReservations = null)
                {
                    ushort id = target is Entity entity ? entity.ID : bot.ID;
                    var workKey = new WorkKey(key, id, variant);
                    if (cooldowns.ContainsKey((bot, workKey))) { return; }
                    Hull room = ignoreTargetRoom ? null : WorkSafety.RoomOf(target);
                    var path = safety.Evaluate(ignoreTargetRoom ? null : target, room, key);
                    if (!path.allowed) { return; }
                    if (path.gear && (!items.Any(i => IsFree(i) &&
                        (i.HasTag(Tags.HeavyDivingGear) || (!path.suit && i.HasTag(Tags.LightDivingGear))) && i.Condition > 0) ||
                        !items.Any(i => IsFree(i) && i.HasTag(Tags.OxygenSource) && i.ConditionPercentage >= crew.Settings.MinOxygen)))
                    { return; }
                    double penalty = path.danger + (path.gear ? crew.Settings.GearPenalty : 0) +
                        (missingTool ? crew.Settings.GearPenalty * 0.5 : 0);
                    double score = rule.Score(crew.Settings, role, path.distance, penalty, urgency);
                    if (crew.Work?.Key == workKey) { score += 5; }
                    Reservation reservation = key == TaskCatalog.Fabricate
                        ? new Reservation(resource ?? key, mySub.Min(sub => sub.ID), variant)
                        : new Reservation(resource ?? key, id);
                    var candidate = new Work(workKey, reservation, target, room, create, score, path.gear, path.suit,
                        limit, otherReservations ?? Array.Empty<Reservation>());
                    picks.Add((crew, crew.ReuseInProgress(candidate)));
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
                    !characters.Any(other => other.CurrentHull == patient.CurrentHull && Hostile(other));
            }

            bool ReportNeeded(string task, Hull hull) => task switch
            {
                "reportfire" => hull.FireCount > 0,
                "reportbreach" => gaps.Any(g => WorkSafety.RoomOf(g) == hull),
                "reportintruders" => characters.Any(c => c.CurrentHull == hull && Hostile(c)),
                "reportbrokendevices" => items.Any(i => i.CurrentHull == hull && i.ConditionPercentage < 25 && i.GetComponent<Repairable>() != null),
                "reportballastflora" => hull.BallastFlora != null,
                "requestfirstaid" => bot.CurrentHull == hull && bot.Vitality < bot.MaxVitality * 0.6,
                _ => false
            };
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
