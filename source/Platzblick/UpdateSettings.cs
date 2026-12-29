using System.Text.Json;

namespace Platzblick;

internal record UpdateSettings(Version? Seen = null, bool Automatic = true, DateTime Checked = default, Version? Available = null)
{
    internal static bool Edit(string settings, Func<UpdateSettings, UpdateSettings> edit)
    {
        // Auch parallel gestartete Instanzen sollen Einführung und Tagesprüfung nur einmal zeigen bzw. ausführen.
        string file = settings + ".updates.json";
        try
        {
            using var mutex = new Mutex(false, @"Local\Platzblick-UpdateSettings");
            try { if (!mutex.WaitOne(TimeSpan.FromSeconds(2))) return false; }
            catch (AbandonedMutexException) { }
            try
            {
                UpdateSettings current = new();
                if (File.Exists(file))
                {
                    try { current = JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(file)) ?? new(); }
                    catch (JsonException) { current = new(Automatic: false); }
                }
                var next = edit(current);
                if (current == next) return true;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                string temp = file + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllText(temp, JsonSerializer.Serialize(next));
                    File.Move(temp, file, true);
                }
                finally { File.Delete(temp); }
                return true;
            }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }
}
