using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Platzblick;

if (args is ["--install-update", var keyId])
{
    Environment.ExitCode = await UpdateHandoff.RunAsync(Guid.ParseExact(keyId, "N"), new HandoffTests());
    return;
}
if (args is ["--explorer"])
{
    try { await HandoffTests.Test(true); }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        Environment.ExitCode = ex.HResult;
    }
    return;
}

if (args is [var path, "--updated" or "--updated-admin", var id])
{
    if (path == "exit") return;
    if (path == "timeout") { await Task.Delay(10000); return; }
    var signal = Guid.ParseExact(id, "N");
    using var ready = EventWaitHandle.OpenExisting(MainWindow.SignalName(signal));
    File.WriteAllText(Path.Combine(path, "started"), Environment.ProcessPath!);
    ready.Set();
    await UpdateClient.CleanupAsync(signal);
    return;
}

bool live = args is ["--live", _];
if (args.Length != 0 && !live) throw new ArgumentException();
if (!live) await HandoffTests.Test(false);
var source = live ? Path.GetFullPath(args[1]) : Path.Join(AppContext.BaseDirectory, "Platzblick.exe");
var previous = VersionOf(source);
var root = Directory.CreateTempSubdirectory("Platzblick Update ä ").FullName;
var scan = Directory.CreateDirectory(Path.Combine(root, "Prüfung mit Leerzeichen")).FullName;
var target = Path.Combine(root, "Platzblick.exe");
var registration = @"Software\Platzblick-Test-" + Guid.NewGuid().ToString("N");
Process? launched = null;
try
{
    if (live) File.Copy(source, target);
    else foreach (var file in Directory.GetFiles(AppContext.BaseDirectory))
        File.Copy(file, Path.Join(root, Path.GetFileName(file)));

    using var key = Registry.CurrentUser.CreateSubKey(registration);
    key.SetValue("DisplayVersion", previous.ToString());
    key.SetValue("InstallLocation", root);
    using var worker = Process.Start(new ProcessStartInfo(target, "--worker")
        { RedirectStandardInput = true, CreateNoWindow = true, UseShellExecute = false })!;
    try
    {
        if (live)
        {
            var client = new UpdateClient
            {
                Target = target, Registration = registration, Current = previous, Start = Launch
            };
            var latest = await client.CheckAsync(default);
            Check(latest != null && latest.ToString() == typeof(UpdateClient).Assembly.GetName().Version!.ToString(3),
                "Freigabe");
            await client.InstallAsync(latest!, scan, new Progress<int>(), default);
            Check(VersionOf(target) == latest && (string?)key.GetValue("DisplayVersion") == latest!.ToString(),
                "Installation und Registrierung");
            Check(launched != null && !launched.HasExited && launched.MainModule?.FileName == target &&
                launched.MainWindowHandle != 0, "Neues Fenster");
            Console.WriteLine($"Update {previous} → {latest}, Fenster und Registrierung geprüft.");
        }
        else await Scenarios(key, worker);
    }
    finally
    {
        worker.StandardInput.Close();
        Check(worker.WaitForExit(5000), "Scanner beenden");
    }

    if (live)
    {
        for (int i = 0; i < 50 && Directory.GetFiles(root, "*.bak").Length > 0; i++) await Task.Delay(100);
        Check(Directory.GetFiles(root, "*.bak").Length == 0, "Sicherung entfernt");
        Check(launched!.CloseMainWindow() && launched.WaitForExit(10000), "Testfenster beenden");
    }
    Console.WriteLine("UpdateTests OK");
}
finally
{
    if (launched != null)
    {
        if (!launched.HasExited) { launched.Kill(); launched.WaitForExit(5000); }
        launched.Dispose();
    }
    Registry.CurrentUser.DeleteSubKey(registration, false);
    for (int retry = 0; ; retry++)
    {
        try { Directory.Delete(root, true); break; }
        catch (Exception ex) when (retry < 50 && ex is IOException or UnauthorizedAccessException)
        { await Task.Delay(100); }
    }
}

Process Launch(ProcessStartInfo command)
{
    Check(command.FileName == target && command.ArgumentList[1] == (live ? "--updated" : "--updated-admin"), "Programm und Argumente");
    command.CreateNoWindow = true;
    launched = Process.Start(command)!;
    return Process.GetProcessById(launched.Id);
}

