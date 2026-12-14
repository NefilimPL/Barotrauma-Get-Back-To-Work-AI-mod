using System;
using Barotrauma;

namespace GetBackToWork
{
    internal sealed class CrewObjective : AIObjective
    {
        private Work work;
        private Item cleanupCargo;
        private AIObjective child;
        private bool preparing;
        private float elapsed;
        private float reviewTimer;
        private float retryDelay;

        public CrewObjective(Character character, AIObjectiveManager manager, Order order, float modifier)
            : base(character, manager, modifier)
        {
            Identifier = order.Identifier;
            OrderGiver = order.OrderGiver;
            AllowReplacementByShipCommandManager = false;
            AbandonWhenCannotCompleteSubObjectives = false;
            CrewPlanner.Invalidate();
        }

        public override Identifier Identifier { get; set; }
        public Character OrderGiver { get; }
        public CrewSettings Settings => SettingsStore.Current;
        public bool Preparing => preparing;
        public static string Activity(HumanAIController ai)
        {
            var manager = ai.ObjectiveManager;
            if (manager.GetOrder<CrewObjective>() is not CrewObjective crew) { return ""; }
            if (!crew.Available) { return "paused"; }
            if (manager.CurrentObjective == crew && crew.Work is Work current)
            {
                return crew.Preparing ? "safety" : current.Key.Task;
            }
            if (manager.CurrentObjective is AIObjectiveCombat combat)
            {
                return combat.Mode == AIObjectiveCombat.CombatMode.Retreat ? "retreat" : "fightintruders";
            }
            if (manager.CurrentObjective is AIObjectiveFindSafety) { return "safety"; }
            string task = manager.CurrentObjective?.Identifier.Value;
            return task != null && TaskCatalog.IsKnown(task) ? task : "idle";
        }
        public override bool AllowMultipleInstances => true;
        public override bool KeepDivingGearOn => work != null;
        public override bool ForceRun => CarryingCleanup;
        protected override bool AllowOutsideSubmarine => true;
        protected override bool AllowInFriendlySubs => true;
        public Work Work => work;
        private bool CarryingCleanup => work?.Key.Task == "cleanupitems" &&
            work.Target is Item { Removed: false } item && item.IsOwnedBy(character);
        public Item CleanupCargo => cleanupCargo is { Removed: false } item && item.IsOwnedBy(character) ? item : null;

        public bool CanTakeWork(WorkPriority priority)
        {
            if (work == null) { return priority == WorkPriority.Emergency || retryDelay <= 0f; }
            if (priority == WorkPriority.Routine && CarryingCleanup) { return false; }
            return priority > work.Priority &&
                (priority == WorkPriority.Emergency || elapsed >= Settings.TaskCommitmentSeconds);
        }

        public bool Available
        {
            get
            {
                if (!CrewPlugin.Active || !Settings.Enabled || character.Removed || character.IsIncapacitated ||
                    character.IsDead || !character.IsBot || !character.IsOnPlayerTeam || GameMain.NetworkMember?.IsClient == true)
                {
                    return false;
                }
                if (objectiveManager.ForcedOrder != null) { return false; }
                Order highest = null;
                foreach (var order in objectiveManager.CurrentOrders)
                {
                    if (Settings.IsAllowed(order.Identifier.Value, TaskCatalog.Role(character)) &&
                        (highest == null || order.ManualPriority > highest.ManualPriority)) { highest = order; }
                }
                return highest?.Objective == this;
            }
        }

