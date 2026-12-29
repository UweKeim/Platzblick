using System.IO;
using System.Text.RegularExpressions;

internal static class RecycleRestore
{
    public static Task RestoreAsync(string originalPath) => Task.Run(() =>
    {
        var path = Path.GetFullPath(originalPath);
        if (!path.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) ||
            !Regex.IsMatch(Path.GetDirectoryName(path)!, @"[a-fA-F0-9]{32}") || Path.Exists(path))
            throw new IOException("Nur eigene, eindeutig benannte temporäre Testdaten wiederherstellen.");

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        dynamic bin = shell.NameSpace(10);
        foreach (dynamic item in bin.Items())
        {
            string? parent = item.ExtendedProperty("System.Recycle.DeletedFrom");
            if (parent != Path.GetDirectoryName(path)) continue;
            string name = item.ExtendedProperty("System.FileName");
            if (name != Path.GetFileName(path)) continue;
            item.InvokeVerb("undelete");
            if (!SpinWait.SpinUntil(() => Path.Exists(path), TimeSpan.FromSeconds(10)))
                throw new IOException("Wiederherstellung fehlgeschlagen.");
            return;
        }
        throw new IOException("Eigener Testeintrag fehlt im Papierkorb.");
    });
}
