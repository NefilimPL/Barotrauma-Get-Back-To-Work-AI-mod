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

namespace GetBackToWork
{
    public sealed partial class CrewPlugin
    {
        private const int ModCategory = 173;
        private const float DutyWidth = 0.36f;
        private const float RoleWidth = 0.103f;
        private const float ColumnSpacing = 0.003f;
        private static GUIFrame panel;
        private static GUITextBlock status;
        private static GameClient requestingClient;
        private static double responseDeadline;
        private static int settingsPage;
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

        private static string TaskName(string key)
        {
            if (key == TaskCatalog.Gear) { return L("Sprzęt oddechowy dla rannego", "Breathing gear for a patient"); }
            if (key == TaskCatalog.Evacuate) { return L("Ewakuacja rannego", "Patient evacuation"); }
            if (key == "cleanupitems") { return L("Sprzątaj przedmioty", "Clean up items"); }
            var prefab = TaskCatalog.Prefab(key);
            string name = prefab?.Name.Value;
            if (!string.IsNullOrWhiteSpace(name)) { return name; }
            name = prefab?.ContextualName.Value;
            return string.IsNullOrWhiteSpace(name) ? key : name;
        }

        private static string RoleName(string role) => role switch
        {
            "captain" => L("Kapitan", "Captain"),
            "securityofficer" => L("Ochroniarz", "Security"),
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
            var headerSlot = settingsPage == 0
                ? new GUIFrame(new RectTransform(new Vector2(1f, 0.075f), area.RectTransform,
                    minSize: new Point(0, GUI.IntScale(34))), null) { CanBeFocused = false }
                : null;
            var header = headerSlot == null ? null :
                new GUILayoutGroup(new RectTransform(Vector2.One, headerSlot.RectTransform, Anchor.CenterLeft),
                    isHorizontal: true) { RelativeSpacing = ColumnSpacing };
            var list = new GUIListBox(new RectTransform(new Vector2(1f, settingsPage == 0 ? 0.65f : 0.74f), area.RectTransform))
            {
                CurrentSelectMode = GUIListBox.SelectMode.None,
                KeepSpaceForScrollBar = true,
                Padding = new Vector4(GUI.IntScale(7), 0, GUI.IntScale(4), 0)
            };
            var footer = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), area.RectTransform,
                minSize: new Point(0, GUI.IntScale(30))), isHorizontal: true) { RelativeSpacing = 0.016f };
            var save = new GUIButton(new RectTransform(new Vector2(0.37f, 1f), footer.RectTransform), L("Zapisz", "Save"));
            status = new GUITextBlock(new RectTransform(new Vector2(0.61f, 1f), footer.RectTransform), response switch
            {
                1 => L("Zapisano.", "Settings saved."),
                2 => L("Serwer wczytał nowsze ustawienia.", "The server loaded newer settings."),
                3 => L("Serwer odrzucił zmianę.", "The server rejected the change."),
                _ => ""
            }, font: GUIStyle.SmallFont, wrap: true);
            var readers = new List<Func<bool>>();
            string[] pages = { L("Rozkazy załogi", "Crew orders"), L("Opcje", "Options") };
            for (int i = 0; i < pages.Length; i++)
            {
                int page = i;
                var tab = new GUIButton(new RectTransform(new Vector2(0.48f, 1f), tabs.RectTransform), pages[i], style: "GUIButtonSmall");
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
                    AddRoleHeader(header, L("Rozkaz", "Order"));
                    list.Content.RectTransform.SizeChanged += AlignHeader;
                    headerSlot.RectTransform.SizeChanged += AlignHeader;
                    list.UpdateDimensions();
                    AlignHeader();
                    foreach (var order in TaskCatalog.CrewOrders
                        .Select(prefab => (Prefab: prefab, Name: TaskName(prefab.Identifier.Value)))
                        .OrderBy(order => order.Name, StringComparer.CurrentCultureIgnoreCase))
                    {
                        AddDutyRow(order.Prefab.Identifier.Value, order.Name, order.Prefab);
                    }
                    break;
                default:
                    Toggle(Row(), L("Włącz automatyzację załogi", "Enable crew automation"), draft.Enabled, value => draft.Enabled = value);
                    Toggle(Row(), L("Zakładaj rannym sprzęt oddechowy", "Equip patients with breathing gear"), draft.EquipPatients, n => draft.EquipPatients = n);
                    Toggle(Row(), L("Przenoś nieprzytomnych w bezpieczne miejsce", "Evacuate unconscious patients"), draft.EvacuatePatients, n => draft.EvacuatePatients = n);
                    AddRoleHeader(Row(), L("Pomoc rannym", "Patient assistance"));
                    AddDutyRow(TaskCatalog.Gear, TaskName(TaskCatalog.Gear), TaskCatalog.Prefab(TaskCatalog.Gear));
                    AddDutyRow(TaskCatalog.Evacuate, TaskName(TaskCatalog.Evacuate), TaskCatalog.Prefab(TaskCatalog.Evacuate));
                    Number(L("Odstęp między przydziałami (s)", "Time between assignments (s)"), draft.ScanSeconds, 1, 10, n => draft.ScanSeconds = n);
                    Number(L("Ochrona rozpoczętego zadania (s)", "Protect active duties (s)"), draft.TaskCommitmentSeconds, 0, 30,
                        n => draft.TaskCommitmentSeconds = n);
                    Number(L("Minimalny tlen (%)", "Minimum oxygen (%)"), draft.MinOxygen, 5, 80, n => draft.MinOxygen = n);
                    Number(L("Próg zalania (%)", "Flood threshold (%)"), draft.FloodPercent, 25, 95, n => draft.FloodPercent = n);
                    Number(L("Zasięg wykrywania wrogów poza okrętem", "External hostile detection range"), draft.HostileRange, 500, 15000, n => draft.HostileRange = n);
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

            GUILayoutGroup Row(int height = 33) => new GUILayoutGroup(new RectTransform(new Vector2(1f, 0), list.Content.RectTransform,
                minSize: new Point(0, GUI.IntScale(height))), isHorizontal: true) { RelativeSpacing = ColumnSpacing };

            void AlignHeader()
            {
                header.RectTransform.Resize(new Point(list.Content.RectTransform.NonScaledSize.X,
                    headerSlot.RectTransform.NonScaledSize.Y));
                header.RectTransform.AbsoluteOffset = new Point((int)list.Padding.X, 0);
            }

            void AddDutyRow(string key, string name, OrderPrefab prefab)
            {
                var row = Row(40);
                var duty = new GUILayoutGroup(new RectTransform(new Vector2(DutyWidth, 1f), row.RectTransform),
                    isHorizontal: true) { ChildAnchor = Anchor.CenterLeft, RelativeSpacing = 0.027f };
                var sprite = prefab?.SymbolSprite;
                if (sprite != null)
                {
                    new GUIImage(new RectTransform(new Vector2(0.14f, 0.64f), duty.RectTransform), sprite, scaleToFit: true)
                    { CanBeFocused = false, Color = prefab.Color };
                }
                var label = Label(duty, name, sprite == null ? 0.98f : 0.81f);
                label.Padding = Vector4.Zero;
                label.AutoScaleVertical = true;
                label.ToolTip = name;

                for (int index = 0; index < TaskCatalog.Roles.Length; index++)
                {
                    int roleIndex = index;
                    string role = TaskCatalog.Roles[index];
                    var cell = new GUIFrame(new RectTransform(new Vector2(RoleWidth, 1f), row.RectTransform), null)
                    { CanBeFocused = false };
                    var tick = new GUITickBox(new RectTransform(new Vector2(0.65f), cell.RectTransform, Anchor.Center,
                        scaleBasis: ScaleBasis.BothHeight), "")
                    {
                        Selected = draft.IsRoleAllowed(key, role),
                        ToolTip = $"{name} · {RoleName(role)}"
                    };
                    tick.OnSelected = value =>
                    {
                        if (!CanEdit() || responseDeadline > 0)
                        {
                            value.SetSelected(draft.IsRoleAllowed(key, role), callOnSelected: false);
                            return false;
                        }
                        draft.SetAllowed(key, roleIndex, value.Selected);
                        return true;
                    };
                }
            }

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

        }

        private static void AddRoleHeader(GUILayoutGroup header, string title)
        {
            Label(header, title, DutyWidth);
            foreach (string role in TaskCatalog.Roles)
            {
                string name = RoleName(role);
                new GUITextBlock(new RectTransform(new Vector2(RoleWidth, 1f), header.RectTransform), name,
                    font: GUIStyle.SmallFont, textAlignment: Alignment.Center)
                {
                    Padding = Vector4.Zero,
                    AutoScaleHorizontal = true,
                    ToolTip = name
                };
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
