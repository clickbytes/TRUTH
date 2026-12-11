using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 3)
    throw new ArgumentException("Supply the local visit directory, P-0020 audit manifest and an unused output path.");

using var manifest = JsonDocument.Parse(File.ReadAllBytes(args[1]));
if (manifest.RootElement.GetProperty("protocol").GetString() != "P-0020")
    throw new InvalidDataException("A P-0020 observation audit is required.");
var visits = new Dictionary<int, Bin[]>();
foreach (var entry in manifest.RootElement.GetProperty("visits").EnumerateArray())
{
    int number = entry.GetProperty("number").GetInt32();
    byte[] bytes = File.ReadAllBytes(Path.Combine(args[0], $"visit{number}.txt"));
    if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != entry.GetProperty("sha256").GetString())
        throw new InvalidDataException($"Visit {number} failed its P-0020 checksum.");
    var bins = Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Where(line => !string.IsNullOrWhiteSpace(line) && !line.TrimStart().StartsWith('#'))
        .Select(line =>
        {
            double[] fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(field => double.Parse(field, CultureInfo.InvariantCulture)).ToArray();
            if (fields.Length != 5 || !fields.All(double.IsFinite) || fields[4] <= 0)
                throw new InvalidDataException($"Invalid bin from visit {number}.");
            return new Bin(fields[0], fields[1], fields[2], fields[3], fields[4]);
        }).ToArray();
    if (!visits.TryAdd(number, bins))
        throw new InvalidDataException($"Duplicate visit {number}.");
}
if (visits.Count != 4 || Enumerable.Range(1, 4).Any(number => !visits.ContainsKey(number)))
    throw new InvalidDataException("Expected all four P-0020 visits.");

(double Lower, double Upper)[] windows = [(2.20, 2.50), (3.15, 3.55)];
var comparisons = new List<Diagnostic>();
foreach (int first in new[] { 1, 3 })
    foreach ((double lower, double upper) in windows)
        comparisons.Add(Compare(first, lower, upper));

double statistic = comparisons.Sum(result => result.ChiSquared);
int degrees = comparisons.Sum(result => result.DegreesOfFreedom);
if (degrees <= 0 || degrees % 2 != 0)
    throw new InvalidDataException("Expected positive, even total degrees of freedom for the analytic tail.");
double term = 1, sum = 1;
for (int k = 1; k < degrees / 2; k++)
{
    term *= statistic / (2 * k);
    sum += term;
}
double tail = Math.Exp(-statistic / 2) * sum;
using var output = File.Open(args[2], FileMode.CreateNew);
var format = new RepeatabilityJson(new JsonSerializerOptions(RepeatabilityJson.Default.Options) { NewLine = "\n" });
JsonSerializer.Serialize(output, new Report("P-0033", "published visit depths", comparisons, statistic, degrees, tail,
    tail < .01), format.Report);
output.WriteByte(10);

Diagnostic Compare(int first, double lower, double upper)
{
    var a = Window(visits[first], lower, upper);
    var b = Window(visits[first + 1], lower, upper);
    if (a.Length != b.Length || a.Length < 3)
        throw new InvalidDataException($"Windows for visits {first} and {first + 1} have incompatible sizes.");
    var points = a.Zip(b, (left, right) =>
    {
        if (left.Centre != right.Centre || left.LowerWidth != right.LowerWidth || left.UpperWidth != right.UpperWidth)
            throw new InvalidDataException($"Matched grids differ for visits {first} and {first + 1}.");
        return new Point(left.Centre - (lower + upper) / 2, left.Depth - right.Depth,
            1 / (left.Error * left.Error + right.Error * right.Error));
    }).ToArray();
    double weight = points.Sum(point => point.Weight);
    double xMean = points.Sum(point => point.Weight * point.X) / weight;
    double yMean = points.Sum(point => point.Weight * point.Y) / weight;
    double variance = points.Sum(point => point.Weight * Math.Pow(point.X - xMean, 2));
    if (variance == 0) throw new InvalidDataException("Insufficient variation within the spectral band.");
    double slope = points.Sum(point => point.Weight * (point.X - xMean) * (point.Y - yMean)) / variance;
    double intercept = yMean - slope * xMean;
    var squares = points.Select(point => Math.Pow(point.Y - (intercept + slope * point.X), 2)).ToArray();
    double chiSquared = points.Zip(squares, (point, square) => point.Weight * square).Sum();
    return new(first, first + 1, lower, upper, points.Length, intercept, slope, Math.Sqrt(squares.Average()), chiSquared,
        points.Length - 2);
}

static Bin[] Window(Bin[] bins, double lower, double upper) =>
    bins.Where(bin => bin.Centre >= lower && bin.Centre <= upper).ToArray();

record Bin(double Centre, double LowerWidth, double UpperWidth, double Depth, double Error);
record Point(double X, double Y, double Weight);
record Diagnostic(int FirstVisit, int SecondVisit, double LowerMicrometres, double UpperMicrometres, int Bins,
    double InterceptPpm, double SlopePpmPerMicrometre, double UnweightedResidualRmsPpm, double ChiSquared,
    int DegreesOfFreedom);
record Report(string Protocol, string InputEvidence, IReadOnlyList<Diagnostic> Comparisons, double TotalChiSquared,
    int TotalDegreesOfFreedom, double ReferenceUpperTail, bool RejectsDiagonalReference);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Report))]
partial class RepeatabilityJson : JsonSerializerContext;
