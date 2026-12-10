#:property PublishAot=false
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length is not (3 or 4) || !int.TryParse(args[2], out int workers) || workers is < 1 or > 16)
    throw new ArgumentException("LineRecovery <spectrum.json> <new directory> <workers 1..16> [independent-reference.json]");
const int histories = 1024;
const double midpoint = 6585, fwhm = 2.5;
const string inputHash = "a7a6b21c375dd5c8f295a8971bcd835572f696ba2af0e51cb7077e64bb48634b";
string input = File.ReadAllText(args[0]).ReplaceLineEndings("\n");
if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input))) != inputHash)
    throw new InvalidDataException("Archived spectrum differs from the protocol input.");
using var doc = JsonDocument.Parse(input);
var window = doc.RootElement.GetProperty("channels").EnumerateArray().Where(c =>
    c.GetProperty("wavelengthAngstromAir").GetDouble() is >= 6578.75 and <= 6591.25).ToArray();
double[] lambda = window.Select(c => c.GetProperty("wavelengthAngstromAir").GetDouble()).ToArray();
if (!lambda.SequenceEqual(Enumerable.Range(0, 11).Select(i => 6578.75 + 1.25*i))) throw new InvalidDataException("Channel grid changed.");
double[] background = window.Select(c => c.GetProperty("summedData").GetDouble()).ToArray();
double[] variance = window.Select(c => c.GetProperty("summedVariance").GetDouble()).ToArray();
if (!variance.All(v => double.IsFinite(v) && v > 0) || !background.All(double.IsFinite)) throw new InvalidDataException("Incomplete profile.");
var cases = new List<LineCase> { new(null, 0) };
cases.AddRange(from d in new[] { -0.45, 0, 0.45 } from snr in new[] { 3, 6, 12 } select new LineCase(d, snr));
var templates = (from index in Enumerable.Range(-25, 51)
                 orderby Math.Abs(index), index
                 select (d: index / 20.0, g: Shape(index / 20.0))).ToArray();
var equal = templates.Select(t => Candidate.Create(t.d, t.g, variance, false)).ToArray();
var weighted = templates.Select(t => Candidate.Create(t.d, t.g, variance, true)).ToArray();
var injected = cases.Select(c =>
{
    double[] g = Shape(c.Offset ?? 0);
    double amplitude = c.Snr / Math.Sqrt(g.Select((value,j) => value * value / (2 * variance[j])).Sum());
    return g.Select(x => amplitude * x).ToArray();
}).ToArray();
foreach (var bank in new[] { equal, weighted })
{
    var exact = Fit(Shape(-0.45).Select(x => 1000*x).ToArray(), bank);
    var zero = Fit(new double[window.Length], bank);
    if (exact.Center != -0.45 || Math.Abs(exact.Amplitude-1000) > 1e-8 || zero.Center != 0 || zero.Score != 0)
        throw new InvalidDataException("Noiseless or null template control failed.");
}
string dir = Path.GetFullPath(args[1]);
Directory.CreateDirectory(dir);
if (Directory.EnumerateFileSystemEntries(dir).Any()) throw new IOException("Choose a new output directory.");
var trials = new Trial[cases.Count, histories];
Parallel.For(0, histories, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
{
    double[] reference = new double[window.Length], science = new double[window.Length];
    for (int j = 0; j < window.Length; j++)
    {
        reference[j] = background[j] + Math.Sqrt(variance[j]) * Normal(i,j,0);
        science[j] = background[j] + Math.Sqrt(variance[j]) * Normal(i,j,1);
    }
    double[] diff = new double[window.Length];
    for (int k = 0; k < cases.Count; k++)
    {
        for (int j = 0; j < diff.Length; j++) diff[j] = science[j] + injected[k][j] - reference[j];
        trials[k,i] = new Trial(Fit(diff, equal), Fit(diff, weighted));
    }
});

