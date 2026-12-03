using System;
using Barotrauma;
using System.Linq;

namespace SmarterCrew
{
    internal sealed class CrewObjective : AIObjective
    {
        private Work work;
        private AIObjective child;
        private bool preparing;
        private float elapsed;

        public CrewObjective(Character character, AIObjectiveManager manager, Order order, float modifier)
            : base(character, manager, modifier)
        {
            Identifier = order.Identifier;
            OrderGiver = order.OrderGiver;
            AllowReplacementByShipCommandManager = false;
            AbandonWhenCannotCompleteSubObjectives = false;
        }

        public override Identifier Identifier { get; set; }
        public Character OrderGiver { get; }
        public CrewSettings Settings => SettingsStore.Current;
        public override bool AllowMultipleInstances => true;
        public override bool KeepDivingGearOn => work != null || Identifier == TaskCatalog.Gear &&
            Available && TaskCatalog.Rule(Settings, TaskCatalog.Gear).Allows(TaskCatalog.Role(character));
        protected override bool AllowOutsideSubmarine => true;
        protected override bool AllowInFriendlySubs => true;
        public Work Work => work;

        public bool Available
        {
            get
            {
                if (!CrewPlugin.Active || !Settings.Enabled || character.Removed || character.IsIncapacitated ||
                    character.IsDead || !character.IsBot || !character.IsOnPlayerTeam || GameMain.NetworkMember?.IsClient == true)
                {
                    return false;
                }
                var highest = objectiveManager.CurrentOrders.OrderByDescending(o => o.ManualPriority).FirstOrDefault();
                return highest?.Objective == this && objectiveManager.ForcedOrder == null;
            }
        }

        public override void Update(float deltaTime)
        {
            if (Available)
            {
                CrewPlanner.Update();
                if (work != null && !WorkStillAllowed())
                {
                    Assign(null);
                    CrewPlanner.Invalidate();
                }
                elapsed += deltaTime;
                if ((child != null && !child.CanBeCompleted) || (work != null && elapsed > work.TimeLimit))
                {
                    CrewPlanner.SkipTemporarily(this, work);
                }
            }
            else if (work != null)
            {
                Assign(null);
            }
            base.Update(deltaTime);
        }

        public Work ReuseInProgress(Work next)
        {
            if (child == null || work?.Key != next.Key || work.NeedsGear != next.NeedsGear || work.NeedsSuit != next.NeedsSuit)
            {
                return next;
            }
            return work with { Room = next.Room, Score = next.Score };
        }

        public void Assign(Work next)
        {
            if (work != null && next != null && work.Key == next.Key && work.NeedsGear == next.NeedsGear &&
                work.NeedsSuit == next.NeedsSuit) { work = next; return; }
            StopChild();
            elapsed = 0;
            work = next;
        }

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

        protected override bool CheckObjectiveState()
        {
            if (work != null && (!WorkStillAllowed() || (work.Target is Entity entity && entity.Removed)))
            {
                Assign(null);
                CrewPlanner.Invalidate();
            }
            if (child?.IsCompleted == true)
            {
                bool wasPreparing = preparing;
                StopChild();
                if (wasPreparing) { CrewPlanner.Invalidate(); }
                else { CrewPlanner.Finished(this, work); }
            }
            return false;
        }

        private bool WorkStillAllowed()
        {
            if (!Available || !TaskCatalog.Rule(Settings, work.Key.Task).Allows(TaskCatalog.Role(character))) { return false; }
            if (work.Room == null || preparing) { return true; }
            var room = WorkSafety.RoomOf(work.Target);
            var safety = new WorkSafety(character, Settings);
            if (work.NeedsGear && child == null) { return true; }
            if (work.Key.Task == "operateweapons" && work.Target is Item station && StockPlanner.UserAt(station, character))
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
                    (!preparing && WorkSafety.FireIn(work.Room) && work.Key.Task != "extinguishfires" && work.Key.Task != "rescue");
                AddSubObjective(child);
                child.OnSelected();
            }
            else { CrewPlanner.Finished(this, work); }
        }
    }
}
