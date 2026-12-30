using System.Text.Json;

namespace Platzblick;

internal record UpdateSettings(Version? Seen = null, bool Automatic = true, DateTime Checked = default, Version? Available = null,
    bool AlwaysAdmin = false, bool Diagnostics = false, bool HideNews = false)
{
    internal static UpdateSettings Read(string settings)
    {
        try
        {
            return JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(settings + ".updates.json")) ?? new();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        catch (JsonException) { return new(Automatic: false); }
    }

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
                var current = Read(settings);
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
