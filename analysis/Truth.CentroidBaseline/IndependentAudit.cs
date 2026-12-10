using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Truth.CentroidBaseline;

/// <summary>Separate post-run reconstruction; does not call Statistics.FitOls or its summary routines.</summary>
internal static class IndependentAudit
{
    private static readonly string[] Arms = ["A", "B"];
    private static readonly double[] Drifts = [0, 0.25, 1];
    private static readonly string[] Predictors = ["uncalibrated", "no-information-zero", "affine-calibrated"];

    public static AuditCheck[] Run(EvaluationReport report, RunLock runLock, FrozenCoefficients frozen,
        IReadOnlyCollection<Observation> training)
    {
        var checks = new List<AuditCheck>();
        void Check(string name, bool ok, string detail)
        {
            checks.Add(new AuditCheck(name, ok, detail));
            if (!ok) throw new InvalidDataException($"Independent audit failed '{name}': {detail}");
        }

        Check("schema-and-evidence", report.Schema == "p0005-evaluation-v1" && !report.PhysicalData &&
            report.EvidenceClass == "synthetic-development-evaluation", "synthetic evaluation schema is explicit");
        Check("freeze-before-evaluation", report.CoefficientsFrozenAtUtc == frozen.FrozenAtUtc &&
            report.EvaluationStartedAtUtc > report.CoefficientsFrozenAtUtc &&
            runLock.EvaluationStartedUtc == report.EvaluationStartedAtUtc,
            "frozen coefficient timestamp strictly precedes first evaluation-label access");
        Check("provenance-lock", runLock.Schema == "p0005-run-v1" && report.ProtocolHash == runLock.ProtocolHash &&
            report.ModelHash == runLock.ModelHash && report.CliHash == runLock.CliHash &&
            report.ManifestHash == runLock.ManifestHash && report.TrainingDataHash == runLock.TrainingDataHash &&
            report.FrozenCoefficientsHash == runLock.FrozenCoefficientsHash &&
            frozen.ProtocolHash == runLock.ProtocolHash && frozen.ModelHash == runLock.ModelHash &&
            frozen.ManifestHash == runLock.ManifestHash && frozen.TrainingDataHash == runLock.TrainingDataHash &&
            runLock.ManifestHash == Program.HashBytes(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Program.FrozenManifest, Program.Json)) &&
            report.FrozenCoefficients.SequenceEqual(frozen.Coefficients), "run, protocol, model, CLI and frozen-coefficient provenance agree");

        var expectedTrainSeeds = Seeds("train", 512);
        var expectedEvalSeeds = Seeds("development-eval", 512);
        Check("seed-separation", expectedTrainSeeds.Distinct().Count() == 512 && expectedEvalSeeds.Distinct().Count() == 512 &&
            !expectedTrainSeeds.Intersect(expectedEvalSeeds).Any(), "512 unique train and 512 unique disjoint evaluation seeds");
        Check("row-completeness", training.Count == 3072 && report.EvaluationRows.Length == 3072 &&
            Covers(training.Select(x => (x.Split, x.DrawIndex, x.Seed, x.Arm, x.DriftFwhm)), "train", expectedTrainSeeds) &&
            Covers(report.EvaluationRows.Select(x => ("evaluation", x.DrawIndex, x.Seed, x.Arm, x.DriftFwhm)), "evaluation", expectedEvalSeeds),
            "all 6 arm/drift rows retained for every split draw");

        Check("shared-training-truth", SharedTruth(training.Select(x => (x.DrawIndex, x.TrueShiftFwhm))),
            "same true centroid across all arms and drift conditions per training draw");
        Check("shared-evaluation-truth", SharedTruth(report.EvaluationRows.Select(x => (x.DrawIndex, x.TrueShiftFwhm))),
            "same true centroid across all arms and drift conditions per evaluation draw");

        var rebuiltCoefficients = Refit(training);
        Check("coefficient-reproduction", rebuiltCoefficients.Length == frozen.Coefficients.Length &&
            rebuiltCoefficients.Zip(frozen.Coefficients).All(pair => SameCoefficient(pair.First, pair.Second)),
            "independent sums reproduce all six arm/drift OLS fits and denominators");

        Check("prediction-reproduction", report.EvaluationRows.All(row => RecomputePredictions(row,
                frozen.Coefficients.Single(c => c.Arm == row.Arm && c.DriftFwhm == row.DriftFwhm))),
            "each stored predictor estimate and residual recomputed from x, frozen coefficients and the evaluation label");

