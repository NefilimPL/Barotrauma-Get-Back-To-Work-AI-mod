using Barotrauma;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SmarterCrew
{
    internal static class TaskCatalog
    {
        public const string Auto = "smartercrew";
        public const string Patrol = "smartercrew_patrol";
        public const string Gear = "smartercrew_gear";
        public const string Oxygen = "smartercrew_oxygen";
        public const string Fabricate = "smartercrew_fabricate";
        public const string Recycle = "smartercrew_recycle";
        public static readonly string[] Extra = { Patrol, Gear, Oxygen, Fabricate, Recycle };

        // These orders carry instructions for the order system and require an explicit player target.
        public static readonly HashSet<string> Manual = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "dismissed", "ignorethis", "unignorethis", "deconstructthis", "dontdeconstructthis",
            "getitem", "setchargepct", "reporttraitor", "escapehandcuffs"
        };

        public static IEnumerable<string> Keys => OrderPrefab.Prefabs.Select(o => o.Identifier.Value)
            .Where(id => id != Auto).Concat(Extra).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id);

        public static string Role(Character bot) => bot.Info?.Job?.Prefab.Identifier.Value ?? "";

        public static TaskRule Rule(CrewSettings settings, string key) =>
            settings.Tasks.TryGetValue(key, out TaskRule rule) ? rule : Default(key);

        public static TaskRule Default(string key)
        {
            var rule = new TaskRule();
            switch (key)
            {
                case "rescue": Set(5, "medicaldoctor=24"); break;
                case "extinguishfires": Set(8, "securityofficer=15"); break;
                case "fightintruders": Set(10, "securityofficer=24"); break;
                case "fixleaks": Set(12, "mechanic=16,engineer=9"); break;
                case "operateweapons": Set(15, "securityofficer=20"); break;
                case "pumpwater": Set(19, "mechanic=7,engineer=6", "pumpout"); break;
                case "return": Set(21); break;
                case "repairsystems": Set(30, "mechanic=13,engineer=13"); break;
                case "repairmechanical": Set(27, "mechanic=17"); break;
                case "repairelectrical": Set(27, "engineer=17"); break;
                case "operatereactor": Set(41, "engineer=22", "powerup"); break;
                case "findweapon": Set(33, "securityofficer=16"); break;
                case "loaditems": Set(39, "engineer=7,securityofficer=7"); break;
                case "refuelitems": Set(42, "engineer=10"); break;
                case "deconstructitems": Set(64, "mechanic=8"); break;
                case "cleanupitems": Set(69, "assistant=9"); break;
                case Fabricate: Set(42, "mechanic=20,medicaldoctor=7,engineer=8"); break;
                case Recycle: Set(78, "mechanic=15"); break;
                case Gear: Set(64, "securityofficer=7,medicaldoctor=5"); break;
                case Oxygen: Set(63, "engineer=12,assistant=6"); break;
                case Patrol: Set(91, "securityofficer=10"); break;
                default: rule.Option = Prefab(key)?.Options.FirstOrDefault().Value ?? ""; break;
            }
            return rule;

            void Set(int priority, string bonuses = "", string option = "")
            {
                rule.Priority = priority;
                rule.Enabled = true;
                rule.RoleBonuses = bonuses;
                rule.Option = option;
            }
        }

        public static OrderPrefab Prefab(string key) =>
            OrderPrefab.Prefabs.TryGet(key.ToIdentifier(), out var prefab) ? prefab : null;

        public static bool IsCustom(string id) => id == Auto || Extra.Contains(id);

        public static void CheckOptions(CrewSettings settings)
        {
            foreach (var pair in settings.Tasks)
            {
                if (pair.Value.Option == "") { continue; }
                var prefab = Prefab(pair.Key);
                if (prefab != null && !prefab.Options.Contains(pair.Value.Option.ToIdentifier()))
                {
                    throw new ArgumentException(pair.Key + " / " + pair.Value.Option);
                }
            }
        }
    }
}
