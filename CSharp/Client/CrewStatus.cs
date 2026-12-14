using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Barotrauma;
using Barotrauma.Networking;
using Microsoft.Xna.Framework;

namespace SmarterCrew
{
    public sealed partial class CrewPlugin
    {
        private sealed record StatusLine(GUITextBlock Name, GUITextBlock Label, Alignment OriginalAlignment);
        private static readonly ConditionalWeakTable<GUIComponent, StatusLine> statusLines = new();
        private static Dictionary<ushort, string> activity = new();
        private static GameClient activityClient;
        private static GameSession activitySession;
        private static double lastActivity;
        private static double nextStatusUpdate;

        private static void ReceiveActivity(IReadMessage message)
        {
            if (!Active || GameMain.Client == null || GameMain.GameSession == null) { return; }
            try
            {
                ushort count = message.ReadUInt16();
                if (count > 512) { return; }
                var incoming = new Dictionary<ushort, string>(count);
                for (int i = 0; i < count; i++)
                {
                    ushort id = message.ReadUInt16();
                    string key = message.ReadString();
                    if (key is "idle" or "paused" or "retreat" or "safety" || Array.IndexOf(TaskCatalog.Keys, key) >= 0)
                    {
                        incoming[id] = key;
                    }
                }
                activityClient = GameMain.Client;
                activitySession = GameMain.GameSession;
                activity = incoming;
                lastActivity = CrewPlanner.Now;
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or System.IO.IOException)
            {
                // Keep the previous snapshot until the next complete update.
            }
        }

        private static void ClearCrewStatus()
        {
            foreach (var entry in statusLines) { SetStatusLine(entry.Value, ""); }
            statusLines.Clear();
            activity.Clear();
            activityClient = null;
            activitySession = null;
            lastActivity = 0;
        }

        private static void UpdateCrewStatus(CrewManager __instance)
        {
            if (!Active || __instance.crewList == null || CrewPlanner.Now < nextStatusUpdate) { return; }
            nextStatusUpdate = CrewPlanner.Now + 0.25;
            bool remote = GameMain.Client != null;
            bool fresh = remote && activityClient == GameMain.Client && activitySession == GameMain.GameSession && CrewPlanner.Now - lastActivity < 4;
            foreach (var row in __instance.crewList.Content.Children)
            {
                if (row.UserData is not Character bot || !bot.IsBot || bot.Removed || bot.IsDead) { continue; }
                var orders = __instance.GetCurrentOrderIconList(row);
                var icon = orders?.Content.FindChild(component =>
                    component.UserData is Order order && TaskCatalog.IsCustom(order.Identifier.Value));
                string key = "";
                if (icon != null)
                {
                    if (fresh) { activity.TryGetValue(bot.ID, out key); }
                    else if (!remote && bot.AIController is HumanAIController ai) { key = CrewObjective.Activity(ai); }
                    else { key = "sync"; }
                }
                if (string.IsNullOrEmpty(key))
                {
                    if (statusLines.TryGetValue(row, out var previous)) { SetStatusLine(previous, ""); }
                    continue;
                }
                var name = row.GetChild<GUILayoutGroup>()?.GetChildByUserData("name") as GUITextBlock;
                if (name == null) { continue; }
                var line = statusLines.GetValue(row, _ => new StatusLine(name,
                    new GUITextBlock(new RectTransform(new Vector2(1f, 0.52f), name.RectTransform, Anchor.BottomLeft),
                        "", font: GUIStyle.SmallFont, textAlignment: Alignment.CenterLeft) { CanBeFocused = false },
                    name.TextAlignment));
                string description = key switch
                {
                    "idle" => L("Czeka na zadanie", "Waiting for work"),
                    "paused" => L("Automatyzacja wstrzymana", "Automation paused"),
                    "retreat" => L("Wycofuje się", "Retreating"),
                    "safety" => L("Szuka schronienia", "Seeking safety"),
                    "sync" => L("Odczyt zadania…", "Waiting for activity…"),
                    "rescue" => L("Leczy rannych", "Treating patients"),
                    "extinguishfires" => L("Gasi pożar", "Fighting fire"),
                    "operatereactor" => L("Obsługuje reaktor", "Tending reactor"),
                    "fightintruders" => L("Walczy", "Fighting"),
                    "fixleaks" => L("Uszczelnia kadłub", "Sealing breaches"),
                    "findweapon" => L("Dozbraja się", "Arming"),
                    "operateweapons" => L("Obsługuje działko", "Manning a turret"),
                    "repairsystems" => L("Naprawia", "Repairing"),
                    "cleanupitems" => L("Sprząta", "Cleaning up"),
                    "pumpwater" => L("Odpompowuje wodę", "Pumping water"),
                    TaskCatalog.Patrol => L("Patroluje", "Patrolling"),
                    TaskCatalog.Gear => L("Szuka sprzętu", "Getting gear"),
                    _ => TaskName(key)
                };
                SetStatusLine(line, description);
                string details = Array.IndexOf(TaskCatalog.Keys, key) >= 0 ? TaskName(key) : description;
                icon.ToolTip = L("Praca automatyczna", "Automatic duties") + "\n" + details;
            }
        }

        private static void SetStatusLine(StatusLine line, string text)
        {
            bool visible = text.Length > 0;
            line.Label.Visible = visible;
            var alignment = visible ? Alignment.TopLeft : line.OriginalAlignment;
            if (line.Name.TextAlignment != alignment) { line.Name.TextAlignment = alignment; }
            if (!visible || line.Label.Rect.Width <= 0) { return; }
            var shortened = ToolBox.LimitString(text, GUIStyle.SmallFont, line.Label.Rect.Width);
            if (line.Label.Text.ToString() != shortened.Value) { line.Label.Text = shortened; }
            line.Label.ToolTip = text;
        }
    }
}
