namespace Truth.CentroidBaseline;

internal static class Statistics
{
    public static Coefficient[] FitAll(IReadOnlyCollection<Observation> rows, Manifest manifest)
    {
        var fits = new List<Coefficient>(6);
        foreach (var drift in manifest.DriftFwhm)
        foreach (var arm in manifest.Arms)
        {
            var group = rows.Where(x => x.DriftFwhm == drift && x.Arm == arm).ToArray();
            var pairs = group.Where(x => Finite(x.MeasuredCentroidFwhm) && Finite(x.TrueShiftFwhm)).ToArray();
            fits.Add(FitOls(pairs.Select(x => x.MeasuredCentroidFwhm!.Value).ToArray(),
                pairs.Select(x => x.TrueShiftFwhm!.Value).ToArray(), group.Length, pairs.Length, arm, drift));
        }
        return fits.ToArray();
    }

    public static Coefficient FitOls(double[] x, double[] y, int attempted, int valid, string arm, double drift)
    {
        if (x.Length != y.Length || x.Length != valid) throw new ArgumentException("OLS input lengths do not match.");
        if (valid < 2) return new(arm, drift, attempted, valid, null, null, "unavailable", "Fewer than two finite training pairs.");
        double meanX = x.Average(), meanY = y.Average();
        double variance = 0, covariance = 0;
        for (int i = 0; i < valid; i++)
        {
            double dx = x[i] - meanX;
            variance += dx * dx;
            covariance += dx * (y[i] - meanY);
        }
        if (!(variance > 0) || !double.IsFinite(variance))
            return new(arm, drift, attempted, valid, null, null, "unavailable", "Training measurement variance is zero or non-finite.");
        double slope = covariance / variance;
        double intercept = meanY - slope * meanX;
        if (!double.IsFinite(intercept) || !double.IsFinite(slope))
            return new(arm, drift, attempted, valid, null, null, "unavailable", "OLS coefficients are non-finite.");
        return new(arm, drift, attempted, valid, intercept, slope, "available", null);
    }

    public static Prediction[] Predict(double? truth, double? measurement, Coefficient? fit)
    {
        bool hasTruth = Finite(truth);
        bool hasMeasurement = Finite(measurement);
        var rawEstimate = hasMeasurement ? measurement : null;
        var rawResidual = hasTruth && hasMeasurement ? measurement - truth : null;
        var rawStatus = rawResidual is not null ? "valid" : hasMeasurement ? "missing true-shift label" : "missing centroid measurement";
        var zeroResidual = hasTruth ? -truth : null;
        var zeroStatus = hasTruth ? "valid" : "missing true-shift label";

        double? calibratedEstimate = null;
        string? calibratedStatus;
        if (fit is null || fit.Status != "available" || fit.Intercept is null || fit.Slope is null)
            calibratedStatus = fit?.Reason ?? "No frozen coefficient fit for this condition.";
        else if (!hasMeasurement)
            calibratedStatus = "Missing centroid measurement.";
        else
        {
            calibratedEstimate = fit.Intercept.Value + fit.Slope.Value * measurement!.Value;
            calibratedStatus = !hasTruth ? "Missing true-shift label" : "valid";
        }
        var calibratedResidual = hasTruth && calibratedEstimate is double c ? c - truth : null;
        return
        [
            new("uncalibrated", rawEstimate, rawResidual, rawStatus),
            new("no-information-zero", 0, zeroResidual, zeroStatus),
            new("affine-calibrated", calibratedEstimate, calibratedResidual, calibratedStatus)
        ];
    }

