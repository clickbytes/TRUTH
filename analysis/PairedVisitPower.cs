using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

const string protocol = "P-0040";
const string readinessDigest = "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed";
const ulong scenarioSeedBase = 202612110140UL;
const int replicates = 4096;
const int maximumBlocks = 768;
const int maximumOutputBytes = 10 * 1024 * 1024;
const double alpha = .05;
var elapsed = Stopwatch.StartNew();

if (args.Length != 3 || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out int workers)
    || workers is < 1 or > 8)
    throw new ArgumentException("Supply the readiness JSON, a new output JSON path, and a worker limit from 1 through 8.");
if (File.Exists(args[1]))
    throw new IOException("The output JSON path must be unused.");

byte[] readinessBytes = File.ReadAllBytes(args[0]);
string observedDigest = Convert.ToHexStringLower(SHA256.HashData(readinessBytes));
if (!StringComparer.Ordinal.Equals(observedDigest, readinessDigest))
    throw new InvalidDataException("Input does not match the P-0039 readiness digest frozen in P-0040.");
using var readiness = JsonDocument.Parse(readinessBytes);
JsonElement root = readiness.RootElement;
int ceiling = root.GetProperty("design").GetProperty("optimistic_disjoint_block_ceiling").GetInt32();
if (root.GetProperty("protocol").GetString() != "P-0039" || ceiling != 2)
    throw new InvalidDataException("Unexpected source protocol or optimistic disjoint-block ceiling.");

double[] gains = [0, .05, .10, .20];
double[] correlations = [0, .50, .90];
double[] referenceScales = [0, 100];
bool[] heterogeneity = [false, true];
int[] blockCounts = [2, 6, 12, 24, 48, 96, 192, 384, maximumBlocks];
int[] thresholds = Enumerable.Range(0, maximumBlocks + 1).Select(MinimumPositiveCount).ToArray();
var settings = (
    from gain in gains
    from rho in correlations
    from referenceSd in referenceScales
    from heterogeneous in heterogeneity
    select (gain, rho, referenceSd, heterogeneous)).ToArray();

// Each ordinal owns its PRNG stream and output slot. Summation always proceeds in experiment/block order.
var results = new PowerRow[settings.Length * blockCounts.Length];
Parallel.For(0, settings.Length, new ParallelOptions { MaxDegreeOfParallelism = workers }, ordinal =>
{
    var (gain, rho, referenceSd, heterogeneous) = settings[ordinal];
    double orthogonalScale = Math.Sqrt(1 - rho * rho);
    var random = new NormalStream(scenarioSeedBase, ordinal);
    var rejectionCounts = new int[blockCounts.Length];
    var sumsD = new double[blockCounts.Length];
    var tiedCounts = new long[blockCounts.Length];

    for (int replicate = 0; replicate < replicates; replicate++)
    {
        if ((replicate & 63) == 0 && elapsed.Elapsed >= TimeSpan.FromMinutes(5))
            throw new TimeoutException("P-0040 five-minute run cap reached.");
        int positiveCount = 0, tieCount = 0, nextPrefix = 0;
        double sumD = 0;
        for (int block = 1; block <= maximumBlocks; block++)
        {
            double h = !heterogeneous ? 1 : (block & 1) != 0 ? .75 : 1.25;
            double aNormal = random.NextNormal();
            double bNormal = random.NextNormal();
            double z = referenceSd * random.NextNormal();
            double a = 100 * h * aNormal;
            double b = 100 * h * (1 - gain) * (rho * aNormal + orthogonalScale * bNormal);
            double aError = a - z, bError = b - z;
            double d = aError * aError - bError * bError;
            sumD += d;
            if (d > 0) positiveCount++;
            else if (d == 0) tieCount++;
            if (block != blockCounts[nextPrefix])
                continue;
            if (positiveCount >= thresholds[block - tieCount])
                rejectionCounts[nextPrefix]++;
            tiedCounts[nextPrefix] += tieCount;
            sumsD[nextPrefix] += sumD;
            nextPrefix++;
        }
    }

    for (int i = 0; i < blockCounts.Length; i++)
    {
        int blocks = blockCounts[i];
        results[ordinal * blockCounts.Length + i] = new(
            gain, rho, referenceSd, heterogeneous, blocks, rejectionCounts[i], replicates,
            sumsD[i] / ((long)replicates * blocks), tiedCounts[i], thresholds[blocks]);
    }
});

var report = new PowerRun(protocol, "synthetic planning", readinessDigest, ceiling, scenarioSeedBase, replicates, results);
var format = new PowerJson(new JsonSerializerOptions(PowerJson.Default.Options) { NewLine = "\n" });
byte[] body = JsonSerializer.SerializeToUtf8Bytes(report, format.PowerRun);
if (body.Length + 1 > maximumOutputBytes)
    throw new InvalidOperationException("P-0040 output budget exceeded.");
if (elapsed.Elapsed >= TimeSpan.FromMinutes(5))
    throw new TimeoutException("P-0040 five-minute run cap reached.");
using var output = File.Open(args[1], FileMode.CreateNew);
output.Write(body);
output.WriteByte(10);

static int MinimumPositiveCount(int n)
{
    // Sum Pr(K >= k) from K=n downward. Math.ScaleB is exact for all registered n.
    double mass = Math.ScaleB(1, -n);
    double tail = 0;
    int minimum = n + 1; // No rejection can occur when even K=n has tail > alpha.
    for (int k = n; k >= 0; k--)
    {
        tail += mass;
        if (tail > alpha)
            break;
        minimum = k;
        mass *= (double)k / (n - k + 1);
    }
    return minimum;
}

// SplitMix64 state = Mix(base seed + golden-ratio increment * (one-based ordinal)).
// Each word advances the state once. Open uniforms are the midpoint of a 52-bit uniform cell.
// Box–Muller consumes two uniforms and returns the cosine variate, then the cached sine variate.
struct NormalStream(ulong seedBase, int ordinal)
{
    const ulong Increment = 0x9E3779B97F4A7C15UL;
    const double Unit52 = 1.0 / (1UL << 52);
    ulong state = Mix(unchecked(seedBase + Increment * ((ulong)ordinal + 1)));
    bool cached;
    double spare;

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

    double NextUniform()
    {
        state = unchecked(state + Increment);
        return ((Mix(state) >> 12) + .5) * Unit52;
    }

    static ulong Mix(ulong value)
    {
        value = unchecked((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL);
        value = unchecked((value ^ (value >> 27)) * 0x94D049BB133111EBUL);
        return value ^ (value >> 31);
    }
}

record PowerRun(string Protocol, string Evidence, string ReadinessSha256, int RealCohortCeiling,
    ulong ScenarioSeedBase, int Replicates, PowerRow[] Rows);
record PowerRow(double Gain, double Rho, double ReferenceSdPpm, bool Heterogeneous, int Blocks,
    int Rejections, int ExperimentCount, double MeanD, long Ties, int NoTieThreshold);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(PowerRun))]
partial class PowerJson : JsonSerializerContext;