var summaries = new List<object>();
string csvPath = Path.Combine(dir, "trials.csv.gz");
using (var file = File.Create(csvPath + ".partial"))
using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
using (var csv = new StreamWriter(gzip, new UTF8Encoding(false)) { NewLine = "\n" })
{
    csv.WriteLine("case,history,trueOffset,snr,equalCenter,equalAmplitude,equalScore,weightedCenter,weightedAmplitude,weightedScore");
    for (int k = 0; k < cases.Count; k++)
    {
        var c = cases[k];
        var pairs = Enumerable.Range(0, histories).Select(i => trials[k,i]).ToArray();
        for (int i = 0; i < pairs.Length; i++)
        {
            var (a,b) = pairs[i];
            csv.WriteLine(FormattableString.Invariant($"{k},{i},{c.Offset:R},{c.Snr},{a.Center:R},{a.Amplitude:R},{a.Score:R},{b.Center:R},{b.Amplitude:R},{b.Score:R}"));
        }
        double? pairedMean = null, pairedSe = null;
        if (c.Offset is double d)
        {
            var deltas = pairs.Select(t => Square(t.Weighted.Center-d) - Square(t.Equal.Center-d)).ToArray();
            double mean = deltas.Average();
            pairedMean = mean;
            pairedSe = Math.Sqrt(deltas.Sum(v => Square(v - mean)) / ((histories - 1.0)*histories));
        }
        summaries.Add(new { caseIndex = k, trueOffset = c.Offset, snr = c.Snr, histories,
            midpointRmse = c.Offset is double shift ? (double?)Math.Abs(shift) : null,
            equal = Summarize(pairs.Select(t => t.Equal).ToArray(), c.Offset),
            weighted = Summarize(pairs.Select(t => t.Weighted).ToArray(), c.Offset),
            pairedMeanSquaredErrorDifference = pairedMean, pairedMonteCarloSe = pairedSe });
    }
}
File.Move(csvPath + ".partial", csvPath);
using var gz = new GZipStream(File.OpenRead(csvPath), CompressionMode.Decompress);
string trialsSha = Convert.ToHexStringLower(SHA256.HashData(gz));
var report = new { protocol = "P-0014", inputNormalizedSha256 = inputHash, evidence = "synthetic paired exposures conditional on the archived diagonal variances",
    historiesPerCase = histories, trialRows = trials.Length, uncompressedCsvSha256 = trialsSha, cases = summaries };
string summaryPath = Path.Combine(dir, "summary.json");
File.WriteAllText(summaryPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n");
Console.WriteLine($"{trials.Length} paired trials; CSV SHA-256 {trialsSha}");
if (args.Length == 4) VerifyReference(args[3], cases, trials);

double[] Shape(double d)
{
    var g = lambda.Select(x => Math.Exp(-4 * Math.Log(2) * Square((x - midpoint - d)/fwhm))).ToArray();
    double sum = g.Sum();
    return g.Select(x => x / sum).ToArray();
}

static double Normal(int history, int channel, int exposure)
{
    byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"P-0014|{history}|{channel}|{exposure}")));
    static double Unit(ulong bits) => ((bits >> 12) + 0.5) / 4503599627370496.0;
    double u = Unit(BinaryPrimitives.ReadUInt64LittleEndian(hash));
    double v = Unit(BinaryPrimitives.ReadUInt64LittleEndian(hash.AsSpan(8)));
    return Math.Sqrt(-2 * Math.Log(u)) * Math.Cos(2 * Math.PI * v);
}

static Estimate Fit(double[] y, Candidate[] bank)
{
    double best = -1;
    Estimate fit = default;
    foreach (var t in bank)
    {
        double numerator = 0;
        for (int j = 0; j < y.Length; j++) numerator += t.WeightedShape[j] * y[j];
        double amplitude = Math.Max(0, numerator / t.Norm);
        double improvement = amplitude * amplitude * t.Norm;
        if (improvement <= best) continue;
        best = improvement;
        fit = new Estimate(t.Center, amplitude, amplitude / t.AmplitudeSe);
    }
    return fit;
}

