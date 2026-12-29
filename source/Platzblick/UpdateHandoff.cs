using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Platzblick;

internal static class UpdateHandoff
{
    const byte Done = 101;
    const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    static readonly TimeSpan Startup = TimeSpan.FromSeconds(30);
    sealed record Request(Version Version, string Path);
    static string Name(Guid id) => $"Platzblick.Update.{id:N}";

    internal static Task InstallAsync(Version version, string path, IProgress<int> progress, CancellationToken token) =>
        InstallAsync(version, path, progress, token, ExplorerLaunch.Start, Startup);

    internal static async Task InstallAsync(Version version, string path, IProgress<int> progress, CancellationToken token,
        Action<Guid> launch, TimeSpan timeout)
    {
        token.ThrowIfCancellationRequested();
        var id = Guid.NewGuid();
        // Der Prozess mit normalen Rechten legt die Pipe an. Nur er führt die Installation aus.
        using var pipe = new NamedPipeClientStream(".", Name(id), PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        await Task.Run(() => launch(id), limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        await pipe.ConnectAsync(limit.Token).ConfigureAwait(false);
        // Bei erhöhten Prozessen kann der Standardbesitzer die Administratorengruppe sein.
        // Der normale Helfer muss dem tatsächlichen Benutzerkonto gehören.
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User == null || !identity.User.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException();
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid)) throw new IOException();
        CheckPeer(pid);
        var request = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Request(version, path)) + "\n");
        await pipe.WriteAsync(request, limit.Token);
        using var abort = token.Register(() =>
        {
            try { pipe.WriteByte(0); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(13));
        byte[] response = new byte[1];
        while (await pipe.ReadAsync(response, deadline.Token) == 1)
        {
            if (response[0] == Done) return;
            if (response[0] > 100) throw new InvalidDataException();
            progress.Report(response[0]);
        }
        token.ThrowIfCancellationRequested();
        throw new IOException();
    }

    internal static async Task<int> RunAsync(Guid id, IUpdateClient client)
    {
        if (MainWindow.IsAdministrator()) return 1;
        try
        {
            using var pipe = new NamedPipeServerStream(Name(id), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
            using var limit = new CancellationTokenSource(Startup);
            await pipe.WaitForConnectionAsync(limit.Token);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid)) return 1;
            CheckPeer(pid);
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
            var line = await reader.ReadLineAsync(limit.Token);
            if (line == null || JsonSerializer.Deserialize<Request>(line) is not { Version: { } version, Path: { } path }
                || !Path.IsPathFullyQualified(path)) return 1;
            using var cancel = new CancellationTokenSource();
            var interrupted = pipe.ReadAsync(new byte[1], cancel.Token).AsTask();
            var install = client.InstallAsync(version, path, new Reporter(pipe), cancel.Token);
            if (await Task.WhenAny(install, interrupted) == interrupted) cancel.Cancel();
            await install;
            pipe.WriteByte(Done);
            cancel.Cancel();
            return 0;
        }
        catch (Exception) { return 1; }
    }

    sealed class Reporter(Stream stream) : IProgress<int>
    {
        public void Report(int value) => stream.WriteByte(checked((byte)value));
    }

    // Beide Enden müssen zur selben Programmdatei und Windows-Sitzung gehören.
    static void CheckPeer(int pid)
    {
        using var peer = Process.GetProcessById(pid);
        using var current = Process.GetCurrentProcess();
        using var handle = OpenProcess(0x1000, false, pid);
        var path = new StringBuilder(32768);
        int length = path.Capacity;
        if (peer.SessionId != current.SessionId || handle.IsInvalid ||
            !QueryFullProcessImageName(handle, 0, path, ref length) ||
            !string.Equals(path.ToString(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException();
    }

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out int pid);
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out int pid);
    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int length);
}