        public override void Update(float deltaTime)
        {
            if (Available)
            {
                if (retryDelay > 0f)
                {
                    retryDelay = Math.Min(retryDelay, Settings.TaskCommitmentSeconds) - deltaTime;
                    if (retryDelay <= 0f) { CrewPlanner.Invalidate(); }
                }
                if (work != null && objectiveManager.CurrentObjective == this) { elapsed += deltaTime; }
                if (child?.IsCompleted == true || child is CrewCleanupObjective { Delivered: true })
                {
                    bool wasPreparing = preparing;
                    StopChild();
                    if (!wasPreparing) { CrewPlanner.Finished(this, work); }
                }
                if (work != null && (child?.CanBeCompleted == false || elapsed > work.TimeLimit))
                {
                    CrewPlanner.SkipTemporarily(this, work);
                    DelayAfterInterruption();
                }
                reviewTimer -= deltaTime;
                if (work != null && reviewTimer <= 0f)
                {
                    reviewTimer = 0.25f;
                    if (!WorkStillAllowed())
                    {
                        CrewPlanner.Finished(this, work);
                        DelayAfterInterruption();
                    }
                }
                CrewPlanner.Update();
            }
            else
            {
                Assign(null);
                retryDelay = 0f;
            }
            base.Update(deltaTime);
        }

        public void Assign(Work next)
        {
            if (work == next) { return; }
            if (CarryingCleanup) { cleanupCargo = (Item)work.Target; }
            else if (CleanupCargo == null) { cleanupCargo = null; }
            StopChild();
            elapsed = 0;
            reviewTimer = 0;
            retryDelay = 0f;
            work = next;
            if (character.AIController is HumanAIController ai) { ai.SortTimer = 0f; }
        }

        public void Promote(WorkPriority priority) => work = work with { Priority = priority };

        private void DelayAfterInterruption() => retryDelay = Math.Min(2f, Settings.TaskCommitmentSeconds);

        public override void OnDeselected()
        {
            StopChild();
            base.OnDeselected();
        }

        private void StopChild()
        {
            if (child is AIObjectiveOperateItem operation && operation.GetTarget()?.Item is Item station &&
                character.SelectedItem == station)
            {
                character.SelectedItem = null;
            }
            child?.OnDeselected();
            child = null;
            subObjectives.Clear();
            preparing = false;
        }

        public override bool IgnoreUnsafeHulls => work?.Key.Task == "extinguishfires";

        protected override float GetPriority() =>
            Available && work != null ? objectiveManager.GetOrderPriority(this) : 0;

        protected override bool CheckObjectiveState() => false;

        private bool WorkStillAllowed()
        {
            if (!Settings.IsAllowed(work.Key.Task, TaskCatalog.Role(character)) || work.Target is Entity { Removed: true } ||
                work.StillNeeded?.Invoke() == false) { return false; }
            if (work.Room == null || preparing) { return true; }
            var room = WorkSafety.RoomOf(work.Target);
            var safety = new WorkSafety(character, Settings);
            if (work.NeedsGear && child == null) { return true; }
            if (work.Key.Task == "operateweapons" && work.Target is Item station && CrewPlanner.UserAt(station, character))
            {
                return false;
            }
            if (work.Key.Task == "extinguishfires" && character.Vitality < character.MaxVitality * 0.30f &&
                WorkSafety.FireIn(room)) { return false; }
            return safety.CanWorkAt(room, work.Key.Task);
        }

        protected override void Act(float deltaTime)
        {
            if (work == null || child != null) { return; }
            var safety = new WorkSafety(character, Settings);
            preparing = work.NeedsGear && !safety.HasGear(work.NeedsSuit);
            var activeWork = work;
            child = preparing
                ? safety.PrepareGear(work.NeedsSuit, objectiveManager)
                : work.Create(this);
            if (child != null)
            {
                var vanillaAbort = child.AbortCondition;
                child.AbortCondition = objective => vanillaAbort?.Invoke(objective) == true ||
                    objective.SourceObjective != this || work?.Key != activeWork.Key ||
                    (!preparing && WorkSafety.FireIn(WorkSafety.RoomOf(work.Target)) &&
                     work.Key.Task != "extinguishfires");
                AddSubObjective(child);
                child.OnSelected();
            }
            else
            {
                CrewPlanner.SkipTemporarily(this, work);
                DelayAfterInterruption();
            }
        }
    }
}
