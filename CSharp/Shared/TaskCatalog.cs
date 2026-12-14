using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;

namespace GetBackToWork
{
    internal static class TaskCatalog
    {
        public const string Auto = "getbacktowork";
        public const string Gear = "getbacktowork_equip";
        public const string Evacuate = "getbacktowork_evacuate";

        public static readonly string[] Roles =
            { "mechanic", "engineer", "securityofficer", "medicaldoctor", "assistant", "captain" };

        public static readonly string[] Automatic =
        {
            "rescue", Gear, Evacuate, "extinguishfires", "operatereactor", "fightintruders", "fixleaks",
            "return", "findweapon", "operateweapons", "pumpwater", "repairsystems", "repairmechanical",
            "repairelectrical", "loaditems", "refuelitems", "cleanupitems", "deconstructitems",
            "chargebatteries", "gardening", "escapehandcuffs", "inspectnoises", "reportfire", "reportbreach", "reportintruders",
            "reportballastflora", "reportbrokendevices", "requestfirstaid"
        };

        public static IEnumerable<string> Keys =>
            OrderPrefab.Prefabs.Where(prefab => prefab.ContentPackage is CorePackage)
                .OrderBy(prefab => prefab.Name.Value, StringComparer.CurrentCulture)
                .Select(prefab => prefab.Identifier.Value)
                .Concat(new[] { Gear, Evacuate });

        public static bool IsCustom(string id) => id == Auto;
        public static bool IsKnown(string key) => key is Gear or Evacuate || Prefab(key)?.ContentPackage is CorePackage;
        public static string Role(Character bot) => bot.Info?.Job?.Prefab.Identifier.Value ?? "";
        public static OrderPrefab Prefab(string key) =>
            OrderPrefab.Prefabs.TryGet(key.ToIdentifier(), out var prefab) ? prefab : null;

        public static int Priority(string key) => key switch
        {
            "rescue" or Gear or Evacuate => 8,
            "extinguishfires" or "operatereactor" => 10,
            "fightintruders" => 12,
            "fixleaks" or "return" => 15,
            "findweapon" or "operateweapons" => 25,
            "pumpwater" or "repairsystems" or "repairmechanical" or "repairelectrical" => 35,
            "loaditems" or "refuelitems" or "chargebatteries" => 50,
            _ => 75
        };

        public static int RoleBonus(string key, string role)
        {
            if (key is Gear or Evacuate or "rescue") { return role == "medicaldoctor" ? 22 : 0; }
            if (key == "fixleaks")
            {
                return role == "mechanic" ? 18 : role == "engineer" ? 8 : 0;
            }
            if (key == "repairsystems") { return role is "mechanic" or "engineer" ? 14 : 0; }
            if (key == "findweapon") { return role == "securityofficer" ? 18 : 0; }

            var prefab = Prefab(key);
            var id = role.ToIdentifier();
            if (prefab?.AppropriateJobs.Contains(id) == true) { return 16; }
            return prefab?.PreferredJobs.Contains(id) == true ? 8 : 0;
        }

        public static string Option(string key) => key switch
        {
            "operatereactor" => "powerup",
            "pumpwater" => "pumpout",
            "chargebatteries" => "charge",
            _ => ""
        };
    }
}
