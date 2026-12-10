using System.Diagnostics;

namespace Truth.Core;

public enum Arm { A, B, C }
public sealed record Scenario(double Photons, double DriftFwhm, double SeparationFwhm, bool Heterogeneous, double ReferenceFraction, double DriftCorrelation);
public sealed record TrialDiagnostics(double? TrueCentroidFwhm, double? EstimatedCentroidFwhm,
    double? TrueIntegratedRatioDex, double? EstimatedIntegratedRatioDex,
    double? TrueSpatialContrastDex, double? EstimatedSpatialContrastDex);
public sealed record TrialResult(double? CentroidErrorFwhm, double? IntegratedRatioErrorDex, double? SpatialContrastErrorDex, double DetectedSciencePhotons, string? Failure)
{
    public TrialDiagnostics? Diagnostics { get; init; }
    public string? CentroidStatus { get; init; }
    public string? IntegratedRatioStatus { get; init; }
    public string? SpatialContrastStatus { get; init; }
}

/// <summary>Dimensionless two-region, four-line photon-counting digital twin. Gaussian LSF FWHM=1.</summary>
public static class Spectrograph
{
    private const int Bins = 241;
    private const double Sigma = 1.0 / 2.3548200450309493;
    private static readonly double[] Centers = [-7.5, -2.5, 2.5, 7.5];
    private static readonly double[] Axis = Enumerable.Range(0, Bins).Select(i => -12 + i * 0.1).ToArray();
    private sealed record Source(double[] Totals, double[][] RegionFlux, double IntrinsicShift);
    private sealed record Observation(double[] A, double[] B, double Lamp, double Reference,
        double LampVariance, double ReferenceVariance, double DetectedPhotons);
    private sealed record Estimate(double? Centroid, double? IntegratedRatio, double? SpatialContrast,
        string? CentroidStatus, string? RatioStatus, string? SpatialStatus);

