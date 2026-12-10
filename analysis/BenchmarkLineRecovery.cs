#!/usr/bin/env dotnet
#:property PublishAot=false
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 4)
    throw new ArgumentException("BenchmarkLineRecovery <LineRecovery.dll> <P-0014 spectrum.json> <new D:\\ output directory> <source commit>");

const string frozenCommit = "a7406cf";
const string expectedInputSha256 = "a7a6b21c375dd5c8f295a8971bcd835572f696ba2af0e51cb7077e64bb48634b";
const string expectedCsvSha256 = "1b87d7cb245cdc9b7fe7083d05facfd0ab2181f01861bfd26aae980a9dfb56fe";
const string expectedSummaryPath = "results/P-0014/summary.json";
const long expectedRows = 10_240;
const int historiesPerCase = 1_024;
int[] workerCaps = [1, 2, 4, 8, 12, 16];
const long outputBudgetBytes = 256L * 1024 * 1024;
var sourceCommit = args[3];
if (sourceCommit != frozenCommit) throw new InvalidDataException($"Expected frozen source commit {frozenCommit}.");

string executable = Path.GetFullPath(args[0]);
string inputPath = Path.GetFullPath(args[1]);
string root = Path.GetFullPath(args[2]);
if (!string.Equals(Path.GetPathRoot(root), @"D:\", StringComparison.OrdinalIgnoreCase))
    throw new IOException("P-0016 output directory must be on D:.");
if (Directory.Exists(root)) throw new IOException("Use a new campaign directory; resuming or replacing observations is forbidden.");
Directory.CreateDirectory(Path.GetDirectoryName(root)!);
Directory.CreateDirectory(root);

string sourcePath = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "analysis", "LineRecovery.cs"));
if (!File.Exists(sourcePath)) throw new FileNotFoundException("Frozen workload source file not found.", sourcePath);
string sourceSha256 = Sha256(File.ReadAllBytes(sourcePath));
string sourceGitBlob = await Capture("git", ["rev-parse", $"{frozenCommit}:analysis/LineRecovery.cs"]);
string worktreeGitBlob = await Capture("git", ["hash-object", sourcePath]);
if (sourceGitBlob != worktreeGitBlob) throw new InvalidDataException("Workload source is not byte-identical to frozen Git source blob.");
string dllSha256 = Sha256(File.ReadAllBytes(executable));
string inputText = File.ReadAllText(inputPath).ReplaceLineEndings("\n");
string inputSha256 = Sha256(Encoding.UTF8.GetBytes(inputText));
if (inputSha256 != expectedInputSha256) throw new InvalidDataException("LF-normalized P-0014 input hash mismatch.");
byte[] expectedSummaryBytes = File.ReadAllBytes(Path.GetFullPath(expectedSummaryPath));
string expectedSummarySha256 = Sha256(expectedSummaryBytes);
using var expectedSummaryDocument = JsonDocument.Parse(expectedSummaryBytes);
var expectedSummaryRoot = expectedSummaryDocument.RootElement;
if (expectedSummaryRoot.GetProperty("protocol").GetString() != "P-0014" ||
    expectedSummaryRoot.GetProperty("inputNormalizedSha256").GetString() != expectedInputSha256 ||
    expectedSummaryRoot.GetProperty("uncompressedCsvSha256").GetString() != expectedCsvSha256 ||
    expectedSummaryRoot.GetProperty("trialRows").GetInt64() != expectedRows)
    throw new InvalidDataException("Frozen P-0014 science summary does not match the protocol locks.");

