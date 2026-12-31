using Platzblick.Core;
using System.Diagnostics;

if (args is not ([_] or [_, "--fast-ntfs"])) return 2;
var clock = Stopwatch.StartNew();
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(10));
var next = 0L;
var complete = false;
try
{
    await Scanner.RunAsync(args[0], snapshot =>
    {
        if (snapshot.Scanning && next > clock.ElapsedMilliseconds) return;
        next = clock.ElapsedMilliseconds + 10000;
        var root = snapshot.Root;
        Console.WriteLine($"{clock.ElapsedMilliseconds} ms, files={root.FileCount}, bytes={root.Bytes}, skipped={root.Skipped}, ntfs={snapshot.FastNtfs}, watching={snapshot.Watching}, scanning={snapshot.Scanning}, error={snapshot.Error != null}, peak={Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB");
        if (!snapshot.Scanning)
        {
            complete = snapshot.Error == null;
            stop.Cancel();
        }
    }, stop.Token, fastNtfs: args.Length == 2);
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
return complete ? 0 : 1;