async Task Scenarios(RegistryKey key, Process worker)
{
    byte[] original = File.ReadAllBytes(target);
    byte[] package = File.ReadAllBytes(Path.Join(root, "UpdateTests.exe"));
    Version next = VersionOf(Path.Join(root, "UpdateTests.exe"));
    using var certificate = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    string hash = Convert.ToHexStringLower(SHA256.HashData(package));
    string Signed(string version, long? bytes = null, string? digest = null)
    {
        long size = bytes ?? package.Length;
        string sha256 = digest ?? hash;
        var payload = Encoding.UTF8.GetBytes($"Platzblick\n{version}\n{size}\n{sha256}\n");
        var signature = Convert.ToBase64String(certificate.SignData(payload, HashAlgorithmName.SHA256));
        return JsonSerializer.Serialize(new { version, size, sha256, signature });
    }

    var good = Signed(next.ToString());
    var network = new Network(good, package);
    long space = package.Length;
    using var http = new HttpClient(network);
    var client = new UpdateClient
    {
        ReturnToAdmin = true, Http = http, Target = target, Registration = registration, Current = previous,
        PublicKey = Convert.ToBase64String(certificate.ExportSubjectPublicKeyInfo()),
        AvailableSpace = _ => space,
        StartupTimeout = TimeSpan.FromSeconds(4), Start = Launch
    };

    void Intact()
    {
        Check(original.SequenceEqual(File.ReadAllBytes(target)), "Alte Version");
        Check(!worker.HasExited, "Scanner");
        Check((string?)key.GetValue("DisplayVersion") == previous.ToString(), "Alte Registrierung");
        Check(!Directory.EnumerateFiles(root, "*.tmp").Any() && !Directory.EnumerateFiles(root, "*.bak").Any(),
            "Temporäre Daten entfernt");
    }

    foreach (var version in new[] { "0.0.0", previous.ToString(), next.ToString() })
    {
        network.Manifest = Signed(version);
        Check(await client.CheckAsync(default) == (version == next.ToString() ? next : null), "Versionsvergleich");
    }
    foreach (string invalid in new[]
    {
        "{", "null", "{}", new string(' ', 10000) + good, good.Replace(hash, new string('0', 64)),
        good.Replace("{", "{\"url\":\"https://invalid.invalid/\","),
        good.Replace("{", "{\"size\":1,"), Signed("1.0"), Signed("01.2.3"), Signed("1.2.3.0"),
        Signed("1.2.3/../"), Signed("999999.0.0"), Signed("1.2.3", 0), Signed("1.2.3", long.MaxValue),
        Signed("1.2.3", digest: hash.ToUpperInvariant())
    })
    {
        network.Manifest = invalid;
        await Reject(() => client.CheckAsync(default));
    }
    network.Manifest = good;
    network.Status = HttpStatusCode.Redirect;
    await Reject(() => client.CheckAsync(default));
    network.Status = HttpStatusCode.OK;
    network.Offline = true;
    await Reject(() => client.CheckAsync(default));
    network.Offline = false;
    await Reject(() => client.CheckAsync(new CancellationToken(true)));
    Check(network.Downloads == 0, "Kein Download ohne Bestätigung");
    Intact();

    async Task Fail(string? path = null, Version? version = null, CancellationToken token = default,
        IProgress<int>? progress = null)
    {
        await Reject(() => client.InstallAsync(version ?? next, path ?? scan, progress ?? new Progress<int>(), token));
        Intact();
    }

    await Fail(version: new(100, 0, 0));
    network.Manifest = Signed(previous.ToString());
    await Fail(version: previous);
    network.Manifest = good;
    using (new Mutex(false, @"Local\PlatzblickSetup")) await Fail();
    foreach (var available in new[] { 0, package.Length - 1 })
    {
        space = available;
        await Fail();
    }
    space = package.Length;
    Check(network.Downloads == 0, "Keine Installation bei Konflikt");
    File.SetAttributes(target, FileAttributes.ReadOnly);
    try { await Fail(); }
    finally { File.SetAttributes(target, FileAttributes.Normal); }
    using (File.OpenRead(target)) await Fail();
    network.Bytes = package[..^1];
    await Fail();
    network.Bytes = [.. package, 0];
    await Fail();
    network.Bytes = new byte[package.Length];
    await Fail();
    network.Bytes = package;
    network.Interrupt = true;
    await Fail();
    network.Interrupt = false;
    using (var cancellation = new CancellationTokenSource())
        await Fail(token: cancellation.Token, progress: new Track(_ => cancellation.Cancel()));
    network.Manifest = Signed("100.0.0");
    await Fail(version: new(100, 0, 0));
    network.Manifest = good;

    Task<int>? helper = null;
    Task ThroughHelper(Version version, IProgress<int> progress) =>
        UpdateHandoff.InstallAsync(version, scan, progress, default,
            id => helper = Task.Run(() => UpdateHandoff.RunAsync(id, client)), TimeSpan.FromSeconds(10));
    await Reject(() => ThroughHelper(new Version(100, 0, 0), new Track(_ => { })));
    Check(await helper! == 1, "Helfer verwirft geänderte Version");
    Intact();

    await Fail("exit");
    Check(launched?.HasExited == true, "Start abgebrochen");
    launched!.Dispose();
    launched = null;
    await Fail("timeout");
    Check(launched?.HasExited == true, "Startzeit überschritten");
    launched!.Dispose();
    launched = null;
    foreach (bool installed in new[] { false, true })
    {
        key.SetValue("InstallLocation", installed ? root : scan);
        var values = new List<int>();
        if (installed)
        {
            await ThroughHelper(next, new Track(values.Add));
            Check(await helper! == 0, "Installation über Helfer");
        }
        else await client.InstallAsync(next, scan, new Track(values.Add), default);
        Check(values.Count > 1 && values.SequenceEqual(values.Distinct().Order()) && values.Last() == 100,
            "Fortschritt");
        Check(File.ReadAllText(Path.Join(scan, "started")) == target && File.ReadAllBytes(target).SequenceEqual(package),
            "Neues Programm am gleichen Ort");
        Check((string?)key.GetValue("DisplayVersion") == (installed ? next : previous).ToString(),
            "Nur passende Registrierung");
        if (!worker.HasExited)
        {
            worker.StandardInput.Close();
            Check(worker.WaitForExit(5000), "Scanner nach Austausch");
        }
        Check(launched!.WaitForExit(5000) && launched.ExitCode == 0 &&
            !Directory.EnumerateFiles(root, "*.bak").Any(), "Übergabe und Bereinigung");
        launched.Dispose();
        launched = null;
        if (!installed) File.WriteAllBytes(target, original);
    }
}

