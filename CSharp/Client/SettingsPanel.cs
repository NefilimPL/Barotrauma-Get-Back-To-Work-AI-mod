using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Barotrauma;
using Barotrauma.LuaCs;
using Barotrauma.Networking;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace SmarterCrew
{
    public sealed partial class CrewPlugin
    {
        private const int ModCategory = 172;
        private static GUIFrame panel;
        private static GUITextBlock status;
        private static GameClient requestingClient;
        private static double responseDeadline;

        partial void InstallPlatform(Harmony patcher)
        {
            Patch(patcher, typeof(CrewManager), "GetAvailableCategories", typeof(CrewPlugin), nameof(AddOrderCategory));
            Patch(patcher, typeof(SettingsMenu), nameof(SettingsMenu.Create), typeof(CrewPlugin), nameof(AddSettingsButton));
            Patch(patcher, typeof(SettingsMenu), nameof(SettingsMenu.Close), typeof(CrewPlugin), nameof(CloseSettingsPanel));
            Patch(patcher, typeof(GUI), nameof(GUI.Update), typeof(CrewPlugin), nameof(CheckPermissionAndTimeout));
        }

        partial void StartNetworking()
        {
            Network.Receive(StateChannel, ReceiveState);
        }

        partial void ClosePlatform() => CloseSettingsPanel();
        private static INetworkingService Network => LuaCsSetup.Instance.NetworkingService;

        private static void AddOrderCategory(ref List<OrderCategory> __result)
        {
            var category = (OrderCategory)ModCategory;
            if (TaskCatalog.Prefab(TaskCatalog.Auto) != null && !__result.Contains(category)) { __result.Add(category); }
        }

        private static bool CanEdit() => Active &&
            (GameMain.Client?.HasPermission(ClientPermissions.ManageSettings) ?? GameMain.NetworkMember == null);

        private static void AddSettingsButton(SettingsMenu __result)
        {
            if (!CanEdit()) { return; }
            var mainParent = __result.mainFrame.RectTransform;
            var button = new GUIButton(new RectTransform(new Vector2(0.20f, 0.060f), mainParent, Anchor.TopRight)
                { RelativeOffset = new Vector2(0.02f, 0.02f) }, "Smarter-er AI");
            button.OnClicked = (_, _) =>
            {
                Open(mainParent);
                return true;
            };
        }

        private static void CheckPermissionAndTimeout()
        {
            if (panel == null) { return; }
            if (!CanEdit() || (requestingClient != null && GameMain.Client != requestingClient))
            {
                CloseSettingsPanel();
                return;
            }
            if (responseDeadline > 0 && CrewPlanner.Now >= responseDeadline)
            {
                responseDeadline = 0;
                status.Text = L("Serwer nie odpowiedział. Zamknij panel i otwórz go ponownie.",
                    "The server did not respond. Close and reopen this panel.");
            }
        }

        private static void CloseSettingsPanel()
        {
            if (panel != null) { panel.RectTransform.Parent = null; }
            panel = null;
            status = null;
            requestingClient = null;
            responseDeadline = 0;
        }

        private static string L(string polish, string english) =>
            GameSettings.CurrentConfig.Language.ToString().Equals("Polish", StringComparison.OrdinalIgnoreCase) ? polish : english;

        private static void Open(RectTransform parent)
        {
            if (!CanEdit()) { return; }
            CloseSettingsPanel();
            panel = new GUIFrame(new RectTransform(Vector2.One, parent), "GUIBackgroundBlocker");
            requestingClient = GameMain.Client;
            if (requestingClient == null)
            {
                Render(SettingsStore.Decode(SettingsStore.Encode(SettingsStore.Current)), SettingsStore.Revision, 0);
                return;
            }

            var loading = CreateWindow();
            status = new GUITextBlock(new RectTransform(new Vector2(0.95f, 0.10f), loading.RectTransform, Anchor.Center),
                L("Odczyt ustawień serwera…", "Reading server settings…"), font: GUIStyle.Font, wrap: true);
            responseDeadline = CrewPlanner.Now + 10;
            if (Network.IsActive) { Network.SendToServer(Network.Start(ReadChannel)); }
        }

        private static GUIFrame CreateWindow()
        {
            panel.ClearChildren();
            var frame = new GUIFrame(new RectTransform(new Vector2(0.98f, 0.98f), panel.RectTransform, Anchor.Center));
            var close = new GUIButton(new RectTransform(new Vector2(0.13f, 0.066f), frame.RectTransform, Anchor.TopRight)
                { RelativeOffset = new Vector2(0.02f, 0.02f) }, L("Zamknij", "Close"));
            close.OnClicked = (_, _) => { CloseSettingsPanel(); return true; };
            return frame;
        }

        private static void ReceiveState(IReadMessage message)
        {
            if (panel == null || !CanEdit() || requestingClient == null || GameMain.Client != requestingClient) { return; }
            try
            {
                byte response = message.ReadByte();
                int revision = message.ReadInt32();
                int length = message.ReadUInt16();
                if (length is <= 0 or > SettingsStore.MaxBytes) { return; }
                Render(SettingsStore.Decode(message.ReadBytes(length)), revision, response);
                responseDeadline = 0;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is JsonException || ex is IOException || ex is IndexOutOfRangeException)
            {
                status.Text = L("Nieprawidłowa odpowiedź serwera.", "Invalid server response.");
            }
        }

        private static void Render(CrewSettings draft, int revision, byte response)
        {
            var frame = CreateWindow();
            var area = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.84f), frame.RectTransform, Anchor.BottomCenter)
                { RelativeOffset = new Vector2(0, 0.03f) })
            { RelativeSpacing = 0.014f, Stretch = true };
            new GUITextBlock(new RectTransform(new Vector2(0.76f, 0.08f), frame.RectTransform, Anchor.TopLeft)
                { RelativeOffset = new Vector2(0.03f, 0.012f) }, "Smarter-er AI", font: GUIStyle.LargeFont);
            var list = new GUIListBox(new RectTransform(new Vector2(1f, 0.80f), area.RectTransform));
            var footer = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), area.RectTransform), isHorizontal: true)
            { RelativeSpacing = 0.015f };
            var save = new GUIButton(new RectTransform(new Vector2(0.24f, 1f), footer.RectTransform), L("Zastosuj", "Apply"));
            var defaults = new GUIButton(new RectTransform(new Vector2(0.22f, 1f), footer.RectTransform), L("Domyślne", "Defaults"));
            var statusText = response switch
            {
                1 => L("Zapisano.", "Settings saved."),
                2 => L("Ustawienia zmieniły się na serwerze. Wczytano bieżącą wersję.", "Settings changed on the server. Current values were loaded."),
                3 => L("Serwer odrzucił zapis. Wczytano bieżącą wersję.", "The server rejected the change. Current values were loaded."),
                _ => ""
            };
            status = new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), area.RectTransform), statusText, wrap: true);
            var readers = new List<Func<bool>>();

            Toggle(Row(), L("Włącz automatyczną pracę AI", "Enable automatic AI duties"), draft.Enabled, value => draft.Enabled = value);
            Number(L("Odstęp między przydziałami (s)", "Time between assignments (s)"), draft.ScanSeconds, n => draft.ScanSeconds = n);
            Number(L("Premia za bliskość", "Proximity bonus"), draft.ProximityBonus, n => draft.ProximityBonus = n);
            Number(L("Kara za brak sprzętu", "Missing equipment penalty"), draft.GearPenalty, n => draft.GearPenalty = n);
            Number(L("Kara za zagrożenie", "Hazard penalty"), draft.DangerPenalty, n => draft.DangerPenalty = n);
            Number(L("Minimalny tlen (%)", "Minimum oxygen (%)"), draft.MinOxygen, n => draft.MinOxygen = n);
            Number(L("Próg zalania (%)", "Flood threshold (%)"), draft.FloodPercent, n => draft.FloodPercent = n);
            Number(L("Zasięg wykrywania wrogów poza okrętem", "External hostile detection range"), draft.HostileRange, n => draft.HostileRange = n);
            Number(L("Odstęp między ulepszeniami (s)", "Time between quality upgrades (s)"), draft.UpgradeSeconds, n => draft.UpgradeSeconds = n);
            Toggle(Row(), L("Zakładaj poszkodowanym sprzęt oddechowy", "Equip patients with breathing gear"), draft.EquipPatients, n => draft.EquipPatients = n);
            Toggle(Row(), L("Recykling także nadwyżek tej samej jakości", "Recycle excess items of equal quality"), draft.RecycleUnneededStock,
                n => draft.RecycleUnneededStock = n);
            Text(L("Docelowe zapasy (id=ilość)", "Stock targets (id=count)"), draft.StockTargets, n => draft.StockTargets = n);
            Text(L("Przedmioty do ulepszania (id)", "Items eligible for upgrades (id)"), draft.UpgradeItems, n => draft.UpgradeItems = n);
            Text(L("Przedmioty do recyklingu (id)", "Items eligible for recycling (id)"), draft.RecycleItems, n => draft.RecycleItems = n);

            Label(Row(), L("Zadanie  •  Włączone  •  Priorytet (1 = najwyższy)  •  Opcja  •  Wykluczone role  •  Premie (rola=liczba)",
                "Task  •  Enabled  •  Priority (1 = highest)  •  Option  •  Excluded roles  •  Bonuses (role=number)"), 1);

            foreach (string id in TaskCatalog.Keys)
            {
                var prefab = TaskCatalog.Prefab(id);
                var rule = TaskCatalog.Rule(draft, id);
                draft.Tasks[id] = rule;
                var row = Row();
                var label = Label(row, prefab?.Name.Value ?? id, 0.26f);
                label.ToolTip = id + (TaskCatalog.Manual.Contains(id) ? L(" · rozkaz kontekstowy", " · contextual order") : "");
                Toggle(row, "", rule.Enabled, n => rule.Enabled = n, 0.053f);
                var priority = Input(row, rule.Priority.ToString(CultureInfo.InvariantCulture), 0.067f);
                var option = Input(row, rule.Option, 0.12f);
                option.Enabled = prefab?.Options.Length > 0;
                option.ToolTip = prefab == null ? "" : string.Join(", ", prefab.Options.Select(o => o.Value));
                var blocked = Input(row, rule.BlockedRoles, 0.20f);
                blocked.ToolTip = "captain,securityofficer,medicaldoctor,mechanic,engineer,assistant";
                var bonuses = Input(row, rule.RoleBonuses, 0.23f);
                bonuses.ToolTip = "mechanic=15,engineer=10";
                readers.Add(() =>
                {
                    if (!int.TryParse(priority.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) { return false; }
                    rule.Priority = n;
                    rule.Option = option.Text.Trim();
                    rule.BlockedRoles = blocked.Text.Trim();
                    rule.RoleBonuses = bonuses.Text.Trim();
                    return true;
                });
            }

            defaults.OnClicked = (_, _) => { Render(new CrewSettings(), revision, 0); return true; };
            save.OnClicked = (_, _) =>
            {
                if (!CanEdit() || responseDeadline > 0) { return false; }
                try
                {
                    if (!readers.All(read => read()) || !draft.IsValid()) { throw new ArgumentException(); }
                    TaskCatalog.CheckOptions(draft);
                    if (requestingClient == null)
                    {
                        SettingsStore.Save(draft, revision);
                        Render(SettingsStore.Decode(SettingsStore.Encode(SettingsStore.Current)), SettingsStore.Revision, 1);
                    }
                    else
                    {
                        var data = SettingsStore.Encode(draft);
                        if (!Network.IsActive || data.Length > SettingsStore.MaxBytes) { throw new IOException(); }
                        var message = Network.Start(WriteChannel);
                        message.WriteInt32(revision);
                        message.WriteUInt16((ushort)data.Length);
                        message.WriteBytes(data, 0, data.Length);
                        Network.SendToServer(message);
                        responseDeadline = CrewPlanner.Now + 10;
                        status.Text = L("Zapis na serwerze…", "Saving on server…");
                    }
                    return true;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    status.Text = L("Nie zapisano. Sprawdź wartości i identyfikatory opcji.", "Changes were not saved. Check the values and option IDs.");
                    return false;
                }
            };

            GUILayoutGroup Row() => new GUILayoutGroup(new RectTransform(new Vector2(1f, 0), list.Content.RectTransform,
                minSize: new Point(0, GUI.IntScale(35))), isHorizontal: true) { RelativeSpacing = 0.008f };

            void Number(string label, int value, Action<int> set)
            {
                var row = Row();
                Label(row, label, 0.55f);
                var field = Input(row, value.ToString(CultureInfo.InvariantCulture), 0.16f);
                readers.Add(() =>
                {
                    if (!int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) { return false; }
                    set(n);
                    return true;
                });
            }

            void Text(string label, string value, Action<string> set)
            {
                var row = Row();
                Label(row, label, 0.31f);
                var field = Input(row, value, 0.67f);
                readers.Add(() => { set(field.Text.Trim()); return true; });
            }
        }

        private static GUITextBlock Label(GUILayoutGroup row, string label, float width) =>
            new GUITextBlock(new RectTransform(new Vector2(width, 1f), row.RectTransform), label, font: GUIStyle.SmallFont);

        private static GUITextBox Input(GUILayoutGroup row, string text, float width) =>
            new GUITextBox(new RectTransform(new Vector2(width, 0.86f), row.RectTransform), text, font: GUIStyle.SmallFont, createPenIcon: false);

        private static void Toggle(GUILayoutGroup row, string label, bool current, Action<bool> set, float width = 0.96f)
        {
            var tick = new GUITickBox(new RectTransform(new Vector2(width, 0.90f), row.RectTransform), label)
                { Selected = current };
            tick.OnSelected = value => { set(value.Selected); return true; };
        }
    }
}
