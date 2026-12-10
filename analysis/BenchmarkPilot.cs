#:property PublishAot=false
// .NET 10 file-based application. See protocols/P-0001-development.md.
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

bool paired = args.FirstOrDefault() == "--compare";
if (paired ? args.Length is < 5 or > 7 : args.Length is < 3 or > 5)
{
    Console.Error.WriteLine("Usage: BenchmarkPilot <Truth.Cli.dll> <manifest.json> <new directory> [rounds] [1,2,4,6,8,10,12,16]");
    Console.Error.WriteLine("       BenchmarkPilot --compare <baseline.dll> <candidate.dll> <manifest.json> <new directory> [rounds] [1,12,16]");
    return 2;
}
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int startIndex = paired ? 2 : 0;
var cli = Path.GetFullPath(args[startIndex]);
var baselineCli = paired ? Path.GetFullPath(args[1]) : cli;
var manifest = Path.GetFullPath(args[startIndex + 1]);
var root = Path.GetFullPath(args[startIndex + 2]);
int rounds = args.Length > startIndex + 3 ? int.Parse(args[startIndex + 3]) : paired ? 5 : 3;
var workerList = args.Length > startIndex + 4 ? args[startIndex + 4] : paired ? "1,12,16" : "1,2,4,6,8,10,12,16";
int[] workers = workerList.Split(',').Select(int.Parse).ToArray();
if (rounds < 1 || workers.Length == 0 || workers.Any(n => n < 1) || workers.Distinct().Count() != workers.Length)
    throw new ArgumentException("Expected a positive round count and distinct, positive worker limits.");
if (Directory.Exists(root)) throw new IOException("Use a new campaign directory to prevent timing a resumed run.");
Directory.CreateDirectory(root);
var measurements = new List<Measurement>();
string? referenceHash = paired ? "fa5fbd497ff8cbbe6aeb8131cb9d7676c843328ef78460ba194fec13e2f59515" : null;
long? referenceCount = paired ? 13248 : null;
var json = new JsonSerializerOptions { WriteIndented = true };

// Warm the filesystem and host. Each subsequent sample starts a new process and includes JIT startup.
if (paired)
{
    foreach (var n in workers)
    {
        await Measure(0, n, "baseline");
        await Measure(0, n, "candidate");
    }
}
else await Measure(0, workers[0], null);
for (int round = 1; round <= rounds; round++)
{
    // Alternate sweep direction and rotate after each pair of rounds to vary thermal and cache order.
    int rotation = paired ? round - 1 : (round - 1) / 2;
    var order = Enumerable.Range(0, workers.Length).Select(i => workers[(i + rotation) % workers.Length]).ToArray();
    if (!paired && round % 2 == 0) Array.Reverse(order);
    foreach (var n in order)
    {
        if (paired)
        {
            await Measure(round, n, round % 2 == 1 ? "baseline" : "candidate");
            await Measure(round, n, round % 2 == 1 ? "candidate" : "baseline");
        }
        else await Measure(round, n, null);
    }
}
return 0;

async Task Measure(int round, int parallelism, string? variant)
{
    var path = Path.Combine(root, $"round-{round:D2}-workers-{parallelism:D2}" + (variant == null ? "" : "-" + variant));
    var start = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        CreateNoWindow = true,
    };
    foreach (var value in new[] { variant == "baseline" ? baselineCli : cli, "run", "--manifest", manifest, "--out", path, "--workers", parallelism.ToString() })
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
    measurements.Add(new(round, parallelism, count, timer.Elapsed.TotalSeconds, count / timer.Elapsed.TotalSeconds, sampledWorkingSet, hash, variant, rows.Length));
    var checkpoint = Path.Combine(root, "benchmark.json");
    await File.WriteAllTextAsync(checkpoint + ".new", JsonSerializer.Serialize(measurements, json) + "\n");
    File.Move(checkpoint + ".new", checkpoint, overwrite: true);
    Console.WriteLine($"round={round} workers={parallelism} {variant} trials={count} elapsed_s={timer.Elapsed.TotalSeconds:F3}");
}

record Measurement(int Round, int Workers, long Trials, double WallSeconds, double TrialsPerSecond,
    long MaxSampledWorkingSetBytes, string TrialsSha256, string? Variant, long FileBytes);
