using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Truth.Core;

namespace Truth.CentroidBaseline;

internal static class Program
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict
    };

    internal static readonly Manifest FrozenManifest = new("P-0005@f5be75d", 10_000, 1, true,
        [0, 0.25, 1], ["A", "B"], 512, 512, 2_000, 78_211);

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                Help();
                return 0;
            }
            return args[0] switch
            {
                "train" => await TrainAsync(Required(Parse(args[1..], "--run"), "--run")),
                "evaluate" => await EvaluateAsync(Required(Parse(args[1..], "--run"), "--run")),
                "audit" => await AuditAsync(Required(Parse(args[1..], "--run"), "--run")),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'. Use 'help'.")
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private static async Task<int> TrainAsync(string runArg)
    {
        var runDirectory = Path.GetFullPath(runArg);
        Directory.CreateDirectory(runDirectory);
        using var guard = new FileStream(Path.Combine(runDirectory, ".baseline.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        if (Directory.EnumerateFiles(runDirectory).Any(p => Path.GetFileName(p) != ".baseline.lock") ||
            Directory.EnumerateDirectories(runDirectory).Any())
            throw new IOException("Training requires a fresh, empty run directory.");

        SelfChecks.Run();
        var (trainingSeeds, evaluationSeeds) = SeedSchedule.CreateAndValidate(FrozenManifest);
        var protocolHash = await HashFileAsync("protocols/P-0005.md");
        var modelHash = await HashFileAsync(typeof(Spectrograph).Assembly.Location);
        var cliHash = await HashFileAsync(Assembly.GetExecutingAssembly().Location);
        var manifestHash = HashBytes(JsonSerializer.SerializeToUtf8Bytes(FrozenManifest, Json));

        var observations = GenerateObservations("train", trainingSeeds);
        VerifyCommonTruth(observations);
        if (observations.Count != FrozenManifest.TrainingDraws * 6)
            throw new InvalidDataException("Training design did not produce all 6 conditions per draw.");

        var trainingBytes = SerializeJsonl(observations);
        var trainingHash = HashBytes(trainingBytes);
        await AtomicWriteAsync(Path.Combine(runDirectory, "training.jsonl"), trainingBytes);
        var coefficients = Statistics.FitAll(observations, FrozenManifest);
        var frozen = new FrozenCoefficients("p0005-frozen-v1", protocolHash, modelHash, manifestHash,
            trainingHash, DateTimeOffset.UtcNow, coefficients);
        var frozenBytes = JsonSerializer.SerializeToUtf8Bytes(frozen, Json);
        var frozenHash = HashBytes(frozenBytes);
        await AtomicWriteAsync(Path.Combine(runDirectory, "frozen-coefficients.json"), frozenBytes);

        var runtime = new RuntimeInfo("dotnet Truth.CentroidBaseline.dll train --run <run-directory>", RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture.ToString(),
            Environment.Version.ToString(), Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "unknown");
        var runLock = new RunLock("p0005-run-v1", protocolHash, modelHash, cliHash, manifestHash,
            trainingHash, frozenHash, null, DateTimeOffset.UtcNow, null, FrozenManifest, runtime);
        await AtomicWriteAsync(Path.Combine(runDirectory, "run.json"), JsonSerializer.SerializeToUtf8Bytes(runLock, Json));

        Console.WriteLine($"trainingRows={observations.Count} coefficientFits={coefficients.Length} seedsDistinct=1024");
        Console.WriteLine($"trainingSha256={trainingHash} frozenCoefficientsSha256={frozenHash}");
        Console.WriteLine($"frozenAtUtc={frozen.FrozenAtUtc:O} evaluationLabelsAccessed=false");
        return 0;
    }

    private static async Task<int> EvaluateAsync(string runArg)
    {
        var runDirectory = Path.GetFullPath(runArg);
        using var guard = new FileStream(Path.Combine(runDirectory, ".baseline.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var runLockPath = Path.Combine(runDirectory, "run.json");
        var runLock = await ReadJsonAsync<RunLock>(runLockPath);
        var lockedManifestHash = HashBytes(JsonSerializer.SerializeToUtf8Bytes(runLock.Manifest, Json));
        var expectedManifestHash = HashBytes(JsonSerializer.SerializeToUtf8Bytes(FrozenManifest, Json));
        if (runLock.Schema != "p0005-run-v1" || runLock.ManifestHash != lockedManifestHash ||
            runLock.ManifestHash != expectedManifestHash)
            throw new InvalidDataException("Unsupported run lock or frozen manifest mismatch.");
        var currentProtocolHash = await HashFileAsync("protocols/P-0005.md");
        var currentModelHash = await HashFileAsync(typeof(Spectrograph).Assembly.Location);
        var currentCliHash = await HashFileAsync(Assembly.GetExecutingAssembly().Location);
        if (runLock.ProtocolHash != currentProtocolHash || runLock.ModelHash != currentModelHash || runLock.CliHash != currentCliHash)
            throw new InvalidDataException("Protocol, model or CLI binary differs from the training freeze.");
        if (File.Exists(Path.Combine(runDirectory, "evaluation.json")))
            throw new IOException("Evaluation output already exists; refusing to overwrite the frozen run.");

        var trainingPath = Path.Combine(runDirectory, "training.jsonl");
        var frozenPath = Path.Combine(runDirectory, "frozen-coefficients.json");
        if (await HashFileAsync(trainingPath) != runLock.TrainingDataHash)
            throw new InvalidDataException("Training data hash does not match the run lock.");
        var frozenBytes = await File.ReadAllBytesAsync(frozenPath);
        if (HashBytes(frozenBytes) != runLock.FrozenCoefficientsHash)
            throw new InvalidDataException("Frozen coefficients file hash does not match the run lock.");
        var frozen = JsonSerializer.Deserialize<FrozenCoefficients>(frozenBytes, Json)
            ?? throw new InvalidDataException("Invalid frozen coefficients.");
        if (frozen.Schema != "p0005-frozen-v1" || frozen.ProtocolHash != runLock.ProtocolHash ||
            frozen.ModelHash != runLock.ModelHash || frozen.ManifestHash != runLock.ManifestHash ||
            frozen.TrainingDataHash != runLock.TrainingDataHash)
            throw new InvalidDataException("Frozen coefficient provenance mismatch.");

        // This timestamp marks the first point at which this process may generate or read evaluation labels.
        var evaluationStarted = DateTimeOffset.UtcNow;
        if (evaluationStarted <= frozen.FrozenAtUtc)
            throw new InvalidDataException("Evaluation must begin strictly after coefficients were frozen.");
        var seeds = SeedSchedule.EvaluationSeeds(FrozenManifest);
        var rows = GenerateEvaluationRows(seeds, frozen.Coefficients);
        VerifyCommonTruth(rows.Select(x => new Observation("observation-v1", "evaluation", x.DrawIndex, x.Seed,
            x.Arm, x.DriftFwhm, x.TrueShiftFwhm, x.MeasuredCentroidFwhm, x.CentroidStatus, x.Failure, x.CoreResult)).ToList());

        var metrics = Statistics.ConditionMetrics(rows, FrozenManifest);
        var contrasts = Statistics.PairedContrasts(rows, FrozenManifest);
        var report = new EvaluationReport("p0005-evaluation-v1", "synthetic-development-evaluation", false,
            "Held-out-from-training deterministic synthetic seeds; not final P-0001 holdout or measurement.",
            runLock.ProtocolHash, runLock.ModelHash, runLock.CliHash, runLock.ManifestHash,
            runLock.TrainingDataHash, runLock.FrozenCoefficientsHash, frozen.FrozenAtUtc, evaluationStarted,
            (await ReadJsonlAsync<Observation>(trainingPath)).ToArray(), rows.ToArray(), frozen.Coefficients,
            metrics, contrasts,
            "Paired percentile intervals from 2000 whole matched evaluation pairs with Random(78211) freshly initialized per contrast; no multiplicity adjustment.",
            "For each arm/drift, compare uncalibrated x, fixed zero prediction, and frozen OLS intercept+slope*x; compare A minus B RMSE for raw and calibrated predictions.");
        await AtomicWriteAsync(Path.Combine(runDirectory, "evaluation.json"), JsonSerializer.SerializeToUtf8Bytes(report, new JsonSerializerOptions(Json) { WriteIndented = true }));

        runLock = runLock with { EvaluationReportHash = await HashFileAsync(Path.Combine(runDirectory, "evaluation.json")), EvaluationStartedUtc = evaluationStarted };
        await AtomicWriteAsync(runLockPath, JsonSerializer.SerializeToUtf8Bytes(runLock, Json));
        Console.WriteLine($"evaluationRows={rows.Count} conditionMetrics={metrics.Length} pairedContrasts={contrasts.Length}");
        Console.WriteLine($"evaluationStartedAtUtc={evaluationStarted:O} frozenAtUtc={frozen.FrozenAtUtc:O}");
        Console.WriteLine($"evaluationSha256={runLock.EvaluationReportHash}");
        return 0;
    }

    private static async Task<int> AuditAsync(string runArg)
    {
        var runDirectory = Path.GetFullPath(runArg);
        var report = await ReadJsonAsync<EvaluationReport>(Path.Combine(runDirectory, "evaluation.json"));
        var runLock = await ReadJsonAsync<RunLock>(Path.Combine(runDirectory, "run.json"));
        var training = await ReadJsonlAsync<Observation>(Path.Combine(runDirectory, "training.jsonl"));
        var frozen = await ReadJsonAsync<FrozenCoefficients>(Path.Combine(runDirectory, "frozen-coefficients.json"));
        var trainingHash = await HashFileAsync(Path.Combine(runDirectory, "training.jsonl"));
        var frozenHash = await HashFileAsync(Path.Combine(runDirectory, "frozen-coefficients.json"));
        var evaluationHash = await HashFileAsync(Path.Combine(runDirectory, "evaluation.json"));
        var protocolHash = await HashFileAsync("protocols/P-0005.md");
        var manifestHash = HashBytes(JsonSerializer.SerializeToUtf8Bytes(runLock.Manifest, Json));
        var expectedManifestHash = HashBytes(JsonSerializer.SerializeToUtf8Bytes(FrozenManifest, Json));
        if (runLock.TrainingDataHash != trainingHash || runLock.FrozenCoefficientsHash != frozenHash ||
            runLock.EvaluationReportHash != evaluationHash || runLock.ProtocolHash != protocolHash ||
            runLock.ModelHash != report.ModelHash || runLock.ModelHash != frozen.ModelHash ||
            runLock.CliHash != report.CliHash || runLock.ManifestHash != manifestHash ||
            runLock.ManifestHash != expectedManifestHash)
            throw new InvalidDataException("One or more run artifacts differ from their committed hashes.");
        var checks = IndependentAudit.Run(report, runLock, frozen, training);
        var audit = new AuditReport("p0005-audit-v1", checks.All(x => x.Passed) ? "passed" : "failed",
            training.Count, report.EvaluationRows.Length, checks);
        Console.WriteLine(JsonSerializer.Serialize(audit, new JsonSerializerOptions(Json) { WriteIndented = true }));
        return checks.All(x => x.Passed) ? 0 : 1;
    }

    private static List<Observation> GenerateObservations(string split, ulong[] seeds)
    {
        var rows = new List<Observation>(seeds.Length * 6);
        for (var index = 0; index < seeds.Length; index++)
        foreach (var drift in FrozenManifest.DriftFwhm)
        foreach (var arm in FrozenManifest.Arms)
        {
            var scenario = CreateScenario(arm, drift);
            var result = Spectrograph.Run(scenario, arm == "A" ? Arm.A : Arm.B, seeds[index]);
            var diagnostics = result.Diagnostics;
            rows.Add(new Observation("p0005-observation-v1", split, index, seeds[index], arm, drift,
                diagnostics?.TrueCentroidFwhm, diagnostics?.EstimatedCentroidFwhm,
                result.CentroidStatus ?? (diagnostics?.EstimatedCentroidFwhm is null ? "missing" : "valid"),
                result.Failure, result));
        }
        return rows;
    }

    private static List<EvaluationRow> GenerateEvaluationRows(ulong[] seeds, Coefficient[] coefficients)
    {
        var fitMap = coefficients.ToDictionary(c => (c.Arm, c.DriftFwhm));
        var rows = new List<EvaluationRow>(seeds.Length * 6);
        for (var index = 0; index < seeds.Length; index++)
        foreach (var drift in FrozenManifest.DriftFwhm)
        foreach (var arm in FrozenManifest.Arms)
        {
            var scenario = CreateScenario(arm, drift);
            // The core returns both estimate and truth diagnostics. Coefficients were loaded and hash-checked above.
            var result = Spectrograph.Run(scenario, arm == "A" ? Arm.A : Arm.B, seeds[index]);
            var trueShift = result.Diagnostics?.TrueCentroidFwhm;
            var measurement = result.Diagnostics?.EstimatedCentroidFwhm;
            fitMap.TryGetValue((arm, drift), out var fit);
            rows.Add(new EvaluationRow("p0005-evaluation-row-v1", index, seeds[index], arm, drift,
                trueShift, measurement, result.CentroidStatus, result.Failure, result,
                Statistics.Predict(trueShift, measurement, fit)));
        }
        return rows;
    }

    private static Scenario CreateScenario(string arm, double drift) => new(
        FrozenManifest.Photons, drift, FrozenManifest.SeparationFwhm, FrozenManifest.Heterogeneous,
        arm == "A" ? 0 : 0.05, arm == "A" || drift == 0 ? 0 : 0.9);

    private static void VerifyCommonTruth(List<Observation> rows)
    {
        foreach (var group in rows.GroupBy(x => x.DrawIndex))
        {
            var truth = group.Select(x => x.TrueShiftFwhm).Distinct().ToArray();
            if (truth.Length != 1) throw new InvalidDataException($"Truth differs across conditions for draw {group.Key}.");
        }
    }

    private static byte[] SerializeJsonl<T>(IEnumerable<T> rows)
    {
        var builder = new StringBuilder();
        foreach (var row in rows) builder.Append(JsonSerializer.Serialize(row, Json)).Append('\n');
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static async Task<List<T>> ReadJsonlAsync<T>(string path)
    {
        var rows = new List<T>();
        using var reader = new StreamReader(OpenArtifact(path));
        while (await reader.ReadLineAsync() is { } line)
            rows.Add(JsonSerializer.Deserialize<T>(line, Json) ?? throw new InvalidDataException("Null JSONL row."));
        return rows;
    }

    internal static async Task<T> ReadJsonAsync<T>(string path)
    {
        await using var stream = OpenArtifact(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, Json) ?? throw new InvalidDataException($"Invalid JSON: {path}");
    }

    static Stream OpenArtifact(string path) => !File.Exists(path) && File.Exists(path + ".gz")
        ? new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress)
        : File.OpenRead(path);

    internal static async Task<string> HashFileAsync(string path)
    {
        await using var stream = OpenArtifact(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream));
    }
    internal static string HashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static async Task AtomicWriteAsync(string path, byte[] bytes)
    {
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
        {
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    private static Dictionary<string, string> Parse(string[] args, string expectedOption)
    {
        if (args.Length != 2 || args[0] != expectedOption || string.IsNullOrWhiteSpace(args[1]))
            throw new ArgumentException($"Expected {expectedOption} <path>.");
        return new Dictionary<string, string> { [expectedOption] = args[1] };
    }

    private static string Required(Dictionary<string, string> options, string key) =>
        options.TryGetValue(key, out var value) ? value : throw new ArgumentException($"Missing option {key}.");

    private static void Help() => Console.WriteLine("""
Truth.CentroidBaseline — P-0005 synthetic calibration study (.NET 10)

  dotnet run --project analysis/Truth.CentroidBaseline -- train --run results/P-0005-development-001
  dotnet run --project analysis/Truth.CentroidBaseline -- evaluate --run results/P-0005-development-001
  dotnet run --project analysis/Truth.CentroidBaseline -- audit --run results/P-0005-development-001

Run train first. It writes training.jsonl and frozen-coefficients.json before
evaluation generation is enabled. Evaluate verifies the run/model/protocol/CLI
hashes and frozen artifact before obtaining any evaluation outcome. Audit is a
separate calculation of OLS, prediction errors, condition RMSEs and paired bootstrap.
All outputs are synthetic development results; no final P-0001 holdout is used.
""");
}

internal static class SeedSchedule
{
    public static (ulong[] Training, ulong[] Evaluation) CreateAndValidate(Manifest manifest)
    {
        var training = Make("train", manifest.TrainingDraws);
        var evaluation = EvaluationSeeds(manifest);
        var all = training.Concat(evaluation).ToArray();
        if (training.Distinct().Count() != manifest.TrainingDraws ||
            evaluation.Distinct().Count() != manifest.EvaluationDraws ||
            all.Distinct().Count() != manifest.TrainingDraws + manifest.EvaluationDraws)
            throw new InvalidDataException("P-0005 training/evaluation seeds must be unique and disjoint.");
        return (training, evaluation);
    }

    public static ulong[] EvaluationSeeds(Manifest manifest) => Make("development-eval", manifest.EvaluationDraws);

    private static ulong[] Make(string split, int count) => Enumerable.Range(0, count)
        .Select(i =>
        {
            var material = Encoding.UTF8.GetBytes($"P-0005|{split}|{i.ToString(CultureInfo.InvariantCulture)}");
            return BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(material));
        }).ToArray();
}

internal static class SelfChecks
{
    public static void Run()
    {
        var oracle = Statistics.FitOls([0, 1, 2], [2, 5, 8], 3, 3, "A", 0);
        if (oracle.Status != "available" || Math.Abs(oracle.Intercept!.Value - 2) > 1e-14 ||
            Math.Abs(oracle.Slope!.Value - 3) > 1e-14)
            throw new InvalidOperationException("OLS affine hand-oracle failed.");
        var zeroVariance = Statistics.FitOls([4, 4, 4], [1, 2, 3], 3, 3, "A", 0);
        if (zeroVariance.Status != "unavailable" || zeroVariance.Intercept is not null || zeroVariance.Slope is not null)
            throw new InvalidOperationException("OLS zero-training-variance check failed.");
    }
}