static Version VersionOf(string file) => new(Version.Parse(FileVersionInfo.GetVersionInfo(file).FileVersion!).ToString(3));

static async Task Reject(Func<Task> action)
{
    try { await action(); }
    catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or
        JsonException or UnauthorizedAccessException or OperationCanceledException or TimeoutException or InvalidOperationException)
    { return; }
    throw new Exception("Unerwarteter Erfolg");
}

static void Check(bool success, string name)
{
    if (!success) throw new Exception(name);
}

sealed class Track(Action<int> report) : IProgress<int>
{
    public void Report(int value) => report(value);
}

sealed class Network(string manifest, byte[] bytes) : HttpMessageHandler
{
    internal string Manifest = manifest;
    internal byte[] Bytes = bytes;
    internal bool Offline;
    internal bool Interrupt;
    internal HttpStatusCode Status = HttpStatusCode.OK;
    internal int Downloads;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (Offline) throw new HttpRequestException();
        if (request.Method != HttpMethod.Get || request.Content != null) throw new Exception("Unerwartete Nutzdaten");
        bool manifestRequest = request.RequestUri!.AbsoluteUri == "https://platzblick.uwe.co/update.json";
        var purpose = request.Headers.TryGetValues("X-Platzblick-Purpose", out var values) ? values.Single() : null;
        if (purpose != (manifestRequest ? null : "update")) throw new Exception("Nur Paketabrufe als Update kennzeichnen");
        if (manifestRequest)
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Manifest) });
        if (request.RequestUri.AbsoluteUri != "https://platzblick.uwe.co/download/Platzblick-99.0.0-x64.exe" &&
            request.RequestUri.AbsoluteUri != "https://platzblick.uwe.co/download/Platzblick-100.0.0-x64.exe")
            throw new Exception("Falscher Downloadpfad");
        Downloads++;
        if (Interrupt) throw new HttpRequestException();
        return Task.FromResult(new HttpResponseMessage(Status) { Content = new ByteArrayContent(Bytes) });
    }
}
