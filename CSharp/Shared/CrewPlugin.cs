using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.LuaCs;
using HarmonyLib;

[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("Barotrauma")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("BarotraumaCore")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("DedicatedServer")]

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute : Attribute
    {
        public IgnoresAccessChecksToAttribute(string assemblyName) { AssemblyName = assemblyName; }
        public string AssemblyName { get; }
    }
}

namespace SmarterCrew
{
    public sealed partial class CrewPlugin : IAssemblyPlugin
    {
        internal const string ReadChannel = "smartercrew.v1.read";
        internal const string WriteChannel = "smartercrew.v1.write";
        internal const string StateChannel = "smartercrew.v1.state";
        internal const string ActivityChannel = "smartercrew.v1.activity";
        private static bool active;
        private Harmony harmony;

        public void PreInitPatching() { }

        public void Initialize()
        {
            active = true;
            harmony = new Harmony("smartercrew.barotrauma");
            Patch(harmony, typeof(AIObjectiveManager), nameof(AIObjectiveManager.CreateObjective),
                typeof(CrewPlugin), nameof(CreateOrderObjective), postfix: false);
            Patch(harmony, typeof(AIObjectiveRescue), "Act", typeof(CrewRescue), nameof(CrewRescue.EquipPatient), postfix: false);
            Patch(harmony, typeof(HumanAIController), nameof(HumanAIController.AddCombatObjective), typeof(CombatBehavior),
                nameof(CombatBehavior.ApplyCombatPolicy), postfix: false);
            Patch(harmony, typeof(AIObjectiveCombat), "GetWeaponPriority", typeof(CombatBehavior), nameof(CombatBehavior.FavorUsableRangedWeapon));
            Patch(harmony, typeof(AIObjectiveCombat), "Move", typeof(CombatBehavior),
                nameof(CombatBehavior.PositionForRangedCombat), postfix: false);
            InstallPlatform(harmony);
        }

        public void OnLoadCompleted()
        {
            if (GameMain.NetworkMember?.IsClient != true) { SettingsStore.Load(); }
            StartNetworking();
            DebugConsole.NewMessage("[SmarterCrew] Ready");
        }

        public void Dispose()
        {
            active = false;
            CrewPlanner.Clear();
            ClosePlatform();
            harmony?.UnpatchSelf();
        }

        internal static bool Active => active;

        partial void InstallPlatform(Harmony patcher);
        partial void StartNetworking();
        partial void ClosePlatform();

        internal static void Patch(Harmony patcher, Type type, string method, Type owner, string handler,
                                   bool postfix = true, Type[] arguments = null)
        {
            var target = AccessTools.Method(type, method, arguments);
            if (target == null) { throw new MissingMethodException(type.FullName, method); }
            var patch = new HarmonyMethod(owner, handler);
            if (postfix) { patcher.Patch(target, postfix: patch); }
            else { patcher.Patch(target, prefix: patch); }
        }

        private static bool CreateOrderObjective(AIObjectiveManager __instance, Order order, float priorityModifier,
                                                 bool isSubObjective, ref AIObjective __result)
        {
            if (order == null || !TaskCatalog.IsCustom(order.Identifier.Value)) { return true; }
            var bot = __instance.character;
            if (bot.IsBot && bot.IsOnPlayerTeam)
            {
                __result = new CrewObjective(bot, __instance, order, priorityModifier);
            }
            return false;
        }
    }
}