static object Summarize(Estimate[] values, double? truth)
{
    int n = values.Length, detections = values.Count(e => e.Score >= 4);
    double rate = detections / (double)n;
    const double z = 1.959963984540054;
    double denom = 1 + z*z/n, center = (rate + z*z/(2*n))/denom;
    double half = z/denom * Math.Sqrt(rate*(1-rate)/n + z*z/(4.0*n*n));
    var errors = truth.HasValue ? values.Select(e => e.Center - truth.Value).ToArray() : null;
    return new { detections, rate, wilson95 = new[] { detections==0 ? 0 : center-half, detections==n ? 1 : center+half },
        biasAngstrom = errors?.Average(), rmseAngstrom = errors is null ? (double?)null : Math.Sqrt(errors.Average(Square)) };
}
static double Square(double x) => x*x;

static void VerifyReference(string path, List<LineCase> cases, Trial[,] trials)
{
    using var reference = JsonDocument.Parse(File.ReadAllBytes(path));
    var pending = new HashSet<LineCase>(cases);
    foreach (var row in reference.RootElement.GetProperty("cases").EnumerateArray())
    {
        var d = row.GetProperty("displacement");
        var c = new LineCase(d.ValueKind == JsonValueKind.Null ? null : d.GetDouble(), row.GetProperty("snr").GetInt32());
        if (!pending.Remove(c)) throw new InvalidDataException("Unknown or duplicate reference case.");
        int k = cases.IndexOf(c);
        foreach (string method in new[] { "equal", "weighted" })
        {
            var oracle = row.GetProperty("methods").GetProperty(method);
            Estimate At(int i) => method == "equal" ? trials[k,i].Equal : trials[k,i].Weighted;
            int detections = Enumerable.Range(0, trials.GetLength(1)).Count(i => At(i).Score >= 4);
            if (detections != oracle.GetProperty("detections").GetInt32()) throw new InvalidDataException("Detection count mismatch.");
            var first = oracle.GetProperty("first16");
            if (first.GetArrayLength() != 16) throw new InvalidDataException("Missing reference histories.");
            for (int i = 0; i < 16; i++)
            {
                var expected = first[i];
                var actual = At(i);
                static bool Near(double a, double b) => Math.Abs(a-b) <= 1e-8 + 1e-10*Math.Abs(b);
                if (expected.GetProperty("history").GetInt32() != i || actual.Center != expected.GetProperty("displacement").GetDouble() ||
                    !Near(actual.Amplitude, expected.GetProperty("amplitude").GetDouble()) || !Near(actual.Score, expected.GetProperty("score").GetDouble()) ||
                    (actual.Score >= 4) != expected.GetProperty("detected").GetBoolean())
                    throw new InvalidDataException($"Independent check failed for case {k}, history {i}, {method}.");
            }
        }
    }
    if (pending.Count != 0) throw new InvalidDataException("Incomplete reference cases.");
    Console.WriteLine("Independent line-recovery controls passed.");
}

record LineCase(double? Offset, int Snr);
readonly record struct Estimate(double Center, double Amplitude, double Score);
readonly record struct Trial(Estimate Equal, Estimate Weighted);
record Candidate(double Center, double[] WeightedShape, double Norm, double AmplitudeSe)
{
    public static Candidate Create(double d, double[] g, double[] variance, bool weighted)
    {
        double[] wg = g.Select((value,j) => weighted ? value / (2*variance[j]) : value).ToArray();
        double norm = wg.Select((value,j) => value * g[j]).Sum();
        double se = Math.Sqrt(wg.Select((value,j) => value * value * 2*variance[j]).Sum()) / norm;
        return new Candidate(d, wg, norm, se);
    }
}
