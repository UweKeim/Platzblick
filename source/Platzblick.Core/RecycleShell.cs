using System.Runtime.InteropServices;

namespace Platzblick.Core;

internal static class RecycleShell
{
    internal static void Move(string path, Action verify)
    {
        try { Recycle(path, verify); }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentException
            or InvalidCastException or NotSupportedException)
        {
            throw Error(ex.HResult);
        }
    }

    internal static IOException Error(int hr) => new((uint)hr switch
    {
        0x80070002 or 0x80070003 or 0x80270023 => "Der Eintrag wurde bereits verschoben oder entfernt.",
        0x80070005 or 0x80270002 or 0x80270021 or 0x80270022 => "Die Berechtigung zum Verschieben fehlt.",
        0x80070020 or 0x80270027 or 0x80270028 => "Eine Datei oder ein Ordner ist gesperrt. Bitte zuerst schließen.",
        0x80070070 or 0x80270032 or 0x80270033 => "Auf dem Laufwerk ist zu wenig Platz für den Papierkorb.",
        0x80270036 or 0x8027003A => "Auf diesem Laufwerk ist kein Papierkorb verfügbar.",
        0x80270037 => "Der Eintrag ist zu groß für den Papierkorb.",
        0x80270038 => "Der Pfad ist zu lang für den Papierkorb.",
        _ => "Windows kann diesen Eintrag nicht in den Papierkorb verschieben."
    }, hr);

    private static void Recycle(string path, Action verify)
    {
        Guid iid = typeof(IShellItem).GUID;
        Guid bin = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC"); // FOLDERID_RecycleBinFolder
        Guid transfer = new("D5E346A1-F753-4932-B403-4574800E2498"); // BHID_Transfer
        SHGetKnownFolderItem(in bin, 0, 0, in iid, out var destination);
        SHCreateItemFromParsingName(path, 0, in iid, out var item);
        const uint fileSystemPath = 0x80058000; // SIGDN_FILESYSPATH
        item.GetDisplayName(fileSystemPath, out var shellPath);
        if (!path.Equals(shellPath, StringComparison.Ordinal))
            throw new IOException("Windows hat einen anderen Pfad als den ausgewählten gemeldet.");
        item.GetParent(out var parent);
        parent.BindToHandler(0, in transfer, typeof(ITransferSource).GUID, out var source);
        verify();
        // Nur RecycleItem aufrufen. Bei fehlendem Platz oder deaktiviertem Papierkorb abbrechen.
        int hr = source.RecycleItem(item, destination, 0, out var recycled);
        if (hr < 0) throw Error(hr);
        const int dontProcessChildren = 0x00270008;
        if (hr is not (0 or dontProcessChildren) || recycled == null)
            throw new IOException("Windows hat das Verschieben in den Papierkorb nicht bestätigt.");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, out IShellItem item);

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetKnownFolderItem(in Guid folder, uint flags, nint token, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid, out ITransferSource source);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    [ComImport, Guid("00ADB003-BDE9-45C6-8E29-D09F9353E108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITransferSource
    {
        void Advise();
        void Unadvise();
        void SetProperties();
        void OpenItem();
        void MoveItem();
        [PreserveSig] int RecycleItem(IShellItem source, IShellItem destination, uint flags, out IShellItem recycled);
    }
}
