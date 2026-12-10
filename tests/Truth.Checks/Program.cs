using Truth.Core;

var failures = new List<string>();
void Check(bool condition, string message)
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} {message}");
    if (!condition) failures.Add(message);
}

bool Close(double? x, double expected, double tolerance) =>
    x.HasValue && double.IsFinite(x.Value) && Math.Abs(x.Value - expected) <= tolerance;

// Hand oracle: absent drift and random noise, independent normalization of
// the four positive integrated line fluxes must recover their ratio and centroid.
// The scene's input photon budget precedes the reference beam split.
var noDrift = new Scenario(1_000_000, 0, 4, true, 0.1, 1);
foreach (Arm arm in Enum.GetValues<Arm>())
{
    var result = Spectrograph.Run(noDrift, arm, 991, noiseless: true);
    Check(result.Failure is null, $"{arm}: noiseless trial succeeds");
    Check(Close(result.CentroidErrorFwhm, 0, 0.02), $"{arm}: zero-drift centroid");
    Check(Close(result.IntegratedRatioErrorDex, 0, 0.02), $"{arm}: four-line integrated ratio");
    var expectedPhotons = noDrift.Photons * (0.95 - (arm == Arm.A ? 0 : noDrift.ReferenceFraction));
    Check(Close(result.DetectedSciencePhotons, expectedPhotons, expectedPhotons * 1e-8), $"{arm}: throughput ledger");
    if (arm == Arm.C)
        Check(Close(result.SpatialContrastErrorDex, 0, 0.03), "C: resolved two-region contrast");
    else
        Check(result.SpatialContrastErrorDex is null, $"{arm}: unresolved spatial contrast is unavailable");
}
var identical = noDrift with { Heterogeneous = false };
var identicalC = Spectrograph.Run(identical, Arm.C, 991, noiseless: true);
Check(Close(identicalC.SpatialContrastErrorDex, 0, 0.03), "C: identical-region contrast is zero");
// Analytic control: Hbeta/Halpha share the region split p, OIII uses p+h,
// NII p-h, with p in [0.38,0.58], h in [0.22,0.40]. Thus region 0
// O3N2 exceeds region 1 O3N2 by a strictly nonzero amount (also with clamps).
var heterogeneousC = Spectrograph.Run(noDrift, Arm.C, 991, noiseless: true);
var ht = heterogeneousC.Diagnostics?.TrueSpatialContrastDex;
var he = heterogeneousC.Diagnostics?.EstimatedSpatialContrastDex;
Check(ht is < -0.5 && he.HasValue && Math.Abs(he.Value - ht.Value) < 0.03,
    $"C: nonzero heterogeneous truth and measured contrast agree (truth={ht}, estimate={he})");
Check(Close(identicalC.Diagnostics?.TrueSpatialContrastDex, 0, 1e-12) &&
    Close(identicalC.Diagnostics?.EstimatedSpatialContrastDex, 0, 0.03), "C: homogeneous truth and measured contrast vanish");
var unresolved = Spectrograph.Run(noDrift with { SeparationFwhm = 0 }, Arm.C, 991, noiseless: true);
Check(unresolved.SpatialContrastErrorDex is null, "C: coincident regions have no identifiable contrast");
Check(Close(unresolved.DetectedSciencePhotons, noDrift.Photons * (0.95 - noDrift.ReferenceFraction), 0.01),
    "C: unresolved spatial contrast preserves detected science photons");
Check(Close(unresolved.IntegratedRatioErrorDex, 0, 0.02), "C: unresolved spatial contrast preserves integrated ratio");

var drifted = noDrift with { DriftFwhm = 0.3, DriftCorrelation = 1 };
var driftA = Spectrograph.Run(drifted, Arm.A, 991, noiseless: true);
var driftB = Spectrograph.Run(drifted, Arm.B, 991, noiseless: true);
Check(driftA.CentroidErrorFwhm is double da && Math.Abs(da) > 0.001,
    "A: injected drift is visible without simultaneous reference");
Check(Close(driftB.CentroidErrorFwhm, 0, 0.02), "B: noiseless matched reference corrects injected drift");

