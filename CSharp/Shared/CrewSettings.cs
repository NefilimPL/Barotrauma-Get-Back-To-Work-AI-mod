using System;
using System.Collections.Generic;
using System.Linq;

namespace GetBackToWork
{
    internal sealed class CrewSettings
    {
        public bool Enabled { get; set; } = true;
        public int ScanSeconds { get; set; } = 1;
        public int TaskCommitmentSeconds { get; set; } = 8;
        public int MinOxygen { get; set; } = 15;
        public int FloodPercent { get; set; } = 60;
        public int HostileRange { get; set; } = 4500;
        public bool EquipPatients { get; set; } = true;
        public bool EvacuatePatients { get; set; } = true;
        public Dictionary<string, int> DisabledRoles { get; set; } = new(StringComparer.Ordinal);

        private const int AllRoles = (1 << 6) - 1;

        public bool IsValid() =>
            ScanSeconds is >= 1 and <= 10 && TaskCommitmentSeconds is >= 0 and <= 30 &&
            MinOxygen is >= 5 and <= 80 && FloodPercent is >= 25 and <= 95 &&
            HostileRange is >= 500 and <= 15000 && DisabledRoles != null && DisabledRoles.Count <= 400 &&
            DisabledRoles.All(pair => pair.Key.Length is > 0 and <= 100 && pair.Value is >= 0 and <= AllRoles);

        public bool IsAllowed(string task, string role)
        {
            if (task == TaskCatalog.Gear && !EquipPatients || task == TaskCatalog.Evacuate && !EvacuatePatients)
            {
                return false;
            }
            return IsRoleAllowed(task, role);
        }

        public bool IsRoleAllowed(string task, string role)
        {
            int index = Array.IndexOf(TaskCatalog.Roles, role);
            return index < 0 || !DisabledRoles.TryGetValue(task, out int mask) || (mask & (1 << index)) == 0;
        }

        public void SetAllowed(string task, int roleIndex, bool allowed)
        {
            int mask = DisabledRoles.GetValueOrDefault(task);
            int role = 1 << roleIndex;
            mask = allowed ? mask & ~role : mask | role;
            if (mask == 0) { DisabledRoles.Remove(task); }
            else { DisabledRoles[task] = mask; }
        }
    }
}
