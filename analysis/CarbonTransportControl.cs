using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 1)
    throw new ArgumentException("Supply an unused JSON output path.");

const int seeds = 8192, steps = 8, channels = 3;
const double sigma = .08;
var conversion = new List<Step>();
var exchange = new List<Step>();
var import = new List<Step>();
double neutral = 1, co = .2;
for (int i = 0; i < steps; i++)
{
    double transfer = .15 * neutral;
    neutral -= transfer;
    co += transfer;
    conversion.Add(new(i + 1, neutral, co, transfer, 0, 0));
    exchange.Add(new(i + 1, neutral, co, 0, transfer, transfer));
    import.Add(new(i + 1, 1, co, 0, transfer, 0));
}
foreach (var trace in new[] { conversion, exchange, import })
{
    double total = 1.2;
    foreach (var step in trace)
    {
        total += step.ImportCo - step.ExportNeutral;
        if (Math.Abs(total - step.Neutral - step.Co) > 1e-12)
            throw new InvalidDataException("Carbon balance did not close.");
    }
}

int[][] setups = [[1], [0, 1], [0, 1, 2]];
var noise = new double[seeds, steps, channels];
for (int seed = 0; seed < seeds; seed++)
{
    ulong state = (ulong)seed + 1;
    for (int step = 0; step < steps; step++)
        for (int channel = 0; channel < channels; channel++)
            noise[seed, step, channel] = Gaussian(ref state);
}
var pairs = new[] { ("conversion-exchange", exchange), ("conversion-import", import) };
var comparisons = new List<Comparison>();
foreach (var pair in pairs)
    foreach (int[] setup in setups)
        comparisons.Add(Evaluate(pair.Item1, pair.Item2, setup));

bool pass = comparisons[0].Accuracy == .5 && comparisons[1].Accuracy == .5 &&
    comparisons[3].Accuracy == .5 && comparisons[2].Lower95 > .90;
using var output = File.Open(args[0], FileMode.CreateNew);
var format = new TransportJson(new JsonSerializerOptions(TransportJson.Default.Options) { NewLine = "\n" });
JsonSerializer.Serialize(output, new Report("P-0026", seeds, sigma, conversion, exchange, import, comparisons, pass),
    format.Report);
output.WriteByte(10);

Comparison Evaluate(string name, List<Step> alternative, int[] setup)
{
    double[][] delta = conversion.Zip(alternative, (a, b) => new[]
    {
        (b.Neutral - a.Neutral) / sigma,
        (b.Co - a.Co) / sigma,
        (b.ImportCo - a.ImportCo) / sigma
    }).ToArray();
    double squaredSeparation = 0;
    foreach (var values in delta)
        foreach (int channel in setup)
            squaredSeparation += values[channel] * values[channel];
    double[] rates = new double[seeds];
    for (int seed = 0; seed < seeds; seed++)
    {
        double noiseProjection = 0;
        for (int step = 0; step < steps; step++)
            foreach (int channel in setup)
                noiseProjection += noise[seed, step, channel] * delta[step][channel];
        double midpoint = squaredSeparation / 2;
        rates[seed] = (Credit(midpoint - noiseProjection) + Credit(midpoint + noiseProjection)) / 2;
    }
    double mean = rates.Average();
    double se = Math.Sqrt(rates.Sum(rate => (rate - mean) * (rate - mean)) / ((seeds - 1.0) * seeds));
    return new(name, setup, Math.Sqrt(squaredSeparation), mean, mean - 1.96 * se, mean + 1.96 * se);
}

static double Credit(double margin) => margin > 0 ? 1 : margin < 0 ? 0 : .5;

static double Gaussian(ref ulong state) =>
    Math.Sqrt(-2 * Math.Log(1 - Uniform(ref state))) * Math.Cos(2 * Math.PI * Uniform(ref state));

static double Uniform(ref ulong state)
{
    ulong value = unchecked(state += 0x9E3779B97F4A7C15UL);
    value = unchecked((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL);
    value = unchecked((value ^ (value >> 27)) * 0x94D049BB133111EBUL);
    return ((value ^ (value >> 31)) >> 11) * (1.0 / (1UL << 53));
}

record Step(int Index, double Neutral, double Co, double Conversion, double ImportCo, double ExportNeutral);
record Comparison(string Pair, int[] Channels, double Separation, double Accuracy, double Lower95, double Upper95);
record Report(string Protocol, int Seeds, double Sigma, List<Step> Conversion, List<Step> Exchange,
    List<Step> Imports, List<Comparison> Comparisons, bool Passed);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Report))]
partial class TransportJson : JsonSerializerContext;