    public static TrialResult Run(Scenario scene, Arm arm, ulong seed, bool noiseless = false)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.Photons <= 0 || !double.IsFinite(scene.Photons) || !double.IsFinite(scene.DriftFwhm) ||
            !double.IsFinite(scene.SeparationFwhm) || !double.IsFinite(scene.ReferenceFraction) ||
            !double.IsFinite(scene.DriftCorrelation) || scene.DriftFwhm < 0 || scene.SeparationFwhm < 0 ||
            scene.ReferenceFraction < 0 || scene.ReferenceFraction >= 0.95 || scene.DriftCorrelation < 0 || scene.DriftCorrelation > 1)
            return new(null, null, null, 0, "Scenario is outside the physical model domain.");
        if (arm is not (Arm.A or Arm.B or Arm.C)) return new(null, null, null, 0, "Unknown instrument arm.");

        // These four stages intentionally keep generation, observation, estimation and scoring apart.
        long start = Stopwatch.GetTimestamp();
        Source truth = GenerateTruth(scene, seed);
        ProfileClock.Generate(Stopwatch.GetTimestamp() - start);
        start = Stopwatch.GetTimestamp();
        Observation observed = Observe(scene, arm, seed, truth, noiseless);
        ProfileClock.Observe(Stopwatch.GetTimestamp() - start);
        start = Stopwatch.GetTimestamp();
        Estimate estimate = Fit(scene, arm, observed);
        ProfileClock.Fit(Stopwatch.GetTimestamp() - start);
        start = Stopwatch.GetTimestamp();
        TrialResult result = Score(arm, truth, observed, estimate);
        ProfileClock.Score(Stopwatch.GetTimestamp() - start);
        return result;
    }

    private static Source GenerateTruth(Scenario scene, ulong seed)
    {
        var rng = new Rng(seed, 0x534f55524345UL);
        var centroidRng = new Rng(seed, 0x43454e54524f4944UL);
        double[] totals = [1.0, 0.72 + 0.18 * rng.Next(), 0.83 + 0.12 * rng.Next(), 0.46 + 0.16 * rng.Next()];
        double baseFraction = 0.38 + 0.20 * rng.Next();
        double h = scene.Heterogeneous ? 0.22 + 0.18 * rng.Next() : 0;
        double[][] regionFlux = [new double[4], new double[4]];
        for (int line = 0; line < 4; line++)
        {
            // OIII and NII split in opposite directions; hydrogen splits remain at p0.
            double shift = line == 1 ? h : line == 3 ? -h : 0;
            double p = Math.Clamp(baseFraction + shift, 0.05, 0.95);
            regionFlux[0][line] = totals[line] * p;
            regionFlux[1][line] = totals[line] * (1 - p);
        }
        return new(totals, regionFlux, 0.25 * (2 * centroidRng.Next() - 1));
    }

    private static Observation Observe(Scenario scene, Arm arm, ulong seed, Source truth, bool noiseless)
    {
        var driftRng = new Rng(seed, 0x4452494654UL);
        var calibrationRng = new Rng(seed, 0x43414c494252UL);
        var shotRng = new Rng(seed, arm switch { Arm.A => 0x4153484f54UL, Arm.B => 0x4253484f54UL, _ => 0x4353484f54UL });
        double innovation = scene.DriftFwhm * Normal(1, ref driftRng);
        double preCalibration = 0.5 * scene.DriftFwhm * (2 * driftRng.Next() - 1);
        double scienceShift = preCalibration + innovation;
        double independent = scene.DriftFwhm * Normal(1, ref calibrationRng);
        const double lampFraction = 0.05;
        double refFraction = arm == Arm.A ? 0 : scene.ReferenceFraction;
        double lampVariance = noiseless ? 0 : Sigma * Sigma / Math.Max(1, scene.Photons * lampFraction);
        double referenceVariance = noiseless || refFraction == 0 ? 0 : Sigma * Sigma / Math.Max(1, scene.Photons * refFraction);
        double lamp = preCalibration + (noiseless ? 0 : Normal(Math.Sqrt(lampVariance), ref calibrationRng));
        double reference = refFraction == 0 ? 0 : preCalibration + scene.DriftCorrelation * innovation +
            Math.Sqrt(1 - scene.DriftCorrelation * scene.DriftCorrelation) * independent +
            (noiseless ? 0 : Normal(Math.Sqrt(referenceVariance), ref calibrationRng));

        double[] a = new double[Bins], b = new double[Bins];
        double scale = scene.Photons * (0.95 - refFraction) / truth.Totals.Sum();
        double mix = 0.5 * Math.Exp(-0.5 * scene.SeparationFwhm * scene.SeparationFwhm);
        for (int region = 0; region < 2; region++)
        for (int line = 0; line < 4; line++)
        for (int i = 0; i < Bins; i++)
        {
            double dx = (Axis[i] - Centers[line] - truth.IntrinsicShift - scienceShift) / Sigma;
            double density = Math.Exp(-0.5 * dx * dx) / (Sigma * Math.Sqrt(2 * Math.PI)) * 0.1;
            double rate = scale * truth.RegionFlux[region][line] * density;
            if (arm != Arm.C) a[i] += rate;
            else if (region == 0) { a[i] += rate * (1 - mix); b[i] += rate * mix; }
            else { a[i] += rate * mix; b[i] += rate * (1 - mix); }
        }
        if (!noiseless)
        for (int i = 0; i < Bins; i++) { a[i] = shotRng.Poisson(a[i]); b[i] = shotRng.Poisson(b[i]); }
        return new(a, b, lamp, reference, lampVariance, referenceVariance, a.Sum() + b.Sum());
    }

    private static Estimate Fit(Scenario scene, Arm arm, Observation observation)
    {
        double refFraction = arm == Arm.A ? 0 : scene.ReferenceFraction;
        double variance = scene.DriftFwhm * scene.DriftFwhm;
        double denominator = variance + observation.LampVariance + observation.ReferenceVariance;
        double blend = refFraction > 0 && denominator > 0
            ? (scene.DriftCorrelation * variance + observation.LampVariance) / denominator : 0;
        double shiftEstimate = refFraction == 0 ? observation.Lamp :
            observation.Lamp + blend * (observation.Reference - observation.Lamp);

        double[] integrated = new double[4], regional = new double[8];
        for (int channel = 0; channel < 2; channel++)
        {
            double[] pixels = channel == 0 ? observation.A : observation.B;
            for (int line = 0; line < 4; line++)
            {
                double center = Centers[line] + shiftEstimate, count = 0;
                for (int i = 0; i < Bins; i++)
                {
                    double w = Math.Exp(-0.5 * Math.Pow((Axis[i] - center) / (2 * Sigma), 2));
                    count += pixels[i] * w;
                }
                regional[channel * 4 + line] = count;
                integrated[line] += count;
            }
        }
        bool contrastIdentifiable = 1 - Math.Exp(-0.5 * scene.SeparationFwhm * scene.SeparationFwhm) >= 0.1;
        if (arm == Arm.C && contrastIdentifiable)
        {
            double mix = 0.5 * Math.Exp(-0.5 * scene.SeparationFwhm * scene.SeparationFwhm);
            for (int i = 0; i < 4; i++)
            {
                double a = regional[i], b = regional[4 + i];
                regional[i] = ((1 - mix) * a - mix * b) / (1 - 2 * mix);
                regional[4 + i] = ((1 - mix) * b - mix * a) / (1 - 2 * mix);
            }
        }

        double? ratio = Positive(integrated) ? Math.Log10((integrated[1] / integrated[0]) / (integrated[3] / integrated[2])) : null;
        double? spatial = arm == Arm.C && contrastIdentifiable && Positive(regional)
            ? O3N2(regional, 4) - O3N2(regional, 0) : null;
        double moment = 0;
        int lines = 0;
        for (int line = 0; line < 4; line++)
        {
            double center = Centers[line] + shiftEstimate, count = 0, weighted = 0;
            for (int i = 0; i < Bins; i++)
            {
                if (Math.Abs(Axis[i] - center) > 1.25) continue;
                double y = observation.A[i] + observation.B[i];
                count += y; weighted += y * Axis[i];
            }
            if (count > 0) { moment += weighted / count - Centers[line]; lines++; }
        }
        double? centroid = lines > 0 ? moment / lines - shiftEstimate : null;
        return new(centroid, ratio, spatial,
            centroid is null ? "No usable centroid photons." : null,
            ratio is null ? "One or more integrated lines have zero fitted counts." : null,
            arm != Arm.C ? "Not measured by integrated arm." : !contrastIdentifiable ? "Unidentifiable at configured separation." : spatial is null ? "No usable regional line counts." : null);
    }

    private static TrialResult Score(Arm arm, Source truth, Observation observation, Estimate estimate)
    {
        double integratedTruth = O3N2(truth.Totals, 0);
        double spatialTruth = O3N2(truth.RegionFlux[1], 0) - O3N2(truth.RegionFlux[0], 0);
        double? centroidError = estimate.Centroid is double c ? c - truth.IntrinsicShift : null;
        double? ratioError = estimate.IntegratedRatio is double r ? r - integratedTruth : null;
        double? spatialError = estimate.SpatialContrast is double s ? s - spatialTruth : null;
        var diagnostics = new TrialDiagnostics(truth.IntrinsicShift, estimate.Centroid, integratedTruth,
            estimate.IntegratedRatio, spatialTruth, estimate.SpatialContrast);
        return new TrialResult(centroidError, ratioError, spatialError, observation.DetectedPhotons, null)
        {
            Diagnostics = diagnostics,
            CentroidStatus = estimate.CentroidStatus,
            IntegratedRatioStatus = estimate.RatioStatus,
            SpatialContrastStatus = estimate.SpatialStatus
        };
    }

    private static bool Positive(double[] values) => values.All(v => double.IsFinite(v) && v > 0);
    private static double O3N2(double[] f, int offset) => Math.Log10((f[offset + 1] / f[offset]) / (f[offset + 3] / f[offset + 2]));
    private static double Normal(double sd, ref Rng rng) => sd == 0 ? 0 : sd * Math.Sqrt(-2 * Math.Log(Math.Max(double.Epsilon, rng.Next()))) * Math.Cos(2 * Math.PI * rng.Next());

    private struct Rng
    {
        private ulong _state;
        public Rng(ulong seed, ulong stream) { _state = Mix(seed ^ stream); }
        private static ulong Mix(ulong x) { x += 0x9E3779B97F4A7C15UL; x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL; x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL; return x ^ (x >> 31); }
        private ulong NextU64() { _state += 0x9E3779B97F4A7C15UL; return Mix(_state); }
        public double Next() => (NextU64() >> 11) * (1.0 / (1UL << 53));
        public double Poisson(double mean)
        {
            if (mean <= 0) return 0;
            if (mean < 30) { double limit = Math.Exp(-mean), p = 1; int k = 0; do { k++; p *= Math.Max(double.Epsilon, Next()); } while (p > limit); return k - 1; }
            double root = Math.Sqrt(mean), b = 0.931 + 2.53 * root, a = -0.059 + 0.02483 * b;
            double invAlpha = 1.1239 + 1.1328 / (b - 3.4), vr = 0.9277 - 3.6224 / (b - 2);
            while (true)
            {
                double u = Next() - 0.5, v = Math.Max(double.Epsilon, Next()), us = 0.5 - Math.Abs(u);
                if (us <= 0) continue;
                long k = (long)Math.Floor((2 * a / us + b) * u + mean + 0.43);
                if (us >= 0.07 && v <= vr) return k;
                if (k < 0 || (us < 0.013 && v > us)) continue;
                if (Math.Log(v * invAlpha / (a / (us * us) + b)) <= -mean + k * Math.Log(mean) - LogFactorial((int)k)) return k;
            }
        }
        private static double LogFactorial(int n)
        {
            if (n < 2) return 0;
            double x = n + 1.0, inv = 1 / x, inv2 = inv * inv;
            return (x - 0.5) * Math.Log(x) - x + 0.9189385332046727 + inv / 12 - inv * inv2 / 360 + inv * inv2 * inv2 / 1260;
        }
    }
}

public static class ProfileClock
{
    private static long _generate, _observe, _fit, _score;
    public static void Reset() { _generate = _observe = _fit = _score = 0; }
    public static void Generate(long ticks) => Interlocked.Add(ref _generate, ticks);
    public static void Observe(long ticks) => Interlocked.Add(ref _observe, ticks);
    public static void Fit(long ticks) => Interlocked.Add(ref _fit, ticks);
    public static void Score(long ticks) => Interlocked.Add(ref _score, ticks);
    public static (long Generate, long Observe, long Fit, long Score, long Total) Snapshot()
    {
        long g = _generate, o = _observe, f = _fit, s = _score;
        return (g, o, f, s, g + o + f + s);
    }
}
