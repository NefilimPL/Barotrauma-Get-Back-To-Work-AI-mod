using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Barotrauma;

namespace SmarterCrew
{
    internal static class SettingsStore
    {
        public const int MaxBytes = 48000;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly string PathName = Path.Combine("ModSettings", "SmarterCrew.json");

        public static CrewSettings Current { get; private set; } = new CrewSettings();
        public static int Revision { get; private set; }

        public static byte[] Encode(CrewSettings settings) => JsonSerializer.SerializeToUtf8Bytes(settings);

        public static CrewSettings Decode(byte[] data)
        {
            if (data.Length > MaxBytes) { throw new ArgumentException("Settings size"); }
            var value = JsonSerializer.Deserialize<CrewSettings>(Utf8.GetString(data));
            if (value?.IsValid() != true) { throw new ArgumentException("Settings values"); }
            TaskCatalog.Migrate(value);
            TaskCatalog.CheckOptions(value);
            return value;
        }

        public static void Load()
        {
            try
            {
                if (File.Exists(PathName)) { Current = Decode(File.ReadAllBytes(PathName)); }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is JsonException)
            {
                DebugConsole.NewMessage("[SmarterCrew] " + ex.Message);
            }
        }

        public static void Save(CrewSettings value, int expectedRevision)
        {
            if (expectedRevision != Revision) { throw new InvalidOperationException("stale"); }
            value = Decode(Encode(value));
            var bytes = Encode(value);
            Directory.CreateDirectory(Path.GetDirectoryName(PathName));
            string temporary = PathName + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, PathName, overwrite: true);
            Current = value;
            Revision++;
            CrewPlanner.Clear();
        }
    }
}