// Noise sanity is a broad diagnostic, not a significance test or final holdout.
foreach (Arm arm in Enum.GetValues<Arm>())
{
    double Rmse(double photons)
    {
        var xs = Enumerable.Range(10000, 256).Select(i => Spectrograph.Run(
            noDrift with { Photons = photons }, arm, (ulong)i).IntegratedRatioErrorDex)
            .Where(x => x.HasValue).Select(x => x!.Value).ToArray();
        return xs.Length < 240 ? double.NaN : Math.Sqrt(xs.Select(x => x * x).Average());
    }
    var low = Rmse(1_000);
    var high = Rmse(100_000);
    Check(double.IsFinite(low) && double.IsFinite(high) && high < low && high < 0.03,
        $"{arm}: integrated-ratio noise improves with photons (low={low:G4}, high={high:G4})");
}

// Reproducibility and scheduling should not depend on global random state.
var scene = new Scenario(10000, 0.1, 2, true, 0.1, 0.5);
foreach (Arm arm in Enum.GetValues<Arm>())
{
    var first = Spectrograph.Run(scene, arm, 12345);
    Check(first == Spectrograph.Run(scene, arm, 12345), $"{arm}: repeated seed");
    var serial = Enumerable.Range(0, 128).Select(i => Spectrograph.Run(scene, arm, (ulong)i)).ToArray();
    var parallel = new TrialResult[serial.Length];
    Parallel.For(0, parallel.Length, i => parallel[i] = Spectrograph.Run(scene, arm, (ulong)i));
    Check(serial.SequenceEqual(parallel), $"{arm}: serial versus parallel");
    Check(serial.Any(r => r != serial[0]), $"{arm}: seeds produce varying trials");
    var counts = Enumerable.Range(0, 100).Select(i => Spectrograph.Run(
        scene with { DriftFwhm = 0 }, arm, (ulong)i).DetectedSciencePhotons).ToArray();
    Check(counts.Distinct().Count() > 1 && counts.Max() - counts.Min() > 10,
        $"{arm}: detected photon count includes shot variance at zero drift");
    var zeroDriftCentroids = Enumerable.Range(0, 100).Select(i =>
        Spectrograph.Run(scene with { DriftFwhm = 0 }, arm, (ulong)i).CentroidErrorFwhm).ToArray();
    Check(zeroDriftCentroids.All(x => x.HasValue && double.IsFinite(x.Value)) &&
          zeroDriftCentroids.Distinct().Count() > 1, $"{arm}: photon noise affects measured centroid at zero drift");
    // At zero drift and with the full pixel window the total is a sum of independent
    // Poisson counts. Check two budgets spanning the two sampler branches.
    foreach (var photons in new[] { 1_000, 100_000 })
    {
        var samples = Enumerable.Range(20_000, 2048).Select(i => Spectrograph.Run(
            scene with { Photons = photons, DriftFwhm = 0 }, arm, (ulong)i).DetectedSciencePhotons).ToArray();
        double expected = photons * (0.95 - (arm == Arm.A ? 0 : scene.ReferenceFraction));
        var mean = samples.Average();
        var variance = samples.Sum(x => (x - mean) * (x - mean)) / (samples.Length - 1);
        Check(Math.Abs(mean - expected) < 6 * Math.Sqrt(expected / samples.Length) &&
              Math.Abs(variance / expected - 1) < 0.15,
            $"{arm}: Poisson total at {photons} input photons (mean={mean:F2}, variance/expected={variance / expected:F3})");
    }
}

foreach (var bad in new[]
{
    scene with { Photons = double.NaN }, scene with { DriftFwhm = double.NaN },
    scene with { SeparationFwhm = double.NaN }, scene with { ReferenceFraction = double.NaN },
    scene with { DriftCorrelation = double.NaN }, scene with { Photons = -1 },
    scene with { ReferenceFraction = 1 }
})
{
    var invalid = Spectrograph.Run(bad, Arm.B, 1);
    Check(invalid.Failure is not null, $"reject invalid input {bad}");
}

Console.WriteLine($"Failures: {failures.Count}");
return failures.Count == 0 ? 0 : 1;
