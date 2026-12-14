using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SmarterCrew
{
    internal sealed class CrewSettings
    {
        public bool Enabled { get; set; } = true;
        public int ScanSeconds { get; set; } = 2;
        public int ProximityBonus { get; set; } = 24;
        public int GearPenalty { get; set; } = 34;
        public int DangerPenalty { get; set; } = 18;
        public int MinOxygen { get; set; } = 15;
        public int FloodPercent { get; set; } = 60;
        public int HostileRange { get; set; } = 4500;
        public int UpgradeSeconds { get; set; } = 180;
        public bool EquipPatients { get; set; } = true;
        public bool RecycleUnneededStock { get; set; }
        public string StockTargets { get; set; } =
            "weldingtool=1,weldingfueltank=2,screwdriver=1,wrench=1,extinguisher=1,divingmask=2,oxygentank=4," +
            "revolver=1,revolverround=6,bodyarmor=1,ballistichelmet1=1,antibleeding1=2,antidama1=2,antibloodloss1=2";
        public string UpgradeItems { get; set; } = "weldingtool,screwdriver,wrench";
        public string RecycleItems { get; set; } = "weldingtool,screwdriver,wrench";
        public Dictionary<string, TaskRule> Tasks { get; set; } = new Dictionary<string, TaskRule>(StringComparer.OrdinalIgnoreCase);

        public bool IsValid()
        {
            return ScanSeconds is >= 1 and <= 20 && ProximityBonus is >= 0 and <= 100 &&
                GearPenalty is >= 0 and <= 150 && DangerPenalty is >= 0 and <= 150 &&
                MinOxygen is >= 5 and <= 80 && FloodPercent is >= 25 and <= 95 &&
                HostileRange is >= 500 and <= 15000 && UpgradeSeconds is >= 30 and <= 3600 &&
                ValidList(UpgradeItems) && ValidList(RecycleItems) && TryReadAssignments(StockTargets, 1, 50, out _) &&
                Tasks != null && Tasks.Count <= 400 && Tasks.All(pair => IsId(pair.Key) && pair.Value?.IsValid() == true);
        }

        internal static IEnumerable<string> Tokens(string text) =>
            (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        internal static bool IsId(string text) => text != null && text.Length is > 0 and <= 64 &&
            text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' || c == '.');

        internal static bool ValidList(string text) => text != null && text.Length <= 800 && Tokens(text).All(IsId);

        internal static bool TryReadAssignments(string text, int min, int max, out Dictionary<string, int> values)
        {
            values = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (text == null || text.Length > 1200) { return false; }
            foreach (string token in Tokens(text))
            {
                string[] parts = token.Split('=', StringSplitOptions.TrimEntries);
                if (parts.Length != 2 || !IsId(parts[0]) ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ||
                    value < min || value > max || !values.TryAdd(parts[0], value)) { return false; }
            }
            return true;
        }
    }

    internal sealed class TaskRule
    {
        public bool Enabled { get; set; }
        public int Priority { get; set; } = 50;
        public string BlockedRoles { get; set; } = "";
        private string roleBonuses = "";
        private Dictionary<string, int> bonuses = new(StringComparer.OrdinalIgnoreCase);
        public string RoleBonuses
        {
            get => roleBonuses;
            set
            {
                roleBonuses = value;
                CrewSettings.TryReadAssignments(value, -100, 100, out bonuses);
            }
        }
        public string Option { get; set; } = "";

        internal bool IsValid() => Priority is >= 1 and <= 100 && CrewSettings.ValidList(BlockedRoles) &&
            CrewSettings.TryReadAssignments(RoleBonuses, -100, 100, out _) && (Option == "" || CrewSettings.IsId(Option));

        internal int Bonus(string role) => bonuses.TryGetValue(role, out int bonus) ? bonus : 0;

        internal double Score(CrewSettings settings, string role, double distance, double penalty, double urgency)
        {
            return 100 - Priority + Bonus(role) + settings.ProximityBonus / (1 + distance / 700) - penalty + urgency;
        }
    }
}
