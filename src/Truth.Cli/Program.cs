using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Truth.Core;

namespace Truth.Cli;

internal static class Program
{
    private static readonly CancellationTokenSource Shutdown = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.Strict,
        WriteIndented = false
    };

    static Program() => JsonOptions.Converters.Add(new JsonStringEnumConverter());

    public static async Task<int> Main(string[] args)
    {
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Shutdown.Cancel(); };
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                PrintHelp();
                return 0;
            }

            return args[0] switch
            {
                "run" => await RunAsync(ParseOptions(args[1..], "--manifest", "--out", "--workers")),
                "replay" => await ReplayAsync(ParseOptions(args[1..], "--run", "--id")),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'. Use 'help'.")
            };
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Interrupted at a durable checkpoint; rerun the same command to resume.");
            return 130;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private static async Task<int> RunAsync(Dictionary<string, string> options)
    {
        var manifestPath = Required(options, "--manifest");
        var output = Path.GetFullPath(Required(options, "--out"));
        var workers = options.TryGetValue("--workers", out var workerText)
            ? int.Parse(workerText, CultureInfo.InvariantCulture)
            : Environment.ProcessorCount;
        if (workers < 1) throw new ArgumentOutOfRangeException("--workers", "Must be >= 1.");

        var manifestBytes = await File.ReadAllBytesAsync(manifestPath);
        var manifest = JsonSerializer.Deserialize<PilotManifest>(manifestBytes, JsonOptions)
            ?? throw new InvalidDataException("Manifest is empty.");
        Validate(manifest);
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(Path.Combine(output, "performance"));
        using var runGuard = new FileStream(Path.Combine(output, ".runner.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var recordsPath = Path.Combine(output, "trials.jsonl");
        var lockPath = Path.Combine(output, "run.json");
        var modelPath = typeof(Spectrograph).Assembly.Location;
        if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
            throw new InvalidOperationException("Could not locate loaded Truth.Core model binary for provenance.");
        var modelHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(modelPath))).ToLowerInvariant();
        var cliPath = Assembly.GetExecutingAssembly().Location;
        var cliHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(cliPath))).ToLowerInvariant();
        var normalized = Normalize(manifest);
        var configHash = Hash(JsonSerializer.Serialize(normalized, JsonOptions));
        var env = new RuntimeLock(Environment.CommandLine, RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(), Environment.Version.ToString());
        var runLock = new RunLock("truth-run-v1", configHash, modelHash, Path.GetFileName(modelPath), cliHash, normalized, env);

        if (File.Exists(lockPath))
        {
            var old = JsonSerializer.Deserialize<RunLock>(await File.ReadAllBytesAsync(lockPath), JsonOptions)
                ?? throw new InvalidDataException("Existing run.json is invalid.");
            if (old.Schema != runLock.Schema || old.ConfigHash != configHash || old.ModelHash != modelHash || old.CliHash != cliHash ||
                Hash(JsonSerializer.Serialize(Normalize(old.Manifest), JsonOptions)) != old.ConfigHash)
                throw new InvalidDataException("Output directory belongs to a different manifest/configuration, model binary, or CLI binary; refusing resume.");
        }
        else
        {
            if (File.Exists(recordsPath) && new FileInfo(recordsPath).Length > 0)
                throw new InvalidDataException("trials.jsonl exists without run.json; refusing unsafe reuse.");
            await AtomicWriteAsync(lockPath, JsonSerializer.SerializeToUtf8Bytes(runLock, JsonOptions));
        }

        var configs = Expand(manifest).OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
        int recovered = ReadCommittedPrefix(recordsPath, configs);
        Console.WriteLine($"planned={configs.Length} complete={recovered} remaining={configs.Length - recovered} workers={workers}");
        var computeTicks = 0L;
        var wall = System.Diagnostics.Stopwatch.StartNew();
        const int batchSize = 64;
        var buffer = new ArrayBufferWriter<byte>(65536);
        await using var stream = new FileStream(recordsPath, FileMode.Append, FileAccess.Write, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
        for (var start = recovered; start < configs.Length; start += batchSize)
        {
            int count = Math.Min(batchSize, configs.Length - start);
            var completed = new byte[count][];
            var trialTicks = new long[count];
            await Parallel.ForAsync(0, count, new ParallelOptions
            {
                MaxDegreeOfParallelism = workers,
                CancellationToken = Shutdown.Token
            }, (index, _) =>
            {
                var begin = Stopwatch.GetTimestamp();
                var item = configs[start + index];
                var result = Spectrograph.Run(item.Scene, item.Arm, item.Seed);
                trialTicks[index] = Stopwatch.GetTimestamp() - begin;
                completed[index] = JsonSerializer.SerializeToUtf8Bytes(CreateRecord(item, result), JsonOptions);
                return ValueTask.CompletedTask;
            });
            computeTicks += trialTicks.Sum();

            buffer.ResetWrittenCount();
            foreach (var row in completed)
            {
                buffer.Write(row);
                buffer.Write("\n"u8);
            }
            await stream.WriteAsync(buffer.WrittenMemory);
            await stream.FlushAsync();
            stream.Flush(flushToDisk: true); // durable checkpoint; a crash before newline is repaired on resume
            Console.WriteLine($"checkpoint={start + count}/{configs.Length}");
        }

        wall.Stop();
        var perf = new PerformanceRecord("performance-v1", DateTimeOffset.UtcNow,
            configs.Length - recovered, computeTicks, wall.ElapsedTicks, System.Diagnostics.Stopwatch.Frequency,
            Environment.Version.ToString(), workers);
        await AtomicWriteAsync(Path.Combine(output, "performance", $"compute-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfffZ}.json"),
            JsonSerializer.SerializeToUtf8Bytes(perf, JsonOptions));
        Console.WriteLine($"done records={configs.Length} output={recordsPath}");
        return 0;
    }

    private static async Task<int> ReplayAsync(Dictionary<string, string> options)
    {
        var runDir = Path.GetFullPath(Required(options, "--run"));
        var id = Required(options, "--id");
        var lockData = JsonSerializer.Deserialize<RunLock>(await File.ReadAllBytesAsync(Path.Combine(runDir, "run.json")), JsonOptions)
            ?? throw new InvalidDataException("Invalid run.json.");
        var manifest = lockData.Manifest;
        Validate(manifest);
        if (lockData.Schema != "truth-run-v1") throw new InvalidDataException("Unsupported run lock.");
        var config = Expand(manifest).SingleOrDefault(x => x.Id == id)
            ?? throw new KeyNotFoundException($"Trial ID '{id}' is not in this run manifest.");
        var modelPath = typeof(Spectrograph).Assembly.Location;
        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(modelPath))).ToLowerInvariant();
        var cliHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Assembly.GetExecutingAssembly().Location))).ToLowerInvariant();
        var lockedConfigHash = Hash(JsonSerializer.Serialize(Normalize(manifest), JsonOptions));
        if (hash != lockData.ModelHash || cliHash != lockData.CliHash || lockedConfigHash != lockData.ConfigHash)
            throw new InvalidDataException("Loaded model/CLI binary or manifest does not match the run lock.");
        var result = Spectrograph.Run(config.Scene, config.Arm, config.Seed);
        Console.WriteLine(JsonSerializer.Serialize(CreateRecord(config, result), JsonOptions));
        return 0;
    }

    private static int ReadCommittedPrefix(string path, ExpandedConfig[] expected)
    {
        if (!File.Exists(path)) return 0;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        using var line = new MemoryStream();
        byte[] buffer = new byte[65536];
        long committedBytes = 0;
        int count = 0;
        int n;
        while ((n = stream.Read(buffer)) > 0)
        {
            int offset = 0;
            while (offset < n)
            {
                int newline = Array.IndexOf(buffer, (byte)'\n', offset, n - offset);
                int end = newline < 0 ? n : newline;
                line.Write(buffer, offset, end - offset);
                if (newline < 0) break;
                var row = JsonSerializer.Deserialize<TrialRecord>(line.GetBuffer().AsSpan(0, (int)line.Length), JsonOptions)
                          ?? throw new InvalidDataException($"Null record at byte {committedBytes}.");
                if (count >= expected.Length || row.Id != expected[count].Id || row.Schema != "trial-v1" ||
                    row.Scene != expected[count].Scene || row.Arm != expected[count].Arm || row.Seed != expected[count].Seed ||
                    row.SourceSeed != expected[count].SourceSeed || row.Repetition != expected[count].Repetition || row.Result is null)
                    throw new InvalidDataException($"Unexpected record in committed prefix at byte {committedBytes}.");
                var payload = new TrialPayload(row.Schema, row.Id, row.Repetition, row.SourceSeed, row.Seed, row.Arm, row.Scene, row.Result);
                if (row.Integrity != Hash(JsonSerializer.Serialize(payload, JsonOptions)))
                    throw new InvalidDataException($"Trial record checksum mismatch for '{row.Id}'.");
                committedBytes += line.Length + 1;
                count++;
                line.SetLength(0);
                offset = newline + 1;
            }
        }
        if (line.Length > 0)
        {
            stream.SetLength(committedBytes);
            stream.Flush(flushToDisk: true);
            Console.Error.WriteLine("Recovered incomplete final append; intact committed prefix retained.");
        }
        return count;
    }

    private static IEnumerable<ExpandedConfig> Expand(PilotManifest m)
    {
        foreach (var baseSeed in m.Seeds)
        for (var rep = 0; rep < m.Repetitions; rep++)
        foreach (var photons in m.Grids.Photons)
        foreach (var drift in m.Grids.DriftFwhm)
        foreach (var sep in m.Grids.SeparationFwhm)
        foreach (var hetero in m.Grids.Heterogeneous)
        {
            var seed = SceneSeed(baseSeed, rep);
            var sceneA = new Scenario(photons, drift, sep, hetero, 0, 0);
            yield return Make(rep, baseSeed, seed, photons, drift, sep, hetero, Arm.A, sceneA);
            if (drift == 0)
            {
                foreach (var fraction in m.Grids.ReferenceFraction)
                {
                    var scene = new Scenario(photons, drift, sep, hetero, fraction, 0);
                    yield return Make(rep, baseSeed, seed, photons, drift, sep, hetero, Arm.B, scene);
                    yield return Make(rep, baseSeed, seed, photons, drift, sep, hetero, Arm.C, scene);
                }
            }
            else
            foreach (var fraction in m.Grids.ReferenceFraction)
            foreach (var corr in m.Grids.DriftCorrelation)
            {
                var scene = new Scenario(photons, drift, sep, hetero, fraction, corr);
                yield return Make(rep, baseSeed, seed, photons, drift, sep, hetero, Arm.B, scene);
                yield return Make(rep, baseSeed, seed, photons, drift, sep, hetero, Arm.C, scene);
            }
        }

        static ExpandedConfig Make(int rep, ulong sourceSeed, ulong trialSeed, double photons, double drift,
            double sep, bool hetero, Arm arm, Scenario scene)
        {
            var canonical = string.Join("|", sourceSeed, rep, trialSeed, arm, D(photons), D(drift),
                D(sep), hetero ? "1" : "0", D(scene.ReferenceFraction), D(scene.DriftCorrelation));
            return new ExpandedConfig(Hash(canonical), rep, sourceSeed, trialSeed, arm, scene);
        }
    }

    private static ulong SceneSeed(ulong baseSeed, int repetition)
    {
        var material = $"truth-scene-v1|{baseSeed}|{repetition}";
        return BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    private static string D(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    private static TrialRecord CreateRecord(ExpandedConfig config, TrialResult result)
    {
        var payload = new TrialPayload("trial-v1", config.Id, config.Repetition, config.SourceSeed,
            config.Seed, config.Arm, config.Scene, result);
        return new TrialRecord(payload.Schema, payload.Id, payload.Repetition, payload.SourceSeed, payload.Seed,
            payload.Arm, payload.Scene, payload.Result, Hash(JsonSerializer.Serialize(payload, JsonOptions)));
    }

    private static PilotManifest Normalize(PilotManifest m) => new(m.Version, m.Seeds.Order().ToArray(), m.Repetitions,
        new GridManifest(m.Grids.Photons.Order().ToArray(), m.Grids.DriftFwhm.Order().ToArray(),
            m.Grids.SeparationFwhm.Order().ToArray(), m.Grids.Heterogeneous.Order().ToArray(),
            m.Grids.ReferenceFraction.Order().ToArray(), m.Grids.DriftCorrelation.Order().ToArray()));

    private static void Validate(PilotManifest m)
    {
        if (m.Version != "pilot-v1") throw new InvalidDataException("manifest.version must be 'pilot-v1'.");
        if (m.Repetitions < 1 || m.Seeds.Length < 1 || m.Seeds.Distinct().Count() != m.Seeds.Length)
            throw new InvalidDataException("Require positive repetitions and unique, nonempty seeds.");
        Require(m.Grids.Photons, new[] { 1e3, 1e4, 1e5 }, "photons");
        Require(m.Grids.DriftFwhm, new[] { 0d, .25, 1d }, "driftFwhm");
        Require(m.Grids.SeparationFwhm, new[] { 0d, 1d, 2d }, "separationFwhm");
        Require(m.Grids.Heterogeneous, new[] { false, true }, "heterogeneous");
        Require(m.Grids.ReferenceFraction, new[] { .05, .15 }, "referenceFraction");
        Require(m.Grids.DriftCorrelation, new[] { 0d, .9 }, "driftCorrelation");
    }

    private static void Require<T>(T[] got, T[] expected, string name)
    {
        if (!got.OrderBy(x => x).SequenceEqual(expected.OrderBy(x => x)))
            throw new InvalidDataException($"grids.{name} must exactly match the preregistered P-0001 pilot values.");
    }

    private static async Task AtomicWriteAsync(string path, byte[] bytes)
    {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
            stream.Flush(true);
        }
        File.Move(temp, path, overwrite: true);
    }

    private static Dictionary<string, string> ParseOptions(string[] args, params string[] allowed)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var set = allowed.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var key = args[i];
            if (!set.Contains(key) || i + 1 >= args.Length || key.StartsWith("--", StringComparison.Ordinal) is false)
                throw new ArgumentException($"Invalid option near '{key}'.");
            if (!result.TryAdd(key, args[++i])) throw new ArgumentException($"Duplicate option '{key}'.");
        }
        return result;
    }

    private static string Required(Dictionary<string, string> options, string key) =>
        options.TryGetValue(key, out var value) ? value : throw new ArgumentException($"Missing required option {key}.");

    private static void PrintHelp() => Console.WriteLine("""
Truth.Cli (.NET 10)

  dotnet run --project src/Truth.Cli -- run --manifest protocols/P-0001-DEVELOPMENT.json --out results/P-0001-dev-run-001 --workers 8
  dotnet run --project src/Truth.Cli -- replay --run results/P-0001-dev-run-001 --id <trial-id>

run resumes a run directory only when manifest and Truth.Core binary hashes match.
trials.jsonl is deterministic, ordered within durable 64-row checkpoints; only an incomplete final line is truncated.
performance/ contains wall-clock compute timings and is kept separate from trial records.
""");
}

