using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Truth.PilotReport;

record Scene(double Photons, double DriftFwhm, double SeparationFwhm, bool Heterogeneous,
    double ReferenceFraction, double DriftCorrelation);
record Result(double? CentroidErrorFwhm, double? IntegratedRatioErrorDex,
    double? SpatialContrastErrorDex, double DetectedSciencePhotons, string? Failure,
    string? CentroidStatus, string? IntegratedRatioStatus, string? SpatialContrastStatus);
record Trial(string Schema, string Id, int Repetition, ulong SourceSeed, ulong Seed, string Arm, Scene Scene, Result Result);
record Endpoint(string Name, Func<Result, double?> Read, Func<Result, string?> Status);
record Grid(double[] Photons, double[] DriftFwhm, double[] SeparationFwhm, bool[] Heterogeneous,
    double[] ReferenceFraction, double[] DriftCorrelation);
record Manifest(string Version, ulong[] Seeds, int Repetitions, Grid Grids);
record RunMetadata(string Schema, string ConfigHash, string ModelHash, Manifest Manifest);

static class Program
{
    const int BootstrapCount = 1000;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };
    static readonly Endpoint[] Endpoints =
    [
        new("centroid_fwhm", r => r.CentroidErrorFwhm, r => r.CentroidStatus),
        new("integrated_o3n2_dex", r => r.IntegratedRatioErrorDex, r => r.IntegratedRatioStatus),
        new("spatial_contrast_dex", r => r.SpatialContrastErrorDex, r => r.SpatialContrastStatus)
    ];

    static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: Truth.PilotReport <trials.jsonl> <new report directory>");
            return 2;
        }
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string destination = Path.GetFullPath(args[1]);
        if (Directory.Exists(destination))
            throw new IOException("Report directory already exists: " + destination);

        string inputPath = Path.GetFullPath(args[0]);
        var metadataPath = Path.Combine(Path.GetDirectoryName(inputPath)!, "run.json");
        var run = JsonSerializer.Deserialize<RunMetadata>(File.ReadAllText(metadataPath), Json)
                  ?? throw new InvalidDataException("Missing run lock");
        if (run.Schema != "truth-run-v1" || run.Manifest.Version != "pilot-v1")
            throw new InvalidDataException("Unsupported run lock");
        if (Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(run.Manifest, Json))) != run.ConfigHash)
            throw new InvalidDataException("Run manifest differs from its stored configuration hash");
        var records = File.ReadLines(inputPath).Select(ReadTrial).ToArray();
        if (records.Length == 0 || records.Any(t => t.Schema != "trial-v1" || t.Arm is not ("A" or "B" or "C")))
            throw new InvalidDataException("Invalid or empty trial input");
        if (records.Select(t => t.Id).Distinct().Count() != records.Length)
            throw new InvalidDataException("Duplicate trial identifiers");
        var groups = records.GroupBy(t => (t.Arm, t.Scene)).ToDictionary(g => g.Key, g => g.ToArray());
        var expectedGroups = ExpectedGroups(run.Manifest.Grids).ToHashSet();
        if (!expectedGroups.SetEquals(groups.Keys))
            throw new InvalidDataException("Observed configurations do not cover the locked run manifest");
        var expectedDraws = run.Manifest.Seeds.SelectMany(s =>
            Enumerable.Range(0, run.Manifest.Repetitions).Select(i => (s, i))).ToHashSet();
        var expectedPerGroup = expectedDraws.Count;
        if (groups.Values.Any(g => g.Length != expectedPerGroup ||
            !expectedDraws.SetEquals(g.Select(t => (t.SourceSeed, t.Repetition)))))
            throw new InvalidDataException("Incomplete replication or duplicate scene draws");

        var byCondition = new StringBuilder("arm,photons,drift_fwhm,separation_fwhm,heterogeneous,reference_fraction,drift_correlation,endpoint,attempted,valid,flagged,mean_error,rmse,mean_detected_science_photons\n");
        var paired = new StringBuilder("comparison,photons,drift_fwhm,separation_fwhm,heterogeneous,reference_fraction,drift_correlation,endpoint,attempted,valid_pairs,rmse_base,rmse_compared,rmse_base_minus_compared,bootstrap_low,bootstrap_high\n");
        var statuses = new StringBuilder("arm,photons,drift_fwhm,separation_fwhm,heterogeneous,reference_fraction,drift_correlation,endpoint,status,count\n");
        foreach (var ((arm, scene), rows) in groups.OrderBy(g => g.Key.Arm, StringComparer.Ordinal)
                     .ThenBy(g => SceneColumns(g.Key.Scene), StringComparer.Ordinal))
        {
            var columns = SceneColumns(scene);
            foreach (var endpoint in Endpoints)
            {
                var valid = rows.Select(t => endpoint.Read(t.Result)).OfType<double>().ToArray();
                var reportedStatuses = rows.Select(t => t.Result.Failure ?? endpoint.Status(t.Result) ??
                    (endpoint.Read(t.Result).HasValue ? "valid" : "missing without a reported reason"));
                foreach (var status in reportedStatuses.GroupBy(s => s).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    var reason = status.Key.Replace("\"", "\"\"");
                    statuses.AppendLine($"{arm},{columns},{endpoint.Name},\"{reason}\",{status.Count()}");
                }
                double? mean = valid.Length == 0 ? null : valid.Average();
                var flagged = rows.Count(t => t.Result.Failure != null);
                byCondition.AppendLine($"{arm},{columns},{endpoint.Name},{rows.Length},{valid.Length},{flagged},{Format(mean)},{Format(Rms(valid))},{Format(rows.Average(t => t.Result.DetectedSciencePhotons))}");
            }
            if (arm == "A") continue;
            var baseline = arm == "B" ? ("A", scene with { ReferenceFraction = 0, DriftCorrelation = 0 }) : ("B", scene);
            if (!groups.TryGetValue(baseline, out var references))
                throw new InvalidDataException("Missing comparator for " + arm + " " + columns);
            var draws = references.ToDictionary(t => (t.Seed, t.Repetition));
            foreach (var endpoint in Endpoints.Take(2))
            {
                var pairs = new List<(double Base, double Compared)>();
                foreach (var t in rows.OrderBy(t => t.Seed).ThenBy(t => t.Repetition))
                {
                    if (!draws.TryGetValue((t.Seed, t.Repetition), out var reference))
                        throw new InvalidDataException("Mismatched paired seed or repetition for " + t.Id);
                    if (endpoint.Read(reference.Result) is double a && endpoint.Read(t.Result) is double b)
                        pairs.Add((a, b));
                }
                double? aRms = Rms(pairs.Select(p => p.Base).ToArray());
                double? bRms = Rms(pairs.Select(p => p.Compared).ToArray());
                var (low, high) = Interval(pairs);
                paired.AppendLine($"{arm}_vs_{baseline.Item1},{columns},{endpoint.Name},{rows.Length},{pairs.Count},{Format(aRms)},{Format(bRms)},{Format(aRms - bRms)},{Format(low)},{Format(high)}");
            }
        }
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "by-condition.csv"), byCondition.ToString().ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(destination, "paired.csv"), paired.ToString().ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(destination, "status-counts.csv"), statuses.ToString().ReplaceLineEndings("\n"));
        using var input = File.OpenRead(args[0]);
        var summary = new
        {
            phase = "development", records = records.Length, conditions = groups.Count, repeatsPerCondition = expectedPerGroup,
            inputSha256 = Convert.ToHexStringLower(SHA256.HashData(input)), run.ConfigHash, run.ModelHash,
            bootstrapDraws = BootstrapCount, bootstrapSeed = 26317,
            uncertainty = "Exploratory paired percentile interval per condition on finite endpoint pairs; no multiple-testing adjustment.",
            flaggedTrials = records.Count(t => t.Result.Failure != null)
        };
        var metadata = JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(destination, "summary.json"), metadata + "\n");
        Console.WriteLine(metadata);
        return 0;
    }

    static Trial ReadTrial(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        using var payload = new MemoryStream();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject();
            foreach (var name in new[] { "schema", "id", "repetition", "sourceSeed", "seed", "arm", "scene", "result" })
            {
                writer.WritePropertyName(name);
                root.GetProperty(name).WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        if (Convert.ToHexStringLower(SHA256.HashData(payload.GetBuffer().AsSpan(0, (int)payload.Length))) != root.GetProperty("integrity").GetString())
            throw new InvalidDataException("Trial payload checksum mismatch for " + root.GetProperty("id").GetString());
        return root.Deserialize<Trial>(Json) ?? throw new InvalidDataException("Null trial");
    }

    static IEnumerable<(string, Scene)> ExpectedGroups(Grid grid)
    {
        foreach (double photons in grid.Photons)
        foreach (double drift in grid.DriftFwhm)
        foreach (double separation in grid.SeparationFwhm)
        foreach (bool heterogeneous in grid.Heterogeneous)
        {
            var scene = new Scene(photons, drift, separation, heterogeneous, 0, 0);
            yield return ("A", scene);
            foreach (double f in grid.ReferenceFraction)
            foreach (double rho in drift == 0 ? new double[] { 0 } : grid.DriftCorrelation)
            {
                var referenceScene = scene with { ReferenceFraction = f, DriftCorrelation = rho };
                yield return ("B", referenceScene);
                yield return ("C", referenceScene);
            }
        }
    }

    static string SceneColumns(Scene s) => $"{s.Photons:R},{s.DriftFwhm:R},{s.SeparationFwhm:R},{s.Heterogeneous.ToString().ToLowerInvariant()},{s.ReferenceFraction:R},{s.DriftCorrelation:R}";
    static string Format(double? v) => v?.ToString("R", CultureInfo.InvariantCulture) ?? "";
    static double? Rms(double[] errors) => errors.Length == 0 ? null : Math.Sqrt(errors.Average(x => x * x));

    static (double?, double?) Interval(List<(double Base, double Compared)> pairs)
    {
        if (pairs.Count < 2) return (null, null);
        var rng = new Random(26317);
        var differences = new double[BootstrapCount];
        for (int draw = 0; draw < BootstrapCount; draw++)
        {
            double baseSum = 0, comparedSum = 0;
            for (int j = 0; j < pairs.Count; j++)
            {
                var (a, b) = pairs[rng.Next(pairs.Count)];
                baseSum += a * a;
                comparedSum += b * b;
            }
            differences[draw] = Math.Sqrt(baseSum / pairs.Count) - Math.Sqrt(comparedSum / pairs.Count);
        }
        Array.Sort(differences);
        return (Quantile(differences, 0.025), Quantile(differences, 0.975));
    }

    static double Quantile(double[] sorted, double p)
    {
        double i = (sorted.Length - 1) * p;
        int j = (int)i;
        return sorted[j] + (i - j) * (sorted[j + 1] - sorted[j]);
    }
}
