using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace GetBackToWork
{
    internal sealed class WorkSafety
    {
        private readonly Character bot;
        private readonly HumanAIController ai;
        private readonly CrewSettings settings;
        private readonly HashSet<Hull> hostileRooms;
        private readonly Dictionary<Hull, (bool reachable, bool air, bool suit, double distance)> paths = new();

        public WorkSafety(Character bot, CrewSettings settings, HashSet<Hull> hostileRooms = null)
        {
            this.bot = bot;
            ai = (HumanAIController)bot.AIController;
            this.settings = settings;
            this.hostileRooms = hostileRooms;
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

        public bool RoomSafe(Hull room) => room != null && !FireIn(room) && !InDanger(room) && !NeedsAir(room, out _);

        private bool InDanger(Hull room) => hostileRooms?.Contains(room) ??
            ai.VisibleHulls.Contains(room) && Character.CharacterList.Any(enemy => enemy.CurrentHull == room &&
                HumanAIController.IsActive(enemy) && !enemy.IsHandcuffed && !HumanAIController.IsFriendly(bot, enemy));

        private bool AllowsHazard(Hull room, string task)
        {
            if (task.StartsWith("report", StringComparison.Ordinal) || task == "requestfirstaid")
            {
                return room == bot.CurrentHull;
            }
            return (!FireIn(room) || task == "extinguishfires") &&
                (!InDanger(room) || task is "fightintruders" or "assaultenemy");
        }

        public bool CanWorkAt(Hull room, string task)
        {
            if (room == null) { return task == "return" || task == "exploreoutside" || task == "assaultenemy"; }
            if (!AllowsHazard(room, task)) { return false; }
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
                    ? (true, false, false, distance, 18)
                    : default;
            }

            bool fire = FireIn(room);
            if (!AllowsHazard(room, task) ||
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
            return (true, air && !HasGear(suit), suit, distance, fire ? 18 : 0);
        }

        public bool IsDragRouteRoom(Hull room, Character patient)
        {
            if (room == null) { return false; }
            if (room == bot.CurrentHull) { return CanWorkAt(room, TaskCatalog.Evacuate); }
            return !FireIn(room) && !InDanger(room) && (!NeedsAir(room, out bool suit) ||
                HasGear(suit) && (patient == null || CrewRescue.HasProtection(patient, suit, settings.MinOxygen)));
        }

        public bool CanDragTo(Hull destination, Character patient)
        {
            if (destination == bot.CurrentHull) { return RoomSafe(destination); }
            return RoomSafe(destination) && FindRoute(destination, patient).reachable;
        }

        private (bool reachable, bool air, bool suit, double distance) FindRoute(Hull destination, Character patient = null)
        {
            var path = ai.PathSteering?.PathFinder?.FindPath(bot.SimPosition,
                Submarine.GetRelativeSimPosition(bot, destination), bot.Submarine,
                startNodeFilter: n => n.Waypoint.CurrentHull == bot.CurrentHull,
                endNodeFilter: n => n.Waypoint.CurrentHull == destination,
                nodeFilter: n => n.Waypoint.CurrentHull != null &&
                    (patient == null
                        ? n.Waypoint.CurrentHull == destination || n.Waypoint.CurrentHull == bot.CurrentHull ||
                          !FireIn(n.Waypoint.CurrentHull) && !InDanger(n.Waypoint.CurrentHull)
                        : IsDragRouteRoom(n.Waypoint.CurrentHull, patient)),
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
