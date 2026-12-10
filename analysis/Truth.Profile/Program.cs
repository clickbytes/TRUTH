using System.Diagnostics;
using Truth.Core;

var photons = new[] { 1e4, 1e5, 1e6 };
var drift = new[] { 0.0, 0.5, 1.0 };
var separation = new[] { 0.0, 0.5, 1.0, 2.0, 4.0, 8.0 };
var hetero = new[] { false, true };
var fractions = new[] { 0.0, 0.1, 0.25 };
var correlation = new[] { 0.0, 0.5, 1.0 };
var configs = new List<(Scenario Scene, Arm Arm)>();
for (int k = 0; k < 414; k++)
{
    int n = (k * 137 + 43) % 972; // permutation over the full 972-cell grid
    int ip = n % 3; n /= 3;
    int id = n % 3; n /= 3;
    int ix = n % 6; n /= 6;
    int ih = n % 2; n /= 2;
    int ir = n % 3; n /= 3;
    int ic = n % 3;
    configs.Add((new(photons[ip], drift[id], separation[ix], hetero[ih], fractions[ir], correlation[ic]), (Arm)(k % 3)));
}

// JIT and static initialization warmup, excluded from measured samples.
for (int i = 0; i < 10; i++) Spectrograph.Run(configs[i].Scene, configs[i].Arm, (ulong)(900000 + i));
ProfileClock.Reset();
var wall = Stopwatch.StartNew();
long checksum = 0;
for (int repeat = 0; repeat < 4; repeat++)
for (int config = 0; config < configs.Count; config++)
{
    var result = Spectrograph.Run(configs[config].Scene, configs[config].Arm, (ulong)(repeat * 1_000_000 + config));
    checksum += (long)result.DetectedSciencePhotons;
}
wall.Stop();
var ticks = ProfileClock.Snapshot();
double toMs(long value) => value * 1000.0 / Stopwatch.Frequency;
var armCounts = string.Join(",", configs.GroupBy(x => x.Arm).Select(g => $"{g.Key}:{g.Count()}"));
Console.WriteLine($"utc={DateTime.UtcNow:O}");
Console.WriteLine($"configs={configs.Count}; repeats=4; samples={configs.Count * 4}; arm_counts={armCounts}; warmups=10; wall_ms={wall.Elapsed.TotalMilliseconds:F3}; checksum={checksum}");
Console.WriteLine($"generate_truth_ms={toMs(ticks.Generate):F3}; observe_ms={toMs(ticks.Observe):F3}; fit_ms={toMs(ticks.Fit):F3}; score_ms={toMs(ticks.Score):F3}; instrumented_sum_ms={toMs(ticks.Total):F3}");
