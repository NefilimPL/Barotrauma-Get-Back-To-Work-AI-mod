using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Barotrauma.Networking;

namespace GetBackToWork
{
    internal sealed class CrewActionObjective : AIObjective
    {
        private readonly Action action;

        public CrewActionObjective(Character bot, AIObjectiveManager manager, Action action) : base(bot, manager, 1)
        {
            this.action = action;
        }

        public override Identifier Identifier { get; set; } = "getbacktowork_report".ToIdentifier();
        protected override bool CheckObjectiveState() => false;

        protected override void Act(float deltaTime)
        {
            action();
            IsCompleted = true;
        }
    }

    internal static class Reports
    {
        public static bool CanSend(string key, Hull room) =>
            GameMain.GameSession?.CrewManager is CrewManager manager &&
            !manager.ActiveOrders.Any(active => active.Order.TargetEntity == room && active.Order.Identifier == key);

        public static bool NeedsReport(string key, Character bot, Hull room, Character[] hostiles, Item[] repairs)
        {
            if (!CanSend(key, room)) { return false; }
            return key switch
            {
                "reportfire" => room.FireCount > 0,
                "reportbreach" => room.ConnectedGaps.Any(gap => !gap.IsRoomToRoom && gap.Open > 0.01f),
                "reportintruders" => hostiles.Any(enemy => enemy.CurrentHull == room),
                "reportballastflora" => HumanAIController.IsBallastFloraNoticeable(bot, room),
                "reportbrokendevices" => repairs.Any(item => item.CurrentHull == room &&
                    item.Repairables.Any(repairable => repairable.IsBelowRepairIconThreshold)),
                "requestfirstaid" => bot.Vitality < bot.MaxVitality * 0.65f,
                _ => false
            };
        }

        public static void Send(OrderPrefab prefab, Character bot, Hull room)
        {
            if (prefab == null || bot.CurrentHull != room || bot.SpeechImpediment >= 100f ||
                !CanSend(prefab.Identifier.Value, room)) { return; }
            var order = new Order(prefab, room, null, bot);
            if (GameMain.GameSession.CrewManager.AddOrder(order, order.FadeOutTime))
            {
                bot.Speak(order.GetChatMessage("", room.DisplayName.Value, givingOrderToSelf: false), ChatMessageType.Order);
            }
        }
    }
}
