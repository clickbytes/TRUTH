using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 3)
    throw new ArgumentException("Supply the local visit directory, P-0020 audit manifest and an unused output prefix.");

using var manifest = JsonDocument.Parse(File.ReadAllBytes(args[1]));
if (manifest.RootElement.GetProperty("protocol").GetString() != "P-0020")
    throw new InvalidDataException("A P-0020 observation audit is required.");
var errors = new List<double>();
int nextVisit = 1;
foreach (var entry in manifest.RootElement.GetProperty("visits").EnumerateArray())
{
    int number = entry.GetProperty("number").GetInt32();
    if (number != nextVisit++) throw new InvalidDataException("Unexpected visit order.");
    byte[] bytes = File.ReadAllBytes(Path.Combine(args[0], $"visit{number}.txt"));
    if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != entry.GetProperty("sha256").GetString())
        throw new InvalidDataException($"Visit {number} differs from P-0020.");
    int initialCount = errors.Count;
    foreach (string line in Encoding.UTF8.GetString(bytes).Split('\n'))
    {
        string value = line.Trim();
        if (value.Length == 0 || value.StartsWith('#')) continue;
        var fields = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5) throw new InvalidDataException($"Invalid row in visit {number}.");
        double wave = double.Parse(fields[0], CultureInfo.InvariantCulture);
        if (wave is < 3.15 or > 3.55) continue;
        double sigma = double.Parse(fields[4], CultureInfo.InvariantCulture);
        if (!double.IsFinite(sigma) || sigma <= 0) throw new InvalidDataException($"Invalid error in visit {number}.");
        errors.Add(sigma);
    }
    if (errors.Count - initialCount != 4) throw new InvalidDataException($"Expected four bins in visit {number}.");
}
if (nextVisit != 5) throw new InvalidDataException("Expected all four visits.");
errors.Sort();
double scalePpm = (errors[7] + errors[8]) / 2;

double[] stellarToReadout = [.5, 1, 2, 3], proxyToReadout = [.5, 1, 2];
double[] repeatCorrelations = [0, .5], proxyCorrelations = [.4, .6, .8, 1], biasToReadout = [0, .25, .5];
var rows = new List<Scenario>();
var thresholds = new List<Threshold>();
foreach (double q in stellarToReadout)
    foreach (double b in proxyToReadout)
        foreach (double r in repeatCorrelations)
        {
            double q2 = q * q;
            double proxyVariance = q2 + b * b;
            double repeatVariance = (1 + q2 * (1 + r)) / 2;
            double critical = Math.Sqrt((1 + q2 - repeatVariance) * proxyVariance) / q2;
            thresholds.Add(new(q, b, r, critical, critical < 1));
            foreach (double c in proxyCorrelations)
                foreach (double bias in biasToReadout)
                {
                    double weight = c * q2 / proxyVariance;
                    double rmsProxy = Math.Sqrt(1 + q2 - weight * c * q2 + Math.Pow(weight * bias, 2));
                    double rmsRepeat = Math.Sqrt(repeatVariance);
                    rows.Add(new(q, b, r, c, bias, rmsRepeat * scalePpm, rmsProxy * scalePpm));
                }
        }

using (var csv = new StreamWriter(File.Open(args[2] + ".csv", FileMode.CreateNew), new UTF8Encoding(false)) { NewLine = "\n" })
{
    csv.WriteLine("stellar_to_readout,proxy_to_readout,repeat_correlation,proxy_correlation,offset_to_readout,repeat_rms_ppm,proxy_rms_ppm");
    foreach (var row in rows)
        csv.WriteLine(FormattableString.Invariant(
            $"{row.StellarToReadout:R},{row.ProxyToReadout:R},{row.RepeatCorrelation:R},{row.ProxyCorrelation:R},{row.OffsetToReadout:R},{row.RepeatRmsPpm:R},{row.ProxyRmsPpm:R}"));
}
var examples = rows.Where(row => row is { StellarToReadout: 3, ProxyToReadout: 1, RepeatCorrelation: 0, ProxyCorrelation: .8 })
    .Select(row => new Example(row.OffsetToReadout, row.RepeatRmsPpm, row.ProxyRmsPpm,
        row.RepeatRmsPpm - row.ProxyRmsPpm, 1 - row.ProxyRmsPpm / row.RepeatRmsPpm)).ToArray();
using var json = File.Open(args[2] + ".json", FileMode.CreateNew);
var format = new ProxyJson(new JsonSerializerOptions(ProxyJson.Default.Options) { NewLine = "\n" });
JsonSerializer.Serialize(json, new Report("P-0036", "illustrative planning model", scalePpm, errors.Count, rows.Count,
    rows.Count(row => row.ProxyRmsPpm < row.RepeatRmsPpm), thresholds, examples), format.Report);
json.WriteByte(10);

record Scenario(double StellarToReadout, double ProxyToReadout, double RepeatCorrelation, double ProxyCorrelation,
    double OffsetToReadout, double RepeatRmsPpm, double ProxyRmsPpm);
record Threshold(double StellarToReadout, double ProxyToReadout, double RepeatCorrelation,
    double MinimumProxyCorrelation, bool ImprovementPossible);
record Example(double OffsetToReadout, double RepeatRmsPpm, double ProxyRmsPpm, double GainPpm, double RelativeGain);
record Report(string Protocol, string Evidence, double ReadoutScalePpm, int MeasuredErrors,
    int ScenarioCount, int ProxyImprovementCount, List<Threshold> ZeroOffsetBreakEven, Example[] Illustration);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Report))]
partial class ProxyJson : JsonSerializerContext;