    public static ConditionMetric[] ConditionMetrics(IReadOnlyCollection<EvaluationRow> rows, Manifest manifest)
    {
        var metrics = new List<ConditionMetric>(manifest.Arms.Length * manifest.DriftFwhm.Length * 3);
        foreach (var arm in manifest.Arms)
        foreach (var drift in manifest.DriftFwhm)
        foreach (var predictor in new[] { "uncalibrated", "no-information-zero", "affine-calibrated" })
        {
            var group = rows.Where(x => x.Arm == arm && x.DriftFwhm == drift).ToArray();
            var points = group.Select(x => x.Predictions.Single(p => p.Name == predictor)).ToArray();
            var residuals = points.Select(p => p.ResidualFwhm).Where(Finite).Select(x => x!.Value).ToArray();
            var missing = points.Where(p => p.ResidualFwhm is null)
                .GroupBy(p => p.Status ?? "missing without a reported reason", StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new MissingStatus(g.Key, g.Count())).ToArray();
            metrics.Add(new(arm, drift, predictor, group.Length, residuals.Length,
                group.Length - residuals.Length,
                residuals.Length == 0 ? null : residuals.Average(), Rms(residuals), missing));
        }
        return metrics.ToArray();
    }

    public static PairedContrast[] PairedContrasts(IReadOnlyCollection<EvaluationRow> rows, Manifest manifest)
    {
        var result = new List<PairedContrast>(manifest.DriftFwhm.Length * 2);
        foreach (var drift in manifest.DriftFwhm)
        foreach (var predictor in new[] { "uncalibrated", "affine-calibrated" })
        {
            var aRows = rows.Where(x => x.DriftFwhm == drift && x.Arm == "A").ToDictionary(x => x.DrawIndex);
            var bRows = rows.Where(x => x.DriftFwhm == drift && x.Arm == "B").ToDictionary(x => x.DrawIndex);
            var pairs = new List<(double A, double B)>();
            foreach (var index in aRows.Keys.Order())
            {
                var a = aRows[index];
                if (!bRows.TryGetValue(index, out var b)) throw new InvalidDataException("A/B evaluation draw mismatch.");
                var ae = a.Predictions.Single(p => p.Name == predictor).ResidualFwhm;
                var be = b.Predictions.Single(p => p.Name == predictor).ResidualFwhm;
                if (Finite(a.TrueShiftFwhm) && Finite(b.TrueShiftFwhm) && Finite(ae) && Finite(be))
                    pairs.Add((ae!.Value, be!.Value));
            }
            var rmseA = Rms(pairs.Select(p => p.A).ToArray());
            var rmseB = Rms(pairs.Select(p => p.B).ToArray());
            var interval = PairedBootstrap(pairs, manifest.BootstrapDraws, manifest.BootstrapSeed);
            result.Add(new(drift, predictor, manifest.EvaluationDraws, pairs.Count,
                rmseA, rmseB, rmseA is double x && rmseB is double y ? x - y : null,
                interval.Low, interval.High, manifest.BootstrapDraws, manifest.BootstrapSeed));
        }
        return result.ToArray();
    }

    internal static (double? Low, double? High) PairedBootstrap(List<(double A, double B)> pairs, int draws, int seed)
    {
        if (pairs.Count < 2) return (null, null);
        var rng = new Random(seed);
        var differences = new double[draws];
        for (int draw = 0; draw < draws; draw++)
        {
            double sumA = 0, sumB = 0;
            for (int i = 0; i < pairs.Count; i++)
            {
                var pair = pairs[rng.Next(pairs.Count)];
                sumA += pair.A * pair.A;
                sumB += pair.B * pair.B;
            }
            differences[draw] = Math.Sqrt(sumA / pairs.Count) - Math.Sqrt(sumB / pairs.Count);
        }
        Array.Sort(differences);
        return (Quantile(differences, 0.025), Quantile(differences, 0.975));
    }

    internal static double? Rms(double[] errors) => errors.Length == 0 ? null : Math.Sqrt(errors.Average(x => x * x));
    internal static bool Finite(double? value) => value is double d && double.IsFinite(d);

    private static double Quantile(double[] sorted, double p)
    {
        double index = (sorted.Length - 1) * p;
        int lower = (int)index;
        return sorted[lower] + (index - lower) * (sorted[lower + 1] - sorted[lower]);
    }
}
