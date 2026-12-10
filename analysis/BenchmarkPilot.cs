#:property PublishAot=false
// .NET 10 file-based application. See protocols/P-0001-development.md.
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length is < 3 or > 5)
{
    Console.Error.WriteLine("Usage: BenchmarkPilot <Truth.Cli.dll> <manifest.json> <new directory> [rounds] [1,2,4,6,8,10,12,16]");
    return 2;
}
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var cli = Path.GetFullPath(args[0]);
var manifest = Path.GetFullPath(args[1]);
var root = Path.GetFullPath(args[2]);
int rounds = args.Length > 3 ? int.Parse(args[3]) : 3;
int[] workers = (args.Length > 4 ? args[4] : "1,2,4,6,8,10,12,16").Split(',').Select(int.Parse).ToArray();
if (rounds < 1 || workers.Length == 0 || workers.Any(n => n < 1) || workers.Distinct().Count() != workers.Length)
    throw new ArgumentException("Expected a positive round count and distinct, positive worker limits.");
if (Directory.Exists(root)) throw new IOException("Use a new campaign directory to prevent timing a resumed run.");
Directory.CreateDirectory(root);
var measurements = new List<Measurement>();
string? referenceHash = null;
long? referenceCount = null;
var json = new JsonSerializerOptions { WriteIndented = true };

// Warm the filesystem and host. Each subsequent sample starts a new process and includes JIT startup.
await Measure(0, workers[0]);
for (int round = 1; round <= rounds; round++)
{
    // Alternate sweep direction and rotate after each pair of rounds to vary thermal and cache order.
    var order = Enumerable.Range(0, workers.Length)
        .Select(i => workers[(i + (round - 1) / 2) % workers.Length]).ToArray();
    if (round % 2 == 0) Array.Reverse(order);
    foreach (var n in order) await Measure(round, n);
}
return 0;

async Task Measure(int round, int parallelism)
{
    var path = Path.Combine(root, $"round-{round:D2}-workers-{parallelism:D2}");
    var start = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        CreateNoWindow = true,
    };
    foreach (var value in new[] { cli, "run", "--manifest", manifest, "--out", path, "--workers", parallelism.ToString() })
        start.ArgumentList.Add(value);
    var timer = Stopwatch.StartNew();
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start the CLI");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    long sampledWorkingSet = 0;
    while (!process.WaitForExit(50))
    {
        process.Refresh();
        try { sampledWorkingSet = Math.Max(sampledWorkingSet, process.WorkingSet64); }
        catch (InvalidOperationException) when (process.HasExited) { }
    }
    timer.Stop();
    Directory.CreateDirectory(path);
    await File.WriteAllTextAsync(Path.Combine(path, "stdout.log"), await stdout);
    await File.WriteAllTextAsync(Path.Combine(path, "stderr.log"), await stderr);
    if (process.ExitCode != 0) throw new InvalidOperationException($"CLI exit {process.ExitCode}. Inspect {path}");
    var trialPath = Path.Combine(path, "trials.jsonl");
    await using var rows = File.OpenRead(trialPath);
    var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(rows));
    long count = File.ReadLines(trialPath).LongCount();
    if (count == 0 || (referenceHash != null && (hash != referenceHash || count != referenceCount)))
        throw new InvalidDataException("Trial count or content differs between worker limits: " + path);
    referenceHash = hash;
    referenceCount = count;
    measurements.Add(new(round, parallelism, count, timer.Elapsed.TotalSeconds, count / timer.Elapsed.TotalSeconds, sampledWorkingSet, hash));
    var checkpoint = Path.Combine(root, "benchmark.json");
    await File.WriteAllTextAsync(checkpoint + ".new", JsonSerializer.Serialize(measurements, json) + "\n");
    File.Move(checkpoint + ".new", checkpoint, overwrite: true);
    Console.WriteLine($"round={round} workers={parallelism} trials={count} elapsed_s={timer.Elapsed.TotalSeconds:F3}");
}

record Measurement(int Round, int Workers, long Trials, double WallSeconds, double TrialsPerSecond,
    long MaxSampledWorkingSetBytes, string TrialsSha256);
