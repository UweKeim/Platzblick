using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace Platzblick;

internal interface IUpdateClient
{
    Task<Version?> CheckAsync(CancellationToken token);
    Task InstallAsync(Version version, string scanPath, IProgress<int> progress, CancellationToken token);
}

internal sealed class UpdateClient : IUpdateClient
{
    const string Site = "https://platzblick.uwe.co/";
    const int ManifestLimit = 8192;
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = ManifestLimit
    };
    static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal bool ReturnToAdmin { get; init; }
    internal HttpClient Http { get; init; } = Client;
    internal string PublicKey { get; init; } = UpdateKey.Spki;
    internal Version Current { get; init; } = new(typeof(UpdateClient).Assembly.GetName().Version!.ToString(3));
    internal string Target { get; init; } = Environment.ProcessPath!;
    internal string Registration { get; init; } = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Platzblick";
    internal Func<ProcessStartInfo, Process?> Start { get; init; } = Process.Start;
    internal Func<string, long> AvailableSpace { get; init; } = path => new DriveInfo(path).AvailableFreeSpace;
    internal TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(45);

    sealed record Manifest(string Version, long Size, string Sha256, string Signature);

    async Task<Manifest> ReadAsync(CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        token.ThrowIfCancellationRequested();
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await Http.GetAsync(Site + "update.json", limit.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException();
        var data = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
        if (data.Length > ManifestLimit) throw new InvalidDataException();
        var info = JsonSerializer.Deserialize<Manifest>(data, Json);
        if (info == null || !Version.TryParse(info.Version, out var version) ||
            version.Build < 0 || version.Revision != -1 || version.ToString() != info.Version ||
            version.Major > 65535 || version.Minor > 65535 || version.Build > 65535 ||
            info.Size is <= 0 or > 512 * 1024 * 1024 ||
            info.Sha256 is not { Length: 64 } || !info.Sha256.All(char.IsAsciiHexDigitLower) ||
            string.IsNullOrEmpty(info.Signature)) throw new InvalidDataException();

        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
        var payload = FormattableString.Invariant($"Platzblick\n{info.Version}\n{info.Size}\n{info.Sha256}\n");
        if (!verifier.VerifyData(Encoding.UTF8.GetBytes(payload), Convert.FromBase64String(info.Signature),
            HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException();
        return info;
    }

    public async Task<Version?> CheckAsync(CancellationToken token)
    {
        var version = new Version((await ReadAsync(token).ConfigureAwait(false)).Version);
        return version > Current ? version : null;
    }

    public Task InstallAsync(Version version, string scanPath, IProgress<int> progress, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (MainWindow.IsAdministrator()) throw new UnauthorizedAccessException();
            // Auch das Setup prüft die Existenz des Mutex und erwirbt ihn nicht.
            using var setup = new Mutex(false, @"Local\PlatzblickSetup", out var created);
            if (!created) throw new InvalidOperationException();
            var info = await ReadAsync(token);
            if (version <= Current || version.ToString() != info.Version) throw new InvalidDataException();
            VerifyFile(Target, Current);
            if (AvailableSpace(Target) < info.Size) throw new IOException();
            var id = Guid.NewGuid();
            var download = $"{Target}.{id:N}.tmp";
            var file = new FileStream(download, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan, PreallocationSize = info.Size
            });
            try
            {
                await using (file) await DownloadAsync(file, info, progress, token);
                VerifyFile(download, version);
                token.ThrowIfCancellationRequested();
                progress.Report(100);
                VerifyFile(Target, Current);
                Replace(download, id, version, scanPath);
            }
            finally { TryDelete(download); }
        }, token);

    async Task DownloadAsync(FileStream file, Manifest info, IProgress<int> progress, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        token = limit.Token;
        var url = $"{Site}download/Platzblick-{info.Version}-x64.exe";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Platzblick-Purpose", "update");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentLength is long length && length != info.Size)
            throw new InvalidDataException();
        await using var body = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[128 * 1024];
        int previous = -1;
        int count;
        while ((count = await body.ReadAsync(buffer, token)) > 0)
        {
            if (file.Position + count > info.Size) throw new InvalidDataException();
            await file.WriteAsync(buffer.AsMemory(0, count), token);
            int percent = (int)(file.Position * 99 / info.Size);
            if (percent > previous) progress.Report(previous = percent);
        }
        if (file.Length != info.Size) throw new InvalidDataException();
        file.Flush(flushToDisk: true);
        file.Position = 0;
        var hash = await SHA256.HashDataAsync(file, token);
        if (Convert.ToHexStringLower(hash) != info.Sha256) throw new InvalidDataException();
    }

    static void VerifyFile(string path, Version version)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly)) != 0)
            throw new UnauthorizedAccessException();
        var file = FileVersionInfo.GetVersionInfo(path);
        if (file.ProductName != "Platzblick" || file.FileVersion != version + ".0")
            throw new InvalidDataException();
    }

    RegistryKey? Installation()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Registration);
        if (key?.GetValue("InstallLocation") is not string directory ||
            !string.Equals(Path.Combine(directory, "Platzblick.exe"), Target, StringComparison.OrdinalIgnoreCase))
            return null;
        return Registry.CurrentUser.OpenSubKey(Registration, writable: true) ?? throw new IOException();
    }

    void Replace(string download, Guid id, Version version, string scanPath)
    {
        using var key = Installation();
        var previous = key?.GetValue("DisplayVersion");
        var backup = $"{Target}.{id:N}.bak";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, MainWindow.SignalName(id));
        try
        {
            File.Replace(download, Target, backup);
        }
        catch
        {
            if (!File.Exists(Target) && File.Exists(backup)) File.Move(backup, Target);
            throw;
        }
        try
        {
            key?.SetValue("DisplayVersion", version.ToString());
            var command = new ProcessStartInfo(Target) { UseShellExecute = false };
            command.ArgumentList.Add(scanPath);
            command.ArgumentList.Add(ReturnToAdmin ? "--updated-admin" : "--updated");
            command.ArgumentList.Add(id.ToString("N"));
            using var process = Start(command) ?? throw new InvalidOperationException();
            var timer = Stopwatch.StartNew();
            while (!ready.WaitOne(100))
            {
                if (process.HasExited) throw new InvalidOperationException();
                if (timer.Elapsed < StartupTimeout) continue;
                process.Kill();
                process.WaitForExit(5000);
                throw new TimeoutException();
            }
        }
        catch
        {
            // Die Sicherung ist noch das geladene Programm. File.Replace bräuchte Schreibzugriff darauf.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(Target)) VerifyFile(Target, version);
                    File.Move(backup, Target, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < 50 && ex is IOException or UnauthorizedAccessException)
                {
                    // Auch der Scanner einer fehlgeschlagenen neuen Instanz muss die EXE erst freigeben.
                    Thread.Sleep(100);
                }
            }
            if (previous != null) key?.SetValue("DisplayVersion", previous);
            else key?.DeleteValue("DisplayVersion", false);
            throw;
        }
    }

    // Erst wenn die alte Instanz und ihr Scanner beendet sind, gibt Windows die Sicherung frei.
    internal static async Task CleanupAsync(Guid id)
    {
        var path = $"{Environment.ProcessPath}.{id:N}.bak";
        for (int attempt = 0; attempt < 120; attempt++)
        {
            await Task.Delay(500).ConfigureAwait(false);
            if (!File.Exists(path) || FileVersionInfo.GetVersionInfo(path).ProductName != "Platzblick") return;
            if (TryDelete(path)) break;
        }
    }

    static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
