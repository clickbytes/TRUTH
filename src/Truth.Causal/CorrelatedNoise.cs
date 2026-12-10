using System.Security.Cryptography;
using System.Text.Json;

namespace Truth.Causal;

internal static class CorrelatedNoise
{
    private const int Histories = 8192;
    private const double Sigma = 0.25;
    private static readonly double[] Rhos = [-0.9, -0.5, 0, 0.5, 0.9];
    private static readonly int[] Delays = [8, 16, 32];

    public static int Run(string[] args)
    {
        if (args.Length != 4 || args[0] != "--workers" || args[2] != "--out" ||
            !int.TryParse(args[1], out int workers) || workers is < 1 or > 16)
            throw new ArgumentException("correlated-noise --workers <1..16> --out <new.json>");
        var path = Path.GetFullPath(args[3]);
        if (File.Exists(path)) throw new IOException("Choose a new correlated-noise result path.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var p12Path = Path.GetFullPath("results/P-0012/noisy-receiver.json");
        byte[] p12Bytes = File.ReadAllBytes(p12Path);
        var p12 = JsonDocument.Parse(p12Bytes);
        var archive = p12.RootElement.GetProperty("conditions").EnumerateArray().ToArray();
        var outputs = new List<ConditionResult>(30);
        bool allPassed = true;
        var zeroChecks = new List<ZeroControl>();

        foreach (int delay in Delays)
        {
            // Generate every registered iid innovation sequence once and reuse it for all rho values.
            var innovations = new double[Histories][];
            Parallel.For(0, Histories, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
                innovations[i] = NoisyReceiver.GenerateNoise(delay, i)[..delay]);

            double k = NoisyReceiver.FamilywiseCriticalValue(delay);
            double[] thresholds = [0.50, Math.Max(0.50, Sigma * k)];
            string[] rules = ["fixed", "multiple-look"];
            for (int ri = 0; ri < Rhos.Length; ri++)
            {
                double rho = Rhos[ri];
                var rhoDecisions = new byte[2][];
                for (int ruleIndex = 0; ruleIndex < 2; ruleIndex++)
                {
                    var decisions = new byte[Histories];
                    Parallel.For(0, Histories, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
                    {
                        double[] x = Ar1(innovations[i], rho);
                        decisions[i] = FirstAlarm(x, thresholds[ruleIndex] / Sigma);
                    });
                    rhoDecisions[ruleIndex] = decisions;
                }

                for (int ruleIndex = 0; ruleIndex < 2; ruleIndex++)
                {
                    double threshold = thresholds[ruleIndex];
                    byte[] decisions = rhoDecisions[ruleIndex];
                    int alarms = 0, positive = 0, negative = 0;
                    var first64 = new List<FirstAlarmRecord>();
                    for (int i = 0; i < Histories; i++)
                    {
                        byte d = decisions[i];
                        if (d == 0) continue;
                        alarms++;
                        if ((d & 1) == 1) positive++; else negative++;
                        if (i < 64) first64.Add(new FirstAlarmRecord(i, (d >> 1) - 1, (d & 1) == 1 ? 1 : -1));
                    }
                    int abstentions = Histories - alarms;
                    var e64 = Integrate(delay, threshold, Sigma, Math.Abs(rho), 64);
                    var e128 = Integrate(delay, threshold, Sigma, Math.Abs(rho), 128);
                    double p = e128.Probability;
                    double iid = IndependentProbability(delay, threshold / Sigma);
                    double fraction = alarms / (double)Histories;
                    double tolerance = Math.Max(0.002, 5 * Math.Sqrt(p * (1 - p) / Histories));
                    bool convergence = Math.Abs(e64.Probability - e128.Probability) <= 1e-8;
                    bool symmetry = CheckSymmetry(delay, threshold / Sigma, rho);
                    bool iidCheck = rho != 0 || Math.Abs(p - iid) <= 1e-8;
                    bool pass = convergence && symmetry && iidCheck &&
                        Math.Abs(fraction - p) <= tolerance && alarms + abstentions == Histories;
                    var p12Check = rho == 0 ? CheckP12(archive, delay, rules[ruleIndex], threshold, first64.ToArray(), alarms) : null;
                    if (rho == 0)
                    {
                        if (p12Check is null || !p12Check.Passed) pass = false;
                        zeroChecks.Add(p12Check!);
                    }
                    allPassed &= pass;

                    outputs.Add(new ConditionResult(delay, rho, Sigma, rules[ruleIndex], threshold, k, Histories,
                        alarms, fraction, NoisyReceiver.Wilson(fraction), positive, negative, abstentions,
                        negative, positive, 2 * alarms, 2 * Histories, p, e64.Probability, iid,
                        p - iid, fraction - p, tolerance,
                        p > iid + 1e-12 ? "white-noise estimate optimistic (iid underestimates crossings)" :
                        p < iid - 1e-12 ? "white-noise estimate conservative (iid overestimates crossings)" : "same within numerical tolerance",
                        convergence, Math.Abs(e64.Probability - e128.Probability), symmetry, iidCheck,
                        first64.ToArray(), Convert.ToHexStringLower(SHA256.HashData(decisions)),
                        p12Check, pass));
                    if (!pass) Console.Error.WriteLine($"Control failure: D={delay}, rho={rho}, rule={rules[ruleIndex]}");
                }
            }
        }

        var report = new CorrelatedReport("p0015-correlated-noise-v1", "P-0015", "synthetic receiver noise; not physical detector data",
            "prearrival nuisance alarms only; source is exactly zero over all D eligible prearrival ticks", workers,
            "results/P-0012/noisy-receiver.json", Convert.ToHexStringLower(SHA256.HashData(p12Bytes)), Histories,
            "P-0012 seeded SplitMix64/cosine Box-Muller innovations; seed is shared across rho and both sign counterfactuals",
            outputs.ToArray(), zeroChecks.ToArray(), allPassed,
            "For each delay, rho=0 exactly reproduces the P-0012 standard-normal first-alarm process. A two-sided threshold is invariant under rho sign via x[t] -> (-1)^t x[t]; only the finite Monte Carlo sign-specific history changes.");
        var opts = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        string payload = JsonSerializer.Serialize(report, opts);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try { File.WriteAllText(temp, payload + "\n"); File.Move(temp, path); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        Console.WriteLine($"completed conditions={outputs.Count} rhoZeroControls={zeroChecks.Count} passed={allPassed} output={path}");
        return allPassed ? 0 : 1;
    }

    private static double[] Ar1(double[] z, double rho)
    {
        var values = new double[z.Length];
        double scale = Math.Sqrt(1 - rho * rho);
        values[0] = z[0];
        for (int t = 1; t < z.Length; t++) values[t] = rho * values[t - 1] + scale * z[t];
        return values;
    }

    private static byte FirstAlarm(double[] z, double b)
    {
        for (int t = 0; t < z.Length; t++)
            if (Math.Abs(z[t]) >= b) return checked((byte)(2 * (t + 1) + (z[t] > 0 ? 1 : 0)));
        return 0;
    }

    private static ZeroControl CheckP12(JsonElement[] archive, int delay, string rule, double threshold, FirstAlarmRecord[] first64, int alarms)
    {
        var matches = archive.Where(x => x.GetProperty("delay").GetInt32() == delay &&
            x.GetProperty("sigma").GetDouble() == Sigma && x.GetProperty("thresholdRule").GetString() == rule).ToArray();
        if (matches.Length != 3) return new ZeroControl(delay, rule, 0, 0, false, "expected three P-0012 arms");
        int expectedCount = matches[0].GetProperty("earlyHistories").GetInt32();
        bool sameCounts = matches.All(x => x.GetProperty("earlyHistories").GetInt32() == expectedCount &&
            Math.Abs(x.GetProperty("threshold").GetDouble() - threshold) < 1e-14) && alarms == expectedCount;
        var expectedList = matches[0].GetProperty("first64Early").EnumerateArray()
            .Select(x => new FirstAlarmRecord(x[0].GetInt32(), x[1].GetInt32(), x[2].GetInt32())).ToArray();
        bool sameFirst = expectedList.SequenceEqual(first64);
        return new ZeroControl(delay, rule, expectedCount, alarms, sameCounts && sameFirst,
            sameCounts && sameFirst ? "P-0012 count and exact first-64 list match" : "count or first-64 list mismatch");
    }

    private static double IndependentProbability(int delay, double b)
    {
        double inside = 2 * NormalCdf(b) - 1;
        return 1 - Math.Pow(inside, delay);
    }

    private static bool CheckSymmetry(int delay, double b, double rho)
    {
        if (rho == 0) return true;
        var pos64 = Integrate(delay, b * Sigma, Sigma, Math.Abs(rho), 64).Probability;
        var neg64 = Integrate(delay, b * Sigma, Sigma, -Math.Abs(rho), 64).Probability;
        var pos128 = Integrate(delay, b * Sigma, Sigma, Math.Abs(rho), 128).Probability;
        var neg128 = Integrate(delay, b * Sigma, Sigma, -Math.Abs(rho), 128).Probability;
        return Math.Abs(pos64 - neg64) <= 1e-8 && Math.Abs(pos128 - neg128) <= 1e-8;
    }

    private static ExpectedResult Integrate(int delay, double threshold, double sigma, double rho, int order)
    {
        double b = threshold / sigma;
        var (nodes, weights) = GaussLegendre(order, -b, b);
        var mass = new double[order];
        for (int i = 0; i < order; i++) mass[i] = weights[i] * NormalPdf(nodes[i]);
        double scale = Math.Sqrt(1 - rho * rho);
        for (int t = 1; t < delay; t++)
        {
            var next = new double[order];
            for (int j = 0; j < order; j++)
            {
                double sum = 0;
                for (int i = 0; i < order; i++)
                    sum += mass[i] * NormalPdf((nodes[j] - rho * nodes[i]) / scale) / scale;
                next[j] = weights[j] * sum;
            }
            mass = next;
        }
        double survival = mass.Sum();
        return new ExpectedResult(Math.Clamp(1 - survival, 0, 1), survival);
    }

    private static (double[] Nodes, double[] Weights) GaussLegendre(int n, double a, double b)
    {
        var x = new double[n]; var w = new double[n];
        int m = (n + 1) / 2;
        for (int i = 0; i < m; i++)
        {
            double z = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), pp = 0;
            for (int iter = 0; iter < 100; iter++)
            {
                double p1 = 1, p2 = 0;
                for (int j = 1; j <= n; j++)
                {
                    double p3 = p2; p2 = p1; p1 = ((2.0 * j - 1) * z * p2 - (j - 1.0) * p3) / j;
                }
                pp = n * (z * p1 - p2) / (z * z - 1);
                double dz = p1 / pp; z -= dz;
                if (Math.Abs(dz) < 2e-16) break;
            }
            double xm = (a + b) / 2, xl = (b - a) / 2;
            x[i] = xm - xl * z; x[n - 1 - i] = xm + xl * z;
            double weight = 2 * xl / ((1 - z * z) * pp * pp);
            w[i] = weight; w[n - 1 - i] = weight;
        }
        return (x, w);
    }

    private static double NormalPdf(double x) => Math.Exp(-0.5 * x * x) / Math.Sqrt(2 * Math.PI);
    private static double NormalCdf(double x)
    {
        // Match the already frozen P-0012 normal-CDF integration implementation.
        const int panels = 1024;
        double h = x / panels, sum = 1 + Math.Exp(-0.5 * x * x);
        for (int i = 1; i < panels; i++) sum += (i % 2 == 0 ? 2 : 4) * Math.Exp(-0.5 * (i * h) * (i * h));
        return 0.5 + h * sum / (3 * Math.Sqrt(2 * Math.PI));
    }

    private sealed record ExpectedResult(double Probability, double Survival);
    private sealed record ConditionResult(int Delay, double Rho, double Sigma, string ThresholdRule, double Threshold,
        double K, int Histories, int AlarmCount, double Fraction, double[] Wilson95, int PositiveAlarms,
        int NegativeAlarms, int Abstentions, int EarlyCorrectForBit0, int EarlyCorrectForBit1,
        int SignedCounterfactualTrials, int SignedCounterfactualDenominator, double MarkovProbability,
        double MarkovOrder64Probability, double IidProbability, double DeviationFromIid, double MonteCarloMinusMarkov,
        double Tolerance, string WhiteNoiseInterpretation, bool QuadratureConverged, double QuadratureAbsChange,
        bool RhoSymmetryPassed, bool IidLimitPassed, FirstAlarmRecord[] First64, string DecisionsSha256,
        ZeroControl? P12ZeroControl, bool Passed);
    private sealed record FirstAlarmRecord(int History, int Tick, int Sign);
    private sealed record ZeroControl(int Delay, string ThresholdRule, int P12EarlyCount, int CorrelatedEarlyCount,
        bool Passed, string Detail);
    private sealed record CorrelatedReport(string Schema, string Protocol, string EvidenceClass, string Scope,
        int Workers, string P12ArchivePath, string P12ArchiveSha256, int HistoriesPerCondition,
        string SeedAndInnovationModel, ConditionResult[] Conditions, ZeroControl[] P12RhoZeroControls,
        bool AllControlsPassed, string SymmetryNote);
}
