using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 3)
    throw new ArgumentException("Supply the local visit directory, the locked P-0020 audit and an unused output path.");

const double threshold = 2.326347874040841 + 1.2815515655446004;
using var manifest = JsonDocument.Parse(File.ReadAllBytes(args[1]));
if (manifest.RootElement.GetProperty("protocol").GetString() != "P-0020")
    throw new InvalidDataException("A P-0020 observation audit is required.");
var visits = new List<Visit>();
foreach (var entry in manifest.RootElement.GetProperty("visits").EnumerateArray())
{
    int number = entry.GetProperty("number").GetInt32();
    byte[] bytes = File.ReadAllBytes(Path.Combine(args[0], $"visit{number}.txt"));
    var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
    if (sha256 != entry.GetProperty("sha256").GetString())
        throw new InvalidDataException($"Visit {number} failed its checksum.");

    var bins = Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Where(line => !line.TrimStart().StartsWith('#') && !string.IsNullOrWhiteSpace(line))
        .Select(line =>
        {
            string[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return new Bin(double.Parse(fields[0], CultureInfo.InvariantCulture),
                double.Parse(fields[4], CultureInfo.InvariantCulture));
        })
        .Where(bin => bin.Centre is >= 2.8 and <= 3.8).ToArray();
    if (bins.Length < 4 || bins.Any(bin => !double.IsFinite(bin.Error) || bin.Error <= 0))
        throw new InvalidDataException($"Visit {number} has insufficient valid bins.");
    visits.Add(new(number, bins));
}
if (!visits.Select(visit => visit.Number).SequenceEqual(Enumerable.Range(1, 4)))
    throw new InvalidDataException("Expected all four visits in order.");
double[] correlations = [0, .4, .8];
var scenarios = correlations.Select(rho =>
{
    var rows = visits.Select(visit =>
    {
        double info = Information(visit.Bins, rho);
        return new VisitResult(visit.Number, visit.Bins.Length, info, threshold / Math.Sqrt(info));
    }).ToArray();
    return new Scenario(rho, rows, threshold / Math.Sqrt(rows.Sum(row => row.FisherPerPpmSquared)));
}).ToArray();
double worst = scenarios.Max(scenario => scenario.PooledThresholdPpm);
using var output = File.Open(args[2], FileMode.CreateNew);
JsonSerializer.Serialize(output, new Report("P-0025", scenarios, worst, worst <= 100), new SensitivityJson(new JsonSerializerOptions(SensitivityJson.Default.Options) { NewLine = "\n" }).Report);
output.WriteByte(10);

static double Information(Bin[] bins, double rho)
{
    double[] constant = Whiten(_ => 1);
    double[] slope = Whiten(bin => bin.Centre - 3.3);
    double[] template = Whiten(bin => Math.Exp(-.5 * Math.Pow((bin.Centre - 3.3) / .12, 2)));
    ProjectOut(slope, constant);
    ProjectOut(template, constant);
    ProjectOut(template, slope);
    return Dot(template, template);

    double[] Whiten(Func<Bin, double> f)
    {
        var standardized = bins.Select(bin => f(bin) / bin.Error).ToArray();
        var result = new double[bins.Length];
        result[0] = standardized[0];
        for (int i = 1; i < result.Length; i++)
            result[i] = (standardized[i] - rho * standardized[i - 1]) / Math.Sqrt(1 - rho * rho);
        return result;
    }
}

static void ProjectOut(double[] target, double[] direction)
{
    double coefficient = Dot(target, direction) / Dot(direction, direction);
    for (int i = 0; i < target.Length; i++)
        target[i] -= coefficient * direction[i];
}

static double Dot(double[] a, double[] b) => a.Zip(b, (x, y) => x * y).Sum();

record Bin(double Centre, double Error);
record Visit(int Number, Bin[] Bins);
record VisitResult(int Number, int Bins, double FisherPerPpmSquared, double ThresholdPpm);
record Scenario(double Rho, VisitResult[] Visits, double PooledThresholdPpm);
record Report(string Protocol, Scenario[] Scenarios, double WorstPooledThresholdPpm, bool Meets100PpmGate);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Report))]
partial class SensitivityJson : JsonSerializerContext;
