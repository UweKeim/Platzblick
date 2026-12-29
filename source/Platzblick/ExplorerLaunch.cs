namespace Platzblick;

internal static class ExplorerLaunch
{
    internal static void Start(Guid id)
    {
        // Das Desktopfenster gehört dem Explorer des angemeldeten Benutzers.
        const int swcDesktop = 8, swfoNeedDispatch = 1;
        var shellWindows = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        dynamic windows = Activator.CreateInstance(Type.GetTypeFromCLSID(shellWindows, true)!)!;
        object location = 0;
        object? root = null;
        dynamic desktop = windows.FindWindowSW(ref location, ref root, swcDesktop, out int handle, swfoNeedDispatch);
        if (handle == 0 || desktop is null) throw new InvalidOperationException();
        var exe = Environment.ProcessPath!;
        desktop.Document.Application.ShellExecute(exe, $"--install-update {id:N}", Path.GetDirectoryName(exe), "open", 1);
    }
}
