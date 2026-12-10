using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length != 1) throw new ArgumentException("Supply the corrected benchmark JSON or its .gz archive.");
using var file = File.OpenRead(args[0]);
using Stream input = args[0].EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(file, CompressionMode.Decompress) : file;
using var document = JsonDocument.Parse(input);
var root = document.RootElement;
int[] limits = [1, 2, 4, 8, 12, 16], pattern = [0, 1, 5, 2, 4, 3];
var warm = root.GetProperty("warmups").EnumerateArray().ToArray();
var measured = root.GetProperty("measured").EnumerateArray().ToArray();
if (!warm.Select(Cap).SequenceEqual(limits) || measured.Length != 72 || root.GetProperty("executionCount").GetInt32() != 78)
    throw new InvalidDataException("A complete six-cap campaign is required.");
using var archive = new GZipStream(File.OpenRead("results/P-0014/trials.csv.gz"), CompressionMode.Decompress);
string csv = Convert.ToHexStringLower(SHA256.HashData(archive));
string summary = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes("results/P-0014/summary.json")));
foreach (var entry in warm.Concat(measured))
{
    if (!entry.GetProperty("validationPassed").GetBoolean() || entry.GetProperty("exitCode").GetInt32() != 0 ||
        entry.GetProperty("decodedCsvRows").GetInt32() != 10240 || entry.GetProperty("decodedCsvSha256").GetString() != csv ||
        entry.GetProperty("summarySha256").GetString() != summary || !(Time(entry) > 0) || !double.IsFinite(Time(entry)))
        throw new InvalidDataException("A scientific output or timing does not match the registered workload.");
}
for (int i = 0; i < measured.Length; i++)
{
    var entry = measured[i];
    int round = i / 6, pos = i % 6;
    if (entry.GetProperty("round").GetInt32() != round || entry.GetProperty("position").GetInt32() != pos ||
        Cap(entry) != limits[(pattern[pos] + round) % 6])
        throw new InvalidDataException($"Unregistered worker order at round {round}, position {pos}.");
}
var stats = root.GetProperty("perCap").EnumerateArray().ToDictionary(Cap);
var medians = new Dictionary<int,double>();
foreach (int limit in limits)
{
    var rows = measured.Where(x => Cap(x) == limit).ToArray();
    double median = Median(rows.Select(Time));
    var speedups = rows.Select(row =>
    {
        int r = row.GetProperty("round").GetInt32();
        return Time(measured.Single(other => Cap(other) == 1 && other.GetProperty("round").GetInt32() == r)) / Time(row);
    });
    var s = stats[limit];
    if (Math.Abs(s.GetProperty("medianWallSeconds").GetDouble() - median) > 1e-10 ||
        Math.Abs(s.GetProperty("medianWithinRoundSpeedupOverOneWorker").GetDouble() - Median(speedups)) > 1e-10)
        throw new InvalidDataException($"Median or paired speedup mismatch at cap {limit}.");
    medians.Add(limit, median);
}
double fastest = medians.Values.Min();
int chosen = limits.First(c => medians[c] <= 1.03 * fastest);
if (chosen != root.GetProperty("smallestCapWithinThreePercentOfFastestMedian").GetInt32())
    throw new InvalidDataException("Worker recommendation mismatch.");
Console.WriteLine($"PASS 78 verified executions, 12 registered orders, six paired medians; selected cap {chosen}.");
static int Cap(JsonElement e) => e.GetProperty("workers").GetInt32();
static double Time(JsonElement e) => e.GetProperty("wallSeconds").GetDouble();
static double Median(IEnumerable<double> observations)
{
    double[] sorted = observations.Order().ToArray();
    if (sorted.Length != 12) throw new InvalidDataException("Expected 12 paired observations.");
    return (sorted[5] + sorted[6]) / 2;
}