        var expectedMetrics = RecomputeMetrics(report.EvaluationRows);
        Check("condition-metrics", expectedMetrics.Length == report.ConditionMetrics.Length &&
            expectedMetrics.Zip(report.ConditionMetrics).All(pair => SameMetric(pair.First, pair.Second)),
            "all condition-level denominators, missing reasons, means and RMSEs independently recomputed");
        var expectedPairs = RecomputeContrasts(report.EvaluationRows);
        Check("paired-contrasts", expectedPairs.Length == report.PairedContrasts.Length &&
            expectedPairs.Zip(report.PairedContrasts).All(pair => SameContrast(pair.First, pair.Second)),
            "A-minus-B valid-pair RMSEs and 2,000-draw paired intervals independently recomputed");
        return checks.ToArray();
    }

    private static bool Covers(IEnumerable<(string Split, int Index, ulong Seed, string Arm, double Drift)> rows,
        string split, ulong[] seeds)
    {
        var values = rows.ToArray();
        var expected = new HashSet<(int, string, double)>();
        for (int i = 0; i < seeds.Length; i++)
        foreach (var arm in Arms)
        foreach (var drift in Drifts) expected.Add((i, arm, drift));
        var actual = values.Select(x => (x.Index, x.Arm, x.Drift)).ToHashSet();
        return values.Length == expected.Count && values.All(x => x.Split == split && x.Index >= 0 && x.Index < seeds.Length &&
            x.Seed == seeds[x.Index]) && actual.SetEquals(expected);
    }

    private static bool SharedTruth(IEnumerable<(int Index, double? Truth)> rows)
    {
        foreach (var group in rows.GroupBy(x => x.Index))
        {
            var truths = group.Select(x => x.Truth).Distinct().ToArray();
            if (truths.Length != 1 || truths[0] is not double truth || !double.IsFinite(truth)) return false;
        }
        return true;
    }

    private static ulong[] Seeds(string split, int count) => Enumerable.Range(0, count).Select(i =>
    {
        var bytes = Encoding.UTF8.GetBytes($"P-0005|{split}|{i.ToString(CultureInfo.InvariantCulture)}");
        return BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(bytes));
    }).ToArray();

    private static Coefficient[] Refit(IEnumerable<Observation> rows)
    {
        var fits = new List<Coefficient>();
        foreach (var drift in Drifts)
        foreach (var arm in Arms)
        {
            var group = rows.Where(x => x.DriftFwhm == drift && x.Arm == arm).ToArray();
            var pairs = group.Where(x => IsFinite(x.MeasuredCentroidFwhm) && IsFinite(x.TrueShiftFwhm)).ToArray();
            int n = pairs.Length;
            if (n < 2)
            {
                fits.Add(new(arm, drift, group.Length, n, null, null, "unavailable", "Fewer than two finite training pairs."));
                continue;
            }
            double sumX = 0, sumY = 0, sumXX = 0, sumXY = 0;
            foreach (var item in pairs)
            {
                var x = item.MeasuredCentroidFwhm!.Value;
                var y = item.TrueShiftFwhm!.Value;
                sumX += x; sumY += y; sumXX += x * x; sumXY += x * y;
            }
            var denominator = sumXX - sumX * sumX / n;
            if (!(denominator > 0) || !double.IsFinite(denominator))
            {
                fits.Add(new(arm, drift, group.Length, n, null, null, "unavailable", "Training measurement variance is zero or non-finite."));
                continue;
            }
            var slope = (sumXY - sumX * sumY / n) / denominator;
            var intercept = (sumY - slope * sumX) / n;
            fits.Add(new(arm, drift, group.Length, n, intercept, slope, "available", null));
        }
        return fits.ToArray();
    }

    private static bool RecomputePredictions(EvaluationRow row, Coefficient coefficient)
    {
        if (row.TrueShiftFwhm is not double truth || !double.IsFinite(truth)) return false;
        var predictions = row.Predictions.ToDictionary(x => x.Name);
        if (predictions.Count != 3 || !Predictors.All(predictions.ContainsKey)) return false;
        var raw = row.MeasuredCentroidFwhm;
        if (!SameNullable(predictions["uncalibrated"].EstimateFwhm, raw) ||
            !SameNullable(predictions["uncalibrated"].ResidualFwhm, raw - truth) ||
            !SameNullable(predictions["no-information-zero"].EstimateFwhm, 0) ||
            !SameNullable(predictions["no-information-zero"].ResidualFwhm, -truth)) return false;
        double? calibrated = coefficient.Status == "available" && raw is double x
            ? coefficient.Intercept + coefficient.Slope * x : null;
        return SameNullable(predictions["affine-calibrated"].EstimateFwhm, calibrated) &&
            SameNullable(predictions["affine-calibrated"].ResidualFwhm, calibrated - truth);
    }

    private static ConditionMetric[] RecomputeMetrics(EvaluationRow[] rows)
    {
        var output = new List<ConditionMetric>();
        foreach (var arm in Arms)
        foreach (var drift in Drifts)
        foreach (var predictor in Predictors)
        {
            var group = rows.Where(x => x.Arm == arm && x.DriftFwhm == drift).ToArray();
            var points = group.SelectMany(x => x.Predictions).Where(x => x.Name == predictor).ToArray();
            var errors = points.Where(x => IsFinite(x.ResidualFwhm)).Select(x => x.ResidualFwhm!.Value).ToArray();
            var reasons = points.Where(x => x.ResidualFwhm is null)
                .GroupBy(x => x.Status ?? "missing without a reported reason", StringComparer.Ordinal)
                .OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new MissingStatus(x.Key, x.Count())).ToArray();
            output.Add(new(arm, drift, predictor, group.Length, errors.Length, group.Length - errors.Length,
                errors.Length == 0 ? null : errors.Average(), Rms(errors), reasons));
        }
        return output.ToArray();
    }

    private static PairedContrast[] RecomputeContrasts(EvaluationRow[] rows)
    {
        var output = new List<PairedContrast>();
        foreach (var drift in Drifts)
        foreach (var predictor in new[] { "uncalibrated", "affine-calibrated" })
        {
            var aRows = rows.Where(x => x.DriftFwhm == drift && x.Arm == "A").ToDictionary(x => x.DrawIndex);
            var bRows = rows.Where(x => x.DriftFwhm == drift && x.Arm == "B").ToDictionary(x => x.DrawIndex);
            var pairs = new List<(double A, double B)>();
            foreach (var key in aRows.Keys.Order())
            {
                var a = aRows[key]; var b = bRows[key];
                if (a.Seed != b.Seed || a.TrueShiftFwhm != b.TrueShiftFwhm) throw new InvalidDataException("A/B evaluation pair is not common-scene matched.");
                var ae = a.Predictions.Single(x => x.Name == predictor).ResidualFwhm;
                var be = b.Predictions.Single(x => x.Name == predictor).ResidualFwhm;
                if (IsFinite(ae) && IsFinite(be)) pairs.Add((ae!.Value, be!.Value));
            }
            var rmseA = Rms(pairs.Select(x => x.A).ToArray());
            var rmseB = Rms(pairs.Select(x => x.B).ToArray());
            var interval = Bootstrap(pairs, 2_000, 78_211);
            output.Add(new(drift, predictor, 512, pairs.Count, rmseA, rmseB,
                rmseA is double x && rmseB is double y ? x - y : null,
                interval.Low, interval.High, 2_000, 78_211));
        }
        return output.ToArray();
    }

    private static (double? Low, double? High) Bootstrap(List<(double A, double B)> pairs, int draws, int seed)
    {
        if (pairs.Count < 2) return (null, null);
        var random = new Random(seed);
        var values = new double[draws];
        for (int draw = 0; draw < draws; draw++)
        {
            var squaresA = new double[pairs.Count];
            var squaresB = new double[pairs.Count];
            for (int i = 0; i < pairs.Count; i++)
            {
                var chosen = pairs[random.Next(pairs.Count)];
                squaresA[i] = chosen.A * chosen.A;
                squaresB[i] = chosen.B * chosen.B;
            }
            values[draw] = Math.Sqrt(squaresA.Average()) - Math.Sqrt(squaresB.Average());
        }
        Array.Sort(values);
        return (Quantile(values, 0.025), Quantile(values, 0.975));
    }

    private static bool SameCoefficient(Coefficient a, Coefficient b) => a.Arm == b.Arm && a.DriftFwhm == b.DriftFwhm &&
        a.AttemptedPairs == b.AttemptedPairs && a.ValidTrainingPairs == b.ValidTrainingPairs && a.Status == b.Status &&
        a.Reason == b.Reason && SameNullable(a.Intercept, b.Intercept, 1e-11) && SameNullable(a.Slope, b.Slope, 1e-11);

    private static bool SameMetric(ConditionMetric a, ConditionMetric b) => a.Arm == b.Arm && a.DriftFwhm == b.DriftFwhm &&
        a.Predictor == b.Predictor && a.Attempted == b.Attempted && a.Valid == b.Valid && a.Missing == b.Missing &&
        SameNullable(a.MeanResidualFwhm, b.MeanResidualFwhm, 1e-12) && SameNullable(a.RmseFwhm, b.RmseFwhm, 1e-12) &&
        a.MissingReasons.SequenceEqual(b.MissingReasons);

    private static bool SameContrast(PairedContrast a, PairedContrast b) => a.DriftFwhm == b.DriftFwhm &&
        a.Predictor == b.Predictor && a.AttemptedPairs == b.AttemptedPairs && a.ValidPairs == b.ValidPairs &&
        a.BootstrapDraws == b.BootstrapDraws && a.BootstrapSeed == b.BootstrapSeed &&
        SameNullable(a.RmseA, b.RmseA, 1e-12) && SameNullable(a.RmseB, b.RmseB, 1e-12) &&
        SameNullable(a.RmseAMinusB, b.RmseAMinusB, 1e-12) && SameNullable(a.BootstrapLow, b.BootstrapLow, 1e-12) &&
        SameNullable(a.BootstrapHigh, b.BootstrapHigh, 1e-12);

    private static bool SameNullable(double? a, double? b, double tolerance = 0) => a is null ? b is null : b is double d && Math.Abs(a.Value - d) <= tolerance;
    private static bool IsFinite(double? x) => x is double d && double.IsFinite(d);
    private static double? Rms(double[] errors) => errors.Length == 0 ? null : Math.Sqrt(errors.Average(x => x * x));
    private static double Quantile(double[] sorted, double p)
    {
        var position = (sorted.Length - 1) * p;
        var index = (int)position;
        return sorted[index] + (position - index) * (sorted[index + 1] - sorted[index]);
    }
}
