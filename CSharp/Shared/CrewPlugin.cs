using System;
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

namespace GetBackToWork
{
    public sealed partial class CrewPlugin : IAssemblyPlugin
    {
        internal const string ReadChannel = "getbacktowork.v1.read";
        internal const string WriteChannel = "getbacktowork.v1.write";
        internal const string StateChannel = "getbacktowork.v1.state";
        internal const string ActivityChannel = "getbacktowork.v1.activity";
        private static bool active;
        private Harmony harmony;

        public void PreInitPatching() { }

        public void Initialize()
        {
            active = true;
            harmony = new Harmony("getbacktowork.barotrauma");
            Patch(harmony, typeof(AIObjectiveManager), nameof(AIObjectiveManager.CreateObjective),
                typeof(CrewPlugin), nameof(CreateOrderObjective), postfix: false);
            Patch(harmony, typeof(AIObjective), nameof(AIObjective.CalculatePriority),
                typeof(CrewPlugin), nameof(FilterManagedObjectives), arguments: Type.EmptyTypes);
            Patch(harmony, typeof(CrewManager), nameof(CrewManager.AddOrder), typeof(CrewPlugin), nameof(FilterReports), postfix: false);
            InstallPlatform(harmony);
        }

        public void OnLoadCompleted()
        {
            if (GameMain.NetworkMember?.IsClient != true) { SettingsStore.Load(); }
            StartNetworking();
            DebugConsole.NewMessage("[Get Back To Work!] Ready");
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

        private static void FilterManagedObjectives(AIObjective __instance, ref float __result)
        {
            if (!active || __result <= 0f || __instance is CrewObjective || __instance.SourceObjective != null ||
                __instance is AIObjectiveFindSafety or AIObjectiveIdle || !SettingsStore.Current.Enabled ||
                GameMain.NetworkMember?.IsClient == true || !__instance.objectiveManager.HasOrder<CrewObjective>()) { return; }
            string key = __instance is AIObjectiveInspectNoises ? "inspectnoises" : __instance.Identifier.Value;
            if (!SettingsStore.Current.IsAllowed(key, TaskCatalog.Role(__instance.character)))
            {
                __instance.Priority = __result = 0f;
            }
        }

        private static bool FilterReports(Order order, ref bool __result)
        {
            if (!active || !SettingsStore.Current.Enabled || GameMain.NetworkMember?.IsClient == true ||
                order?.IsReport != true || order.OrderGiver?.AIController is not HumanAIController ai ||
                !ai.ObjectiveManager.HasOrder<CrewObjective>() ||
                SettingsStore.Current.IsAllowed(order.Identifier.Value, TaskCatalog.Role(order.OrderGiver))) { return true; }
            __result = false;
            return false;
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