string sdkVersion = await Capture("dotnet", ["--version"]);
string runtimeList = await Capture("dotnet", ["--list-runtimes"]);
var machine = await CaptureMachineFacts();
var dDrive = DriveInfo.GetDrives().SingleOrDefault(d => string.Equals(d.Name, @"D:\", StringComparison.OrdinalIgnoreCase));
if (dDrive is null || !dDrive.IsReady) throw new IOException("D: volume is unavailable.");
var storage = new
{
    driveLetter = "D:",
    driveFormat = dDrive.DriveFormat,
    volumeLabel = dDrive.VolumeLabel,
    totalBytes = dDrive.TotalSize,
    freeBytesBeforeCampaign = dDrive.AvailableFreeSpace,
    machineStorageFacts = machine
};

string resultsDirectory = Path.Combine(Environment.CurrentDirectory, "results", "P-0016");
Directory.CreateDirectory(resultsDirectory);
string finalResultPath = Path.Combine(resultsDirectory, "benchmark.json");
string checkpointPath = Path.Combine(resultsDirectory, "benchmark.partial.json");
if (File.Exists(finalResultPath) || File.Exists(checkpointPath)) throw new IOException("P-0016 result already exists; choose an unused results path.");

var warmups = new List<Observation>();
var measured = new List<Observation>();
var roundOrders = new List<RoundOrder>();
var canonicalSummarySha = expectedSummarySha256;
var jsonOptions = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
var campaignClock = Stopwatch.StartNew();
DateTimeOffset campaignStartUtc = DateTimeOffset.UtcNow;
bool budgetStopped = false;

// One excluded warm-up for each fixed worker cap, in ascending order.
for (int i = 0; i < workerCaps.Length; i++)
{
    if (MustStop()) { budgetStopped = true; break; }
    var item = await Measure(isWarmup: true, round: null, position: i, workers: workerCaps[i]);
    warmups.Add(item);
    await Checkpoint();
}

// Exactly twelve paired rounds. Add r modulo six to each registered label.
if (!budgetStopped)
{
    int[] baseLabels = [0, 1, 5, 2, 4, 3];
    for (int round = 0; round < 12 && !budgetStopped; round++)
    {
        int[] labels = baseLabels.Select(label => (label + round) % 6).ToArray();
        var caps = labels.Select(i => workerCaps[i]).ToArray();
        roundOrders.Add(new(round, labels, caps));
        for (int pos = 0; pos < caps.Length; pos++)
        {
            if (MustStop()) { budgetStopped = true; break; }
            var item = await Measure(isWarmup: false, round, pos, caps[pos]);
            measured.Add(item);
            await Checkpoint();
        }
    }
}

campaignClock.Stop();
DateTimeOffset campaignEndUtc = DateTimeOffset.UtcNow;
var capStats = workerCaps.Select(cap => SummarizeCap(cap)).ToArray();
double? fastestMedian = capStats.Where(x => x.MedianWallSeconds.HasValue).Select(x => x.MedianWallSeconds!.Value).DefaultIfEmpty().Min();
int? smallestWithinThreePercent = null;
if (!budgetStopped && capStats.All(x => x.ValidMeasuredRounds == 12) && fastestMedian is > 0)
    smallestWithinThreePercent = capStats.Where(x => x.MedianWallSeconds.HasValue && x.MedianWallSeconds.Value <= fastestMedian.Value * 1.03).OrderBy(x => x.Workers).Select(x => (int?)x.Workers).FirstOrDefault();

var campaign = new
{
    protocol = "P-0016",
    sourceCommit = frozenCommit,
    sourcePath = "analysis/LineRecovery.cs",
    sourceGitBlob = sourceGitBlob,
    sourceSha256 = sourceSha256,
    build = new
    {
        command = "dotnet publish analysis/LineRecovery.cs -c Release -o runs/P-0016/build/publish",
        configuration = "Release, framework-dependent, host runtime",
        executablePathRelative = "runs/P-0016/build/publish/LineRecovery.dll",
        executableSha256 = dllSha256,
        executableBytes = new FileInfo(executable).Length,
        sdkVersion,
        runtimeList,
        workloadPath = "dotnet <LineRecovery.dll> <spectrum.json> <new output directory> <worker cap> (three production arguments)"
    },
    input = new { pathRelative = "results/P-0009/spectrum.json", lineEnding = "LF-normalized UTF-8", sha256 = inputSha256, bytes = Encoding.UTF8.GetByteCount(inputText), pairedTrials = expectedRows, historiesPerCase },
    lockedP14SummarySha256 = expectedSummarySha256,
    lockedUncompressedCsvSha256 = expectedCsvSha256,
    host = new
    {
        osDescription = RuntimeInformation.OSDescription,
        osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
        processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
        frameworkDescription = RuntimeInformation.FrameworkDescription,
        processorCountLogical = Environment.ProcessorCount,
        memoryAvailableToProcessBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
        storage
    },
    method = new
    {
        timing = "Stopwatch monotonic wall time from Process.Start through child exit; excludes source build, runner startup, warm-up verification and after-exit archive decoding/verification.",
        timerIncludes = "child startup/JIT, CPU scheduling, summary serialization, gzip compression and complete output writes",
        timedInvocation = "dotnet LineRecovery.dll spectrum.json <fresh output directory> <worker cap>",
        workerCaps,
        warmupCountPerCap = 1,
        measuredRounds = 12,
        baseLabelOrder = new[] { 0, 1, 5, 2, 4, 3 },
        roundRotation = "left by r modulo 6; labels map to [1,2,4,8,12,16]",
        outputBudgetBytes,
        campaignTimeLimitSeconds = 12 * 60,
        noAffinityOrPriorityChanges = true
    },
    campaignStartUtc,
    campaignEndUtc,
    campaignElapsedSeconds = campaignClock.Elapsed.TotalSeconds,
    budgetStopped,
    executionCount = warmups.Count + measured.Count,
    failedOrInvalidCount = warmups.Concat(measured).Count(o => !o.ValidationPassed),
    outputArchiveBytes = warmups.Concat(measured).Sum(o => o.ArchiveBytes),
    warmups,
    roundOrders,
    measured,
    perCap = capStats,
    fastestMedianWallSeconds = fastestMedian is > 0 ? fastestMedian : null,
    smallestCapWithinThreePercentOfFastestMedian = smallestWithinThreePercent,
    selectionWithheld = smallestWithinThreePercent is null ? "requires twelve valid measured rounds at every cap" : null,
    finalSummarySha256 = canonicalSummarySha,
    notes = "Machine-specific software throughput only. This does not establish model accuracy, hardware science or performance on another workload."
};
await File.WriteAllTextAsync(finalResultPath, JsonSerializer.Serialize(campaign, jsonOptions) + "\n", new UTF8Encoding(false));
if (File.Exists(checkpointPath)) File.Delete(checkpointPath);
Console.WriteLine($"P-0016 complete: executions={warmups.Count + measured.Count}, elapsed_s={campaignClock.Elapsed.TotalSeconds:F3}, selection={smallestWithinThreePercent?.ToString() ?? "withheld"}");

return;

async Task<Observation> Measure(bool isWarmup, int? round, int position, int workers)
{
    string label = isWarmup ? $"warmup-cap-{workers:D2}" : $"round-{round!.Value:D2}-position-{position}-cap-{workers:D2}";
    string runPath = Path.Combine(root, label);
    string relativePath = Path.GetRelativePath(Environment.CurrentDirectory, runPath).Replace('\\', '/');
    var startInfo = new ProcessStartInfo("dotnet")
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true,
        WorkingDirectory = Environment.CurrentDirectory
    };
    foreach (string value in new[] { executable, inputPath, runPath, workers.ToString(CultureInfo.InvariantCulture) })
        startInfo.ArgumentList.Add(value);
    double? wallSeconds = null, processCpuSeconds = null;
    long? peakWorkingSetBytes = null;
    int? exitCode = null;
    string stdout = "", stderr = "";
    var errors = new List<string>();
    var timer = Stopwatch.StartNew();
    try
    {
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet workload process.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        timer.Stop();
        wallSeconds = timer.Elapsed.TotalSeconds;
        exitCode = process.ExitCode;
        stdout = await stdoutTask;
        stderr = await stderrTask;
        try { processCpuSeconds = process.TotalProcessorTime.TotalSeconds; } catch { }
        try { peakWorkingSetBytes = process.PeakWorkingSet64; } catch { }
    }
    catch (Exception ex)
    {
        timer.Stop();
        wallSeconds = timer.Elapsed.TotalSeconds;
        errors.Add("process: " + ex.GetType().Name + ": " + ex.Message);
    }

    long archiveBytes = 0;
    long? decodedCsvBytes = null;
    long? decodedCsvRows = null;
    string? decodedCsvSha256 = null, summarySha256 = null;
    JsonElement? scienceSummary = null;
    if (Directory.Exists(runPath))
    {
        archiveBytes = Directory.EnumerateFiles(runPath, "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length);
        try
        {
            byte[] summaryBytes = await File.ReadAllBytesAsync(Path.Combine(runPath, "summary.json"));
            summarySha256 = Sha256(summaryBytes);
            using var summaryDoc = JsonDocument.Parse(summaryBytes);
            var summary = summaryDoc.RootElement;
            scienceSummary = summary.Clone();
            if (summarySha256 != expectedSummarySha256) errors.Add("summary differs from frozen canonical P-0014 summary SHA-256");
            if (summary.GetProperty("inputNormalizedSha256").GetString() != expectedInputSha256) errors.Add("summary input hash mismatch");
            if (summary.GetProperty("uncompressedCsvSha256").GetString() != expectedCsvSha256) errors.Add("summary CSV hash field mismatch");
            if (summary.GetProperty("trialRows").GetInt64() != expectedRows) errors.Add("summary trial row count mismatch");
            if (summary.GetProperty("cases").GetArrayLength() != 10) errors.Add("summary case count mismatch");

            await using var compressed = File.OpenRead(Path.Combine(runPath, "trials.csv.gz"));
            await using var gzip = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            await gzip.CopyToAsync(decoded);
            byte[] csv = decoded.ToArray();
            decodedCsvBytes = csv.LongLength;
            decodedCsvRows = csv.LongCount(b => b == (byte)'\n') - 1;
            decodedCsvSha256 = Sha256(csv);
            string header = Encoding.UTF8.GetString(csv.AsSpan(0, Math.Min(csv.Length, 200))).Split('\n')[0];
            if (header != "case,history,trueOffset,snr,equalCenter,equalAmplitude,equalScore,weightedCenter,weightedAmplitude,weightedScore") errors.Add("decoded CSV header mismatch");
            if (decodedCsvSha256 != expectedCsvSha256) errors.Add("decoded CSV SHA-256 mismatch");
            if (decodedCsvRows != expectedRows) errors.Add("decoded CSV row count mismatch");
        }
        catch (Exception ex)
        {
            errors.Add("verification: " + ex.GetType().Name + ": " + ex.Message);
        }
    }
    else errors.Add("workload output directory was not created");

    var observation = new Observation(isWarmup, round, position, workers, relativePath, exitCode, wallSeconds,
        processCpuSeconds, peakWorkingSetBytes, archiveBytes, decodedCsvBytes, decodedCsvRows,
        decodedCsvSha256, summarySha256, errors.Count == 0 && exitCode == 0, errors, stdout, stderr, scienceSummary);
    Console.WriteLine($"{(isWarmup ? "warmup" : $"round={round} pos={position}")} cap={workers} exit={exitCode?.ToString() ?? "start-failed"} wall_s={wallSeconds?.ToString("F3", CultureInfo.InvariantCulture) ?? "NA"} archive_bytes={archiveBytes} valid={observation.ValidationPassed}");
    return observation;
}

bool MustStop()
{
    long observedBytes = warmups.Concat(measured).Sum(o => o.ArchiveBytes);
    if (campaignClock.Elapsed.TotalSeconds >= 12 * 60 || observedBytes >= outputBudgetBytes) return true;
    return false;
}

async Task Checkpoint()
{
    var current = new
    {
        protocol = "P-0016",
        sourceCommit = frozenCommit,
        sourceSha256,
        executableSha256 = dllSha256,
        campaignStartUtc,
        warmups,
        roundOrders,
        measured,
        archiveBytes = warmups.Concat(measured).Sum(o => o.ArchiveBytes)
    };
    await File.WriteAllTextAsync(checkpointPath, JsonSerializer.Serialize(current, jsonOptions) + "\n", new UTF8Encoding(false));
}

CapSummary SummarizeCap(int cap)
{
    var capRuns = measured.Where(o => o.Workers == cap).OrderBy(o => o.Round).ToArray();
    var valid = capRuns.Where(o => o.ValidationPassed && o.WallSeconds.HasValue).ToArray();
    double? median = valid.Length == 0 ? null : Median(valid.Select(o => o.WallSeconds!.Value));
    var speedups = valid.Select(o =>
    {
        var baseline = measured.SingleOrDefault(b => !b.IsWarmup && b.Round == o.Round && b.Workers == 1 && b.ValidationPassed && b.WallSeconds.HasValue);
        return baseline is null ? (double?)null : baseline.WallSeconds!.Value / o.WallSeconds!.Value;
    }).Where(v => v.HasValue).Select(v => v!.Value).ToArray();
    return new CapSummary(cap, capRuns.Length, valid.Length,
        median, valid.Length == 0 ? null : valid.Min(o => o.WallSeconds!.Value),
        valid.Length == 0 ? null : valid.Max(o => o.WallSeconds!.Value),
        median is > 0 ? expectedRows / median.Value : null,
        speedups.Length == 0 ? null : Median(speedups), capRuns.Select(o => o.WallSeconds).ToArray());
}

static double Median(IEnumerable<double> source)
{
    double[] a = source.OrderBy(x => x).ToArray();
    return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
}

static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

static async Task<string> Capture(string command, string[] arguments)
{
    var info = new ProcessStartInfo(command) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
    foreach (string value in arguments) info.ArgumentList.Add(value);
    using var p = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {command}.");
    Task<string> stdout = p.StandardOutput.ReadToEndAsync(), stderr = p.StandardError.ReadToEndAsync();
    await p.WaitForExitAsync();
    string output = (await stdout).Trim();
    if (p.ExitCode != 0) throw new InvalidOperationException($"{command} failed ({p.ExitCode}): {(await stderr).Trim()}");
    return output;
}

static async Task<JsonElement?> CaptureMachineFacts()
{
    const string script = "$ErrorActionPreference='Stop'; $p=Get-CimInstance Win32_Processor | Select-Object -First 1 Name,NumberOfCores,NumberOfLogicalProcessors; $o=Get-CimInstance Win32_OperatingSystem | Select-Object Caption,Version,BuildNumber,TotalVisibleMemorySize; $d=Get-Partition -DriveLetter D | Get-Disk | Select-Object Number,FriendlyName,BusType,MediaType,Size,IsSSD; [pscustomobject]@{ processor=$p; operatingSystem=$o; disk=$d } | ConvertTo-Json -Compress -Depth 4";
    var info = new ProcessStartInfo("pwsh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
    info.ArgumentList.Add("-NoProfile"); info.ArgumentList.Add("-Command"); info.ArgumentList.Add(script);
    using var p = Process.Start(info);
    if (p is null) return null;
    Task<string> stdout = p.StandardOutput.ReadToEndAsync(), stderr = p.StandardError.ReadToEndAsync();
    await p.WaitForExitAsync();
    if (p.ExitCode != 0) return JsonDocument.Parse(JsonSerializer.Serialize(new { error = (await stderr).Trim() })).RootElement.Clone();
    using var doc = JsonDocument.Parse(await stdout);
    return doc.RootElement.Clone();
}

record Observation(bool IsWarmup, int? Round, int Position, int Workers, string OutputDirectoryRelative,
    int? ExitCode, double? WallSeconds, double? ProcessCpuSeconds, long? PeakWorkingSetBytes,
    long ArchiveBytes, long? DecodedCsvBytes, long? DecodedCsvRows, string? DecodedCsvSha256,
    string? SummarySha256, bool ValidationPassed, List<string> ValidationErrors, string Stdout, string Stderr,
    JsonElement? ScienceSummary);
record RoundOrder(int Round, int[] LabelOrder, int[] WorkerOrder);
record CapSummary(int Workers, int PlannedMeasuredRounds, int ValidMeasuredRounds, double? MedianWallSeconds,
    double? MinimumWallSeconds, double? MaximumWallSeconds, double? TrialsPerSecondAtMedian,
    double? MedianWithinRoundSpeedupOverOneWorker, double?[] RawWallSeconds);
