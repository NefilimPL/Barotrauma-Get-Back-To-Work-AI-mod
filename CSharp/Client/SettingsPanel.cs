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
        private static int settingsPage;
        private static string bonusTask = TaskCatalog.Keys[0];
        private static CrewSettings editing;
        private static int editingRevision;

        partial void InstallPlatform(Harmony patcher)
        {
            Patch(patcher, typeof(CrewManager), "GetAvailableCategories", typeof(CrewPlugin), nameof(AddOrderCategory));
            Patch(patcher, typeof(SettingsMenu), nameof(SettingsMenu.RecreateModSettingsTab), typeof(CrewPlugin), nameof(AddModSettingsEntry));
            Patch(patcher, typeof(SettingsMenu), nameof(SettingsMenu.ShowModSettings), typeof(CrewPlugin), nameof(ShowModSettings), postfix: false);
            Patch(patcher, typeof(SettingsMenu), nameof(SettingsMenu.Close), typeof(CrewPlugin), nameof(CloseSettingsPanel));
            Patch(patcher, typeof(GUI), nameof(GUI.Update), typeof(CrewPlugin), nameof(CheckPermissionAndTimeout));
            Patch(patcher, typeof(CrewManager), nameof(CrewManager.Update), typeof(CrewPlugin), nameof(UpdateCrewStatus));
        }

        partial void StartNetworking()
        {
            Network.Receive(StateChannel, ReceiveState);
            Network.Receive(ActivityChannel, ReceiveActivity);
        }

        partial void ClosePlatform()
        {
            CloseSettingsPanel();
            ClearCrewStatus();
        }

        private static INetworkingService Network => LuaCsSetup.Instance.NetworkingService;

        private static void AddOrderCategory(ref List<OrderCategory> __result)
        {
            var category = (OrderCategory)ModCategory;
            if (TaskCatalog.Prefab(TaskCatalog.Auto) != null && !__result.Contains(category)) { __result.Add(category); }
        }

        private static bool CanEdit() => Active &&
            (GameMain.Client?.HasPermission(ClientPermissions.ManageSettings) ?? GameMain.NetworkMember == null);

        private static void AddModSettingsEntry(SettingsMenu __instance, bool dontAddSettings)
        {
            if (dontAddSettings || TaskCatalog.Prefab(TaskCatalog.Auto)?.ContentPackage is not ContentPackage mod) { return; }
            var tab = __instance.tabContents[SettingsMenu.Tab.ModSettings].Content;
            var columns = tab.GetChild<GUILayoutGroup>()?.GetChild<GUILayoutGroup>();
            var packages = columns?.GetChild(0)?.GetChild<GUILayoutGroup>()?.GetChild<GUIListBox>();
            var options = columns?.GetChild(1)?.GetChild<GUILayoutGroup>();
            if (packages == null || options?.GetChild<GUIButton>() is not GUIButton reset) { return; }
            if (packages.Content.GetChildByUserData(mod) == null)
            {
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.07f), packages.Content.RectTransform), mod.Name)
                {
                    CanBeFocused = true,
                    UserData = mod
                };
            }

            var nativeReset = reset.OnClicked;
            reset.OnClicked = (button, data) =>
            {
                if (packages.SelectedComponent?.UserData != mod) { return nativeReset(button, data); }
                if (!CanEdit() || editing == null || responseDeadline > 0) { return false; }
                Render(new CrewSettings(), editingRevision, 0);
                return true;
            };
            if (packages.SelectedIndex == -1) { packages.Select(mod); }
        }

        private static bool ShowModSettings(ContentPackage contentPackage, GUIFrame contentList)
        {
            CloseSettingsPanel();
            if (contentPackage == null || contentPackage != TaskCatalog.Prefab(TaskCatalog.Auto)?.ContentPackage) { return true; }
            contentList.ClearChildren();
            panel = new GUIFrame(new RectTransform(new Vector2(1f, 0.98f), contentList.RectTransform), null);
            settingsPage = 0;
            requestingClient = GameMain.Client;
            if (!CanEdit())
            {
                ShowMessage(L("Ustawienia zmienia administrator serwera z uprawnieniem do zarządzania ustawieniami.",
                    "Changing these settings requires the server's Manage Settings permission."));
            }
            else if (requestingClient == null)
            {
                Render(SettingsStore.Decode(SettingsStore.Encode(SettingsStore.Current)), SettingsStore.Revision, 0);
            }
            else
            {
                ShowMessage(L("Odczyt ustawień serwera…", "Reading server settings…"));
                responseDeadline = CrewPlanner.Now + 10;
                if (Network.IsActive) { Network.SendToServer(Network.Start(ReadChannel)); }
            }
            contentList.RectTransform.RecalculateChildren(resize: true);
            return false;
        }

        private static void ShowMessage(string text) =>
            status = new GUITextBlock(new RectTransform(new Vector2(0.94f, 0.25f), panel.RectTransform, Anchor.TopCenter),
                text, font: GUIStyle.SmallFont, wrap: true);

        private static void CheckPermissionAndTimeout()
        {
            if (panel == null) { return; }
            if (GameMain.Client != requestingClient || !CanEdit() && (editing != null || responseDeadline > 0))
            {
                responseDeadline = 0;
                editing = null;
                panel.ClearChildren();
                ShowMessage(L("Brak uprawnienia do edycji ustawień AI.", "You do not have permission to change AI settings."));
                return;
            }
            if (responseDeadline > 0 && CrewPlanner.Now >= responseDeadline)
            {
                responseDeadline = 0;
                status.Text = L("Serwer nie odpowiedział. Wybierz zakładkę moda ponownie.", "The server did not respond. Select the mod again.");
            }
        }

        private static void CloseSettingsPanel()
        {
            if (panel != null) { panel.RectTransform.Parent = null; }
            panel = null;
            status = null;
            editing = null;
            requestingClient = null;
            responseDeadline = 0;
        }

        private static string L(string polish, string english) =>
            GameSettings.CurrentConfig.Language.ToString().Equals("Polish", StringComparison.OrdinalIgnoreCase) ? polish : english;

        private static void ReceiveState(IReadMessage message)
        {
            if (panel == null || !CanEdit() || requestingClient == null || GameMain.Client != requestingClient ||
                responseDeadline <= 0) { return; }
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

        private static string TaskName(string key) => key switch
        {
            "rescue" => L("Pomoc rannym", "Treat patients"),
            "extinguishfires" => L("Gaszenie pożarów", "Put out fires"),
            "operatereactor" => L("Zasilanie reaktora", "Keep reactor fuelled"),
            "fightintruders" => L("Obrona przed intruzami", "Defend against intruders"),
            "fixleaks" => L("Uszczelnianie kadłuba", "Seal hull breaches"),
            "findweapon" => L("Uzbrojenie i amunicja", "Weapons and ammunition"),
            "operateweapons" => L("Obsługa działek", "Man the turrets"),
            "pumpwater" => L("Odpompowywanie wody", "Pump out water"),
            "repairsystems" => L("Naprawa urządzeń", "Repair equipment"),
            "return" => L("Powrót na okręt", "Return to the submarine"),
            "loaditems" => L("Uzupełnianie amunicji i wyposażenia", "Load ammunition and supplies"),
            "refuelitems" => L("Uzupełnianie paliwa w urządzeniach", "Refuel equipment"),
            "chargebatteries" => L("Ładowanie akumulatorów", "Charge batteries"),
            "gardening" => L("Pielęgnacja roślin", "Tend plants"),
            "steer" => L("Sterowanie okrętem", "Pilot the submarine"),
            "cleanupitems" => L("Sprzątanie i odzysk z ciał", "Clean up and recover items from bodies"),
            "deconstructitems" => L("Recykling oznaczonych przedmiotów", "Recycle marked items"),
            TaskCatalog.Patrol => L("Patrol okrętu", "Patrol the submarine"),
            TaskCatalog.Gear => L("Przygotowanie sprzętu oddechowego", "Prepare diving gear"),
            TaskCatalog.Oxygen => L("Napełnianie butli z tlenem", "Refill oxygen tanks"),
            TaskCatalog.Fabricate => L("Produkcja zapasów", "Fabricate supplies"),
            TaskCatalog.Recycle => L("Recykling nadwyżek", "Recycle surplus items"),
            _ => TaskCatalog.Prefab(key)?.Name.Value ?? key
        };

        private static string RoleName(string role) => role switch
        {
            "captain" => L("Kapitan", "Captain"),
            "securityofficer" => L("Ochrona", "Security"),
            "medicaldoctor" => L("Medyk", "Medic"),
            "mechanic" => L("Mechanik", "Mechanic"),
            "engineer" => L("Inżynier", "Engineer"),
            _ => L("Asystent", "Assistant")
        };

        private static void Render(CrewSettings draft, int revision, byte response)
        {
            editing = draft;
            editingRevision = revision;
            panel.ClearChildren();
            var area = new GUILayoutGroup(new RectTransform(new Vector2(0.98f, 0.97f), panel.RectTransform, Anchor.Center))
            { RelativeSpacing = 0.012f, Stretch = true };
            var tabs = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.075f), area.RectTransform,
                minSize: new Point(0, GUI.IntScale(28))), isHorizontal: true) { RelativeSpacing = 0.018f };
            var list = new GUIListBox(new RectTransform(new Vector2(1f, 0.74f), area.RectTransform))
            { CurrentSelectMode = GUIListBox.SelectMode.None };
            var footer = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), area.RectTransform,
                minSize: new Point(0, GUI.IntScale(30))), isHorizontal: true) { RelativeSpacing = 0.016f };
            var save = new GUIButton(new RectTransform(new Vector2(0.37f, 1f), footer.RectTransform), L("Zapisz AI", "Save AI settings"));
            status = new GUITextBlock(new RectTransform(new Vector2(0.61f, 1f), footer.RectTransform), response switch
            {
                1 => L("Zapisano.", "Settings saved."),
                2 => L("Serwer wczytał nowsze ustawienia.", "The server loaded newer settings."),
                3 => L("Serwer odrzucił zmianę.", "The server rejected the change."),
                _ => ""
            }, font: GUIStyle.SmallFont, wrap: true);
            var readers = new List<Func<bool>>();
            string[] pages = { L("Zadania", "Duties"), L("Premie ról", "Role bonuses"), L("Zaawansowane", "Advanced") };
            for (int i = 0; i < pages.Length; i++)
            {
                int page = i;
                var tab = new GUIButton(new RectTransform(new Vector2(0.32f, 1f), tabs.RectTransform), pages[i], style: "GUIButtonSmall");
                tab.Enabled = i != settingsPage;
                tab.OnClicked = (_, _) =>
                {
                    if (responseDeadline > 0 || !ReadFields()) { return false; }
                    settingsPage = page;
                    Render(draft, revision, 0);
                    return true;
                };
            }

            switch (settingsPage)
            {
                case 0:
                    Toggle(Row(), L("Włącz automatyzację załogi", "Enable crew automation"), draft.Enabled, value => draft.Enabled = value);
                    Note(L("Priorytet 1 jest najwyższy. Awarie mogą przerwać zwykłą pracę.",
                        "Priority 1 is highest. Emergencies can interrupt routine work."));
                    var heading = Row();
                    Label(heading, L("Zadanie", "Duty"), 0.66f);
                    Label(heading, L("Priorytet", "Priority"), 0.17f);
                    Label(heading, L("Aktywne", "Enabled"), 0.15f);
                    foreach (string key in TaskCatalog.Keys)
                    {
                        var rule = EditRule(key);
                        var row = Row();
                        Label(row, TaskName(key), 0.66f);
                        NumberField(row, rule.Priority, 1, 100, value => rule.Priority = value, 0.15f);
                        Toggle(row, "", rule.Enabled, value => rule.Enabled = value, 0.14f);
                    }
                    break;
                case 1:
                    Note(L("Premia zwiększa szansę przydziału danej roli. Dostępny bot może przejąć pracę.",
                        "Bonuses favour a role when assigning work. Other available bots can still take it."));
                    var picker = new GUIDropDown(new RectTransform(new Vector2(0.94f, 0f), list.Content.RectTransform,
                        minSize: new Point(0, GUI.IntScale(34))), elementCount: 6);
                    foreach (string key in TaskCatalog.Keys) { picker.AddItem(TaskName(key), key); }
                    picker.SelectItem(bonusTask);
                    picker.OnSelected = (_, item) =>
                    {
                        if (item is not string key || responseDeadline > 0 || !ReadFields()) { return false; }
                        bonusTask = key;
                        Render(draft, revision, 0);
                        return true;
                    };
                    var selectedRule = EditRule(bonusTask);
                    CrewSettings.TryReadAssignments(selectedRule.RoleBonuses, -100, 100, out var bonuses);
                    foreach (string role in TaskCatalog.Roles)
                    {
                        Number(RoleName(role), selectedRule.Bonus(role), -100, 100, value =>
                        {
                            if (value == 0) { bonuses.Remove(role); }
                            else { bonuses[role] = value; }
                            selectedRule.RoleBonuses = string.Join(",", bonuses.Select(pair => $"{pair.Key}={pair.Value}"));
                        });
                    }
                    break;
                default:
                    Number(L("Odstęp między przydziałami (s)", "Time between assignments (s)"), draft.ScanSeconds, 1, 20, n => draft.ScanSeconds = n);
                    Number(L("Premia za bliskość", "Proximity bonus"), draft.ProximityBonus, 0, 100, n => draft.ProximityBonus = n);
                    Number(L("Kara za brak sprzętu", "Missing equipment penalty"), draft.GearPenalty, 0, 150, n => draft.GearPenalty = n);
                    Number(L("Kara za zagrożenie", "Hazard penalty"), draft.DangerPenalty, 0, 150, n => draft.DangerPenalty = n);
                    Number(L("Minimalny tlen (%)", "Minimum oxygen (%)"), draft.MinOxygen, 5, 80, n => draft.MinOxygen = n);
                    Number(L("Próg zalania (%)", "Flood threshold (%)"), draft.FloodPercent, 25, 95, n => draft.FloodPercent = n);
                    Number(L("Zasięg wykrywania wrogów poza okrętem", "External hostile detection range"), draft.HostileRange, 500, 15000, n => draft.HostileRange = n);
                    Number(L("Odstęp między ulepszeniami (s)", "Time between upgrades (s)"), draft.UpgradeSeconds, 30, 3600, n => draft.UpgradeSeconds = n);
                    Toggle(Row(), L("Zakładaj rannym sprzęt oddechowy", "Equip patients with breathing gear"), draft.EquipPatients, n => draft.EquipPatients = n);
                    Toggle(Row(), L("Odzyskuj też nadwyżki tej samej jakości", "Recycle excess items of equal quality"), draft.RecycleUnneededStock,
                        n => draft.RecycleUnneededStock = n);
                    Text(L("Docelowe zapasy (id=ilość)", "Stock targets (id=count)"), draft.StockTargets, n => draft.StockTargets = n);
                    Text(L("Przedmioty do ulepszania (id)", "Items eligible for upgrades (id)"), draft.UpgradeItems, n => draft.UpgradeItems = n);
                    Text(L("Przedmioty do recyklingu (id)", "Items eligible for recycling (id)"), draft.RecycleItems, n => draft.RecycleItems = n);
                    break;
            }

            save.OnClicked = (_, _) =>
            {
                if (!CanEdit() || responseDeadline > 0 || !ReadFields()) { return false; }
                try
                {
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
                        responseDeadline = CrewPlanner.Now + 10;
                        status.Text = L("Zapis na serwerze…", "Saving on server…");
                        Network.SendToServer(message);
                    }
                    return true;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    status.Text = L("Zapis nie powiódł się.", "Could not save settings.");
                    return false;
                }
            };

            bool ReadFields()
            {
                if (readers.All(read => read()) && draft.IsValid()) { return true; }
                status.Text = L("Sprawdź zakres liczby lub format wpisu.", "Check the number range or entry format.");
                return false;
            }

            TaskRule EditRule(string key)
            {
                if (!draft.Tasks.TryGetValue(key, out var rule)) { draft.Tasks[key] = rule = TaskCatalog.Default(key); }
                return rule;
            }

            GUILayoutGroup Row(int height = 33) => new GUILayoutGroup(new RectTransform(new Vector2(1f, 0), list.Content.RectTransform,
                minSize: new Point(0, GUI.IntScale(height))), isHorizontal: true) { RelativeSpacing = 0.008f };

            void Note(string label) => Label(Row(42), label, 0.97f);

            void Number(string label, int value, int min, int max, Action<int> set)
            {
                var row = Row();
                Label(row, label, 0.75f);
                NumberField(row, value, min, max, set, 0.21f);
            }

            void NumberField(GUILayoutGroup row, int value, int min, int max, Action<int> set, float width)
            {
                var field = Input(row, value.ToString(CultureInfo.InvariantCulture), width);
                field.ToolTip = $"{min}–{max}";
                readers.Add(() =>
                {
                    if (!int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < min || n > max) { return false; }
                    set(n);
                    return true;
                });
            }

            void Text(string label, string value, Action<string> set)
            {
                Label(Row(), label, 0.97f);
                var field = Input(Row(), value, 0.97f);
                readers.Add(() => { set(field.Text.Trim()); return true; });
            }
        }

        private static GUITextBlock Label(GUILayoutGroup row, string label, float width) =>
            new GUITextBlock(new RectTransform(new Vector2(width, 1f), row.RectTransform), label, font: GUIStyle.SmallFont, wrap: true);

        private static GUITextBox Input(GUILayoutGroup row, string text, float width) =>
            new GUITextBox(new RectTransform(new Vector2(width, 0.86f), row.RectTransform), text, font: GUIStyle.SmallFont, createPenIcon: false);

        private static void Toggle(GUILayoutGroup row, string label, bool current, Action<bool> set, float width = 0.96f)
        {
            var tick = new GUITickBox(new RectTransform(new Vector2(width, 0.90f), row.RectTransform), label) { Selected = current };
            tick.OnSelected = value => { set(value.Selected); return true; };
        }
    }
}
