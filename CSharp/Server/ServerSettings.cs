using System;
using System.Linq;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Barotrauma;
using Barotrauma.LuaCs;
using Barotrauma.Networking;
using HarmonyLib;

namespace GetBackToWork
{
    public sealed partial class CrewPlugin
    {
        private sealed class RequestTimes
        {
            public double Read = double.NegativeInfinity;
            public double Write = double.NegativeInfinity;
        }
        private readonly ConditionalWeakTable<Client, RequestTimes> requestTimes = new();
        private static double nextActivity;

        partial void InstallPlatform(Harmony patcher) =>
            Patch(patcher, typeof(CrewManager), nameof(CrewManager.Update), typeof(CrewPlugin), nameof(SendActivity));

        partial void StartNetworking()
        {
            Network.Receive(ReadChannel, ReceiveRead);
            Network.Receive(WriteChannel, ReceiveWrite);
        }

        private static INetworkingService Network => LuaCsSetup.Instance.NetworkingService;

        private static void SendActivity()
        {
            if (!Active || CrewPlanner.Now < nextActivity || GameMain.Server is not GameServer server || !server.GameStarted) { return; }
            nextActivity = CrewPlanner.Now + 1;
            if (!Network.IsActive || server.ConnectedClients.Count == 0) { return; }
            var activity = Character.CharacterList.Where(bot => bot.IsBot && bot.IsOnPlayerTeam && !bot.Removed && !bot.IsDead)
                .Select(bot => (bot, task: bot.AIController is HumanAIController ai ? CrewObjective.Activity(ai) : ""))
                .Where(entry => entry.task.Length > 0).ToArray();
            foreach (var team in server.ConnectedClients.GroupBy(client => client.Character?.TeamID))
            {
                var visible = activity.Where(entry => team.Key == null || entry.bot.TeamID == team.Key).Take(512).ToArray();
                foreach (var client in team)
                {
                    var message = Network.Start(ActivityChannel);
                    message.WriteUInt16((ushort)visible.Length);
                    foreach (var entry in visible)
                    {
                        message.WriteUInt16(entry.bot.ID);
                        message.WriteString(entry.task);
                    }
                    Network.SendToClient(message, client.Connection);
                }
            }
        }

        private static bool CanEdit(Client client) =>
            Active && client != null && client.HasPermission(ClientPermissions.ManageSettings);

        private void ReceiveRead(IReadMessage message, Client client)
        {
            if (!CanEdit(client)) { return; }
            var times = requestTimes.GetOrCreateValue(client);
            if (CrewPlanner.Now - times.Read < 0.6) { return; }
            times.Read = CrewPlanner.Now;
            Reply(client, 0);
        }

        private void ReceiveWrite(IReadMessage message, Client client)
        {
            if (!CanEdit(client)) { return; }
            var times = requestTimes.GetOrCreateValue(client);
            if (CrewPlanner.Now - times.Write < 0.8) { return; }
            times.Write = CrewPlanner.Now;
            byte result = 1;
            try
            {
                int revision = message.ReadInt32();
                int length = message.ReadUInt16();
                if (length is <= 0 or > SettingsStore.MaxBytes) { throw new ArgumentException("Settings size"); }
                SettingsStore.Save(SettingsStore.Decode(message.ReadBytes(length)), revision);
            }
            catch (InvalidOperationException) { result = 2; }
            catch (Exception ex) when (ex is ArgumentException || ex is JsonException || ex is IOException ||
                                      ex is UnauthorizedAccessException || ex is IndexOutOfRangeException || ex is InvalidDataException)
            {
                result = 3;
            }
            if (CanEdit(client)) { Reply(client, result); }
        }

        private static void Reply(Client client, byte status)
        {
            byte[] data = SettingsStore.Encode(SettingsStore.Current);
            var message = Network.Start(StateChannel);
            message.WriteByte(status);
            message.WriteInt32(SettingsStore.Revision);
            message.WriteUInt16((ushort)data.Length);
            message.WriteBytes(data, 0, data.Length);
            Network.SendToClient(message, client.Connection);
        }
    }
}
