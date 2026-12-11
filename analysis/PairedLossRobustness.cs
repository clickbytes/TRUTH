using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

const string protocol = "P-0044";
const string readinessDigest = "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed";
const string planningDigest = "9dc645d295898f9abaae12794a033d15a027186de88ac00f63b817b388a52434";
const ulong scenarioSeedBase = 202612110144UL;
const int replicates = 2048, maximumBlocks = 768, exactMaximum = 12, masks = 255;
const int byteGroups = maximumBlocks / 8, maxOutputBytes = 10 * 1024 * 1024;
const double alpha = .05, tolerance = 1e-10;
var elapsed = Stopwatch.StartNew();

if (args.Length != 4 || !int.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out int workers)
    || workers is < 1 or > 8)
    throw new ArgumentException("Supply P-0039, P-0040, a new output JSON path, and a worker limit from 1 through 8.");
if (File.Exists(args[2]))
    throw new IOException("The output JSON path must be unused.");
using var readiness = ReadLockedJson(args[0], readinessDigest);
using var planning = ReadLockedJson(args[1], planningDigest);
JsonElement ready = readiness.RootElement, plan = planning.RootElement;
int ceiling = ready.GetProperty("design").GetProperty("optimistic_disjoint_block_ceiling").GetInt32();
if (ready.GetProperty("protocol").GetString() != "P-0039" || plan.GetProperty("protocol").GetString() != "P-0040" ||
    plan.GetProperty("readinessInputSha256").GetString() != readinessDigest ||
    plan.GetProperty("referenceVisitBlockCeiling").GetInt32() != ceiling || ceiling != 2)
    throw new InvalidDataException("Unexpected source protocols, cross-source provenance or reference-visit ceiling.");

int[] blockCounts = [2, 6, 12, 24, 48, 96, 192, 384, maximumBlocks];
int[] thresholds = Enumerable.Range(0, maximumBlocks + 1).Select(MinimumPositiveCount).ToArray();
int[] prefixesByBlock = Enumerable.Repeat(-1, maximumBlocks + 1).ToArray();
int[] prefixesByByte = Enumerable.Repeat(-1, byteGroups + 1).ToArray();
for (int i = 0; i < blockCounts.Length; i++)
{
    prefixesByBlock[blockCounts[i]] = i;
    if (blockCounts[i] > exactMaximum)
        prefixesByByte[blockCounts[i] / 8] = i;
}

Scenario[] settings =
[
    new("gaussian_null", 0, .5, 100),
    new("mixture_null", 0, .5, 100, Variant.Mixture),
    new("leaked_reference", 0, .5, 100, Variant.Leak),
    new("different_bias", 0, .5, 100, Variant.Bias),
    new("central", .10, .5, 100),
    new("ideal_validator", .10, .5, 0),
    new("shared_arm_errors", .10, .9, 100),
    new("larger_gain", .20, .9, 100),
];