internal sealed record PilotManifest(string Version, ulong[] Seeds, int Repetitions, GridManifest Grids);
internal sealed record GridManifest(double[] Photons, double[] DriftFwhm, double[] SeparationFwhm,
    bool[] Heterogeneous, double[] ReferenceFraction, double[] DriftCorrelation);
internal sealed record RunLock(string Schema, string ConfigHash, string ModelHash, string ModelFile, string CliHash, PilotManifest Manifest, RuntimeLock Environment);
internal sealed record RuntimeLock(string Command, string Framework, string OperatingSystem, string Architecture, string RuntimeVersion);
internal sealed record ExpandedConfig(string Id, int Repetition, ulong SourceSeed, ulong Seed, Arm Arm, Scenario Scene);
internal sealed record TrialPayload(string Schema, string Id, int Repetition, ulong SourceSeed, ulong Seed, Arm Arm, Scenario Scene, TrialResult Result);
internal sealed record TrialRecord(string Schema, string Id, int Repetition, ulong SourceSeed, ulong Seed, Arm Arm, Scenario Scene, TrialResult Result, string Integrity);
internal sealed record PerformanceRecord(string Schema, DateTimeOffset CreatedUtc, int Trials, long SummedTrialElapsedTicks,
    long RunWallTicks, long StopwatchFrequency, string Runtime, int Workers);
