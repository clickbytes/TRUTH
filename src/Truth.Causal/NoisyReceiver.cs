using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Truth.Causal;

internal static class NoisyReceiver
{
    private const int Histories = 8192;
    private static readonly double[] Pulse = [0.20, 0.80, 1, 0.95, 0.10];
    private static readonly double[] Noise = [0, 0.25, 0.50];
    private static readonly Channel[] Arms = [Channel.Sham, Channel.Ordinary, Channel.Reshaped];

    public static int Run(string[] args)
    {
        if (args.Length != 4 || args[0] != "--workers" || args[2] != "--out" ||
            !int.TryParse(args[1], out int workers) || workers is < 1 or > 16)
            throw new ArgumentException("noise --workers <1..16> --out <new.json>");
        string path = Path.GetFullPath(args[3]);
        if (File.Exists(path)) throw new IOException("Choose a new noise result path.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CheckHandCases();
        var rows = new List<object>();
        bool allPassed = true;
        foreach (int delay in new[] { 8, 16, 32 })
        {
            double k = FamilywiseCriticalValue(delay);
            var conditions = (from sigma in Noise from arm in Arms from calibrated in new[] { false, true }
                              select new Condition(sigma, arm, calibrated, calibrated ? Math.Max(0.50, sigma * k) : 0.50)).ToArray();
            var decisions = conditions.Select(_ => new byte[2 * Histories]).ToArray();
            Parallel.For(0, Histories, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
            {
                var noise = GenerateNoise(delay, i);
                for (int j = 0; j < conditions.Length; j++)
                    for (int bit = 0; bit <= 1; bit++)
                        decisions[j][2 * i + bit] = Simulate(conditions[j], delay, bit, noise);
            });
            for (int j = 0; j < conditions.Length; j++)
            {
                var c = conditions[j];
                byte[] pairs = decisions[j];
                int early = 0, earlyCorrect = 0, correct = 0, wrong = 0, erased = 0;
                var first64 = new List<int[]>();
                int shamIndex = Array.FindIndex(conditions, s => s.Sigma == c.Sigma && s.Calibrated == c.Calibrated && s.Arm == Channel.Sham);
                for (int i = 0; i < Histories; i++)
                {
                    for (int bit = 0; bit < 2; bit++)
                    {
                        byte decision = pairs[2*i + bit];
                        byte before = Early(decision, delay);
                        if (before != Early(pairs[2*i + 1-bit], delay) || before != Early(decisions[shamIndex][2*i + bit], delay))
                            throw new InvalidDataException($"Prearrival counterfactual changed for delay {delay}, history {i}.");
                        if (decision == 0) { erased++; continue; }
                        bool right = (decision & 1) == bit;
                        if (right) correct++; else wrong++;
                        if (before == 0) continue;
                        early++;
                        if (right) earlyCorrect++;
                        if (i < 64 && bit == 0) first64.Add([i, (before >> 1) - 1, (before & 1) == 1 ? 1 : -1]);
                    }
                }
                double p = c.Sigma == 0 ? 0 : 1 - Math.Pow(2 * NormalCdf(c.Threshold / c.Sigma) - 1, delay);
                double rate = early / (2.0 * Histories);
                double tolerance = Math.Max(0.002, 5 * Math.Sqrt(p * (1 - p) / Histories));
                bool pass = 2 * earlyCorrect == early && correct + wrong + erased == 2 * Histories &&
                    (c.Sigma != 0 || early == 0) && Math.Abs(rate - p) <= tolerance;
                allPassed &= pass;
                rows.Add(new { delay, sigma = c.Sigma, arm = c.Arm.ToString(), thresholdRule = c.Calibrated ? "multiple-look" : "fixed",
                    c.Threshold, k, histories = Histories, signedTrials = 2 * Histories, earlyHistories = early / 2,
                    earlyDecisions = early, earlyCorrect, correct, wrong, erased, rate, wilson95 = Wilson(rate), analyticProbability = p,
                    difference = rate - p, tolerance, pass, first64Early = first64, decisionSha256 = Convert.ToHexStringLower(SHA256.HashData(pairs)) });
                if (!pass) Console.Error.WriteLine($"Control failure: D={delay}, s={c.Sigma}, {c.Arm}, threshold={c.Threshold}");
            }
        }
        var report = new { protocol = "P-0012", evidence = "synthetic receiver noise", workers, conditions = rows };
        var opts = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        string payload = JsonSerializer.Serialize(report, opts);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try { File.WriteAllText(temp, payload + "\n"); File.Move(temp, path); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return allPassed ? 0 : 1;
    }

    private static byte Simulate(Condition c, int delay, int bit, double[] noise)
    {
        var channel = new StreamingChannel(c.Arm);
        var decoder = new StreamingDecoder(c.Threshold);
        for (int t = 0; t < noise.Length; t++)
        {
            double signal = channel.Accept(Source.CurrentSample(t, delay, bit, Pulse));
            int? decision = decoder.Accept(signal + c.Sigma * noise[t]);
            if (decision.HasValue) return checked((byte)(2 * (t + 1) + decision.Value));
        }
        return 0;
    }

    private static byte Early(byte encoded, int delay) => encoded != 0 && (encoded >> 1) - 1 < delay ? encoded : (byte)0;

    private static void CheckHandCases()
    {
        var noise = new double[13];
        var ordinary = new Condition(0, Channel.Ordinary, false, 0.5);
        if (Simulate(ordinary, 8, 0, noise) != 20 || Simulate(ordinary, 8, 1, noise) != 21 ||
            Simulate(ordinary with { Arm = Channel.Sham }, 8, 1, noise) != 0)
            throw new InvalidDataException("Noiseless hand case failed.");
        noise[2] = -1;
        var noisy = ordinary with { Sigma = 0.5 };
        if (Simulate(noisy, 8, 0, noise) != 6 || Simulate(noisy, 8, 1, noise) != 6)
            throw new InvalidDataException("Early negative noise at the inclusive threshold must commit at tick 2 for both signs.");
    }

    internal static double[] GenerateNoise(int delay, int index)
    {
        string id = FormattableString.Invariant($"P-0012|{delay}|{index}");
        ulong state = BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
        var samples = new double[delay + Pulse.Length];
        for (int t = 0; t < samples.Length; t++)
        {
            double u = Uniform(ref state), v = Uniform(ref state);
            samples[t] = Math.Sqrt(-2 * Math.Log(u)) * Math.Cos(2 * Math.PI * v);
        }
        return samples;
    }

    private static double Uniform(ref ulong state)
    {
        unchecked
        {
            ulong z = state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return (((z ^ (z >> 31)) >> 12) + 0.5) / 4503599627370496.0;
        }
    }

    internal static double FamilywiseCriticalValue(int looks)
    {
        double targetCdf = (1 + Math.Pow(0.99, 1.0 / looks)) / 2;
        double low = 0, high = 6;
        for (int i = 0; i < 50; i++)
        {
            double mid = (low + high) / 2;
            if (NormalCdf(mid) < targetCdf) low = mid; else high = mid;
        }
        return (low + high) / 2;
    }

    // Composite Simpson integration of the standard normal density on [0, x].
    private static double NormalCdf(double x)
    {
        const int panels = 1024;
        double h = x / panels, sum = 1 + Math.Exp(-0.5 * x * x);
        for (int i = 1; i < panels; i++)
            sum += (i % 2 == 0 ? 2 : 4) * Math.Exp(-0.5 * (i * h) * (i * h));
        return 0.5 + h * sum / (3 * Math.Sqrt(2 * Math.PI));
    }

    internal static double[] Wilson(double rate)
    {
        const double z = 1.959963984540054;
        double d = 1 + z*z / Histories;
        double center = (rate + z*z / (2 * Histories)) / d;
        double half = z / d * Math.Sqrt(rate * (1 - rate) / Histories + z*z / (4.0 * Histories * Histories));
        return [rate == 0 ? 0 : Math.Max(0, center - half), rate == 1 ? 1 : Math.Min(1, center + half)];
    }

    private sealed record Condition(double Sigma, Channel Arm, bool Calibrated, double Threshold);
}