var rows = new LossRow[settings.Length * blockCounts.Length];
Parallel.For(0, settings.Length, new ParallelOptions { MaxDegreeOfParallelism = workers }, ordinal =>
{
    Scenario setting = settings[ordinal];
    double orthogonalScale = Math.Sqrt(1 - setting.Rho * setting.Rho), leakScale = Math.Sqrt(.75);
    // Stream IDs 2k and 2k+1 separate observation draws from random sign masks.
    var blocks = new NormalStream(scenarioSeedBase, 2 * ordinal);
    var patterns = new SplitMix64(scenarioSeedBase, 2 * ordinal + 1);
    var differences = new double[maximumBlocks];
    var halfTolerances = new double[blockCounts.Length];
    var totals = new Totals[blockCounts.Length];
    var signRejected = new bool[blockCounts.Length];
    var continuousRejected = new bool[blockCounts.Length];
    var sampledExtremes = new int[blockCounts.Length];
    var exactSubsetSums = new double[1 << exactMaximum];
    var byteSubsetSums = new double[byteGroups * 256];

    for (int replicate = 0; replicate < replicates; replicate++)
    {
        if ((replicate & 31) == 0 && elapsed.Elapsed >= TimeSpan.FromMinutes(5))
            throw new TimeoutException("P-0044 five-minute run cap reached.");
        int positiveCount = 0, tieCount = 0;
        double sumD = 0, sumAbsD = 0;
        for (int block = 1; block <= maximumBlocks; block++)
        {
            double x = blocks.NextNormal(), y = blocks.NextNormal(), z = blocks.NextNormal();
            double q = setting.Rho * x + orthogonalScale * y;
            double a = 100 * x, b = 100 * (1 - setting.Gain) * q, r = setting.ReferenceSdPpm * z;
            switch (setting.Change)
            {
                case Variant.Mixture:
                    double h = blocks.NextUniform() < .8 ? .75 : 2;
                    a *= h;
                    b *= h;
                    break;
                case Variant.Leak:
                    r = 100 * (.5 * q + leakScale * z);
                    break;
                case Variant.Bias:
                    b = 60 + 80 * q;
                    break;
            }
            double armA = a - r, armB = b - r;
            double d = armA * armA - armB * armB;
            differences[block - 1] = d;
            sumD += d;
            sumAbsD += Math.Abs(d);
            if (d > 0) positiveCount++;
            else if (d == 0) tieCount++;
            int prefix = prefixesByBlock[block];
            if (prefix < 0)
                continue;
            totals[prefix].SumD += sumD;
            totals[prefix].Ties += tieCount;
            signRejected[prefix] = positiveCount >= thresholds[block - tieCount];
            halfTolerances[prefix] = .5 * tolerance * Math.Max(1, sumAbsD);
        }

        BuildSubsetSums(differences.AsSpan(0, exactMaximum), exactSubsetSums);
        for (int i = 0; blockCounts[i] <= exactMaximum; i++)
        {
            int size = 1 << blockCounts[i];
            int extreme = 0;
            for (int mask = 0; mask < size; mask++)
                if (exactSubsetSums[mask] <= halfTolerances[i])
                    extreme++;
            continuousRejected[i] = (double)extreme / size <= alpha;
        }

        // A whole-block sign flip subtracts twice the flipped-subset sum from the statistic.
        // Compare that subset sum to half the tolerance, avoiding a cancellation of large totals.
        for (int group = 0; group < byteGroups; group++)
            BuildSubsetSums(differences.AsSpan(group * 8, 8), byteSubsetSums.AsSpan(group * 256, 256));
        Array.Clear(sampledExtremes);
        for (int draw = 0; draw < masks; draw++)
        {
            double subtotal = 0;
            int group = 0;
            // Every pattern is independently drawn; its prefixes are uniform for all larger n.
            for (int word = 0; word < byteGroups / 8; word++)
            {
                ulong bits = patterns.NextWord();
                for (int piece = 0; piece < 8; piece++)
                {
                    subtotal += byteSubsetSums[group * 256 + (byte)bits];
                    group++;
                    bits >>= 8;
                    int prefix = prefixesByByte[group];
                    if (prefix >= 0 && subtotal <= halfTolerances[prefix])
                        sampledExtremes[prefix]++;
                }
            }
        }

        for (int i = 0; i < blockCounts.Length; i++)
        {
            if (blockCounts[i] > exactMaximum)
                continuousRejected[i] = (1.0 + sampledExtremes[i]) / (masks + 1) <= alpha;
            ref Totals tally = ref totals[i];
            if (signRejected[i]) tally.SignRejections++;
            if (continuousRejected[i]) tally.ContinuousRejections++;
            if (signRejected[i] && continuousRejected[i]) tally.BothRejections++;
        }
    }

    for (int i = 0; i < blockCounts.Length; i++)
    {
        int count = blockCounts[i];
        Totals tally = totals[i];
        rows[ordinal * blockCounts.Length + i] = new(setting.Id, count, tally.SumD / ((long)replicates * count),
            tally.SignRejections, tally.ContinuousRejections, tally.Ties, tally.BothRejections,
            tally.SignRejections - tally.BothRejections, tally.ContinuousRejections - tally.BothRejections);
    }
});

double[][] fixtureInputs = [[1, 2, 3, 4], [0, 0, 0], [-1, 2, 3], [1, -1, 2, -2]];
var fixtures = fixtureInputs.Select(values =>
{
    var sums = new double[1 << values.Length];
    BuildSubsetSums(values, sums);
    double halfTolerance = .5 * tolerance * Math.Max(1, values.Sum(Math.Abs));
    return new ExactFixture(values, sums.Count(sum => sum <= halfTolerance) / (double)sums.Length);
}).ToArray();
var result = new LossRun(protocol, "synthetic planning", readinessDigest, planningDigest, ceiling,
    scenarioSeedBase, replicates, masks, rows, fixtures);
var format = new LossJson(new JsonSerializerOptions(LossJson.Default.Options) { NewLine = "\n" });
byte[] body = JsonSerializer.SerializeToUtf8Bytes(result, format.LossRun);
if (body.Length + 1 > maxOutputBytes)
    throw new InvalidOperationException("P-0044 output budget exceeded.");
if (elapsed.Elapsed >= TimeSpan.FromMinutes(5))
    throw new TimeoutException("P-0044 five-minute run cap reached.");
using var output = File.Open(args[2], FileMode.CreateNew);
output.Write(body);
output.WriteByte(10);

static void BuildSubsetSums(ReadOnlySpan<double> differences, Span<double> sums)
{
    sums[0] = 0;
    for (int bit = 0; bit < differences.Length; bit++)
    {
        int half = 1 << bit;
        double d = differences[bit];
        for (int lower = 0; lower < half; lower++)
            sums[half + lower] = sums[lower] + d;
    }
}

static int MinimumPositiveCount(int n)
{
    double mass = Math.ScaleB(1, -n);
    double tail = 0;
    int minimum = n + 1;
    for (int k = n; k >= 0; k--)
    {
        tail += mass;
        if (tail > alpha) break;
        minimum = k;
        mass *= (double)k / (n - k + 1);
    }
    return minimum;
}

static JsonDocument ReadLockedJson(string path, string expected)
{
    byte[] bytes = File.ReadAllBytes(path);
    if (!StringComparer.Ordinal.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), expected))
        throw new InvalidDataException("Input does not match the digest frozen in P-0044.");
    return JsonDocument.Parse(bytes);
}

struct SplitMix64(ulong seedBase, int streamId)
{
    const ulong Increment = 0x9E3779B97F4A7C15UL;
    ulong state = Mix(unchecked(seedBase + Increment * ((ulong)streamId + 1)));

    public ulong NextWord()
    {
        state = unchecked(state + Increment);
        return Mix(state);
    }

    static ulong Mix(ulong value)
    {
        value = unchecked((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL);
        value = unchecked((value ^ (value >> 27)) * 0x94D049BB133111EBUL);
        return value ^ (value >> 31);
    }
}

// Midpoints of 52-bit cells give open-interval uniforms. Box–Muller returns cosine then sine.
struct NormalStream(ulong seedBase, int streamId)
{
    const double Unit52 = 1.0 / (1UL << 52);
    SplitMix64 words = new(seedBase, streamId);
    bool cached;
    double spare;

    public double NextUniform() => ((words.NextWord() >> 12) + .5) * Unit52;

    public double NextNormal()
    {
        if (cached)
        {
            cached = false;
            return spare;
        }
        double radius = Math.Sqrt(-2 * Math.Log(NextUniform()));
        var (sin, cos) = Math.SinCos(2 * Math.PI * NextUniform());
        spare = radius * sin;
        cached = true;
        return radius * cos;
    }
}

enum Variant { Plain, Mixture, Leak, Bias }
record Scenario(string Id, double Gain, double Rho, double ReferenceSdPpm, Variant Change = Variant.Plain);
struct Totals
{
    public double SumD;
    public long Ties;
    public int SignRejections, ContinuousRejections, BothRejections;
}
record LossRow(string Id, int Blocks, double MeanD, int SignRejections, int ContinuousRejections, long Ties,
    int BothRejections, int SignOnlyRejections, int ContinuousOnlyRejections);
record ExactFixture(double[] Differences, double P);
record LossRun(string Protocol, string Evidence, string ReadinessSha256, string PlanningSha256, int RealCohortCeiling,
    ulong ScenarioSeedBase, int Replicates, int MonteCarloPermutationCount, LossRow[] Rows, ExactFixture[] Fixtures);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(LossRun))]
partial class LossJson : JsonSerializerContext;
