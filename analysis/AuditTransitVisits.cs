using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 2)
    throw new ArgumentException("Supply the local visit directory and an unused JSON output path.");

string[] blobs = ["70a7bcc110a8582d30e6a87487cf32f441b1a0c1", "ec5b7a8293ca727427e97dd3ba1293ac6f0edd76",
    "94a89b49696c3f77a40bc3e134467516f865be53", "1bc7315f77ff439670b2516dd4873801d1fc32fb"];
(double Lower, double Upper)[] windows = [(1.60, 1.75), (2.20, 2.50), (3.15, 3.55)];
var visits = new List<Visit>();
for (int i = 0; i < blobs.Length; i++)
{
    string filename = $"visit{i + 1}.txt";
    byte[] bytes = File.ReadAllBytes(Path.Combine(args[0], filename));
    byte[] header = Encoding.ASCII.GetBytes($"blob {bytes.Length}\0");
    string blob = Convert.ToHexStringLower(SHA1.HashData([.. header, .. bytes]));
    if (blob != blobs[i]) throw new InvalidDataException($"Source hash mismatch for {filename}.");

    var rows = new List<double[]>();
    using var reader = new StringReader(Encoding.UTF8.GetString(bytes));
    while (reader.ReadLine() is { } line)
    {
        string value = line.Trim();
        if (value.Length == 0 || value.StartsWith('#')) continue;
        var row = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(field => double.Parse(field, CultureInfo.InvariantCulture)).ToArray();
        if (row.Length != 5 || !row.All(double.IsFinite) || row[0] <= row[1] ||
            row[1] <= 0 || row[2] <= 0 || row[4] <= 0 ||
            (rows.Count != 0 && row[0] <= rows[^1][0]))
            throw new InvalidDataException($"Invalid spectral bin in {filename}.");
        rows.Add(row);
    }
    if (rows.Count == 0) throw new InvalidDataException($"Empty table {filename}.");
    var counts = windows.Select(window => rows.Count(row => row[0] >= window.Lower && row[0] <= window.Upper)).ToArray();
    visits.Add(new(i + 1, bytes.Length, blob, Convert.ToHexStringLower(SHA256.HashData(bytes)),
        rows.Count, rows[0][0], rows[^1][0], rows.Min(row => row[4]), rows.Max(row => row[4]), counts,
        counts.All(count => count > 0)));
}

using var output = File.Open(args[1], FileMode.CreateNew);
JsonSerializer.Serialize(output, new Audit("P-0020", "a86e7747d311f8a61c598bc336e93761c5439428", 1331,
    windows.Select(window => new[] { window.Lower, window.Upper }).ToArray(), visits), new AuditJson(new JsonSerializerOptions(AuditJson.Default.Options) { NewLine = "\n" }).Audit);
output.WriteByte(10);

record Audit(string Protocol, string SourceCommit, int JwstProgramme, double[][] WindowsMicrometres, List<Visit> Visits);
record Visit(int Number, int Bytes, string GitBlobSha1, string Sha256, int Bins, double MinCentreMicrometres,
    double MaxCentreMicrometres, double MinimumReportedErrorPpm, double MaximumReportedErrorPpm, int[] WindowBinCounts,
    bool CatalogueEligible);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Audit))]
partial class AuditJson : JsonSerializerContext;
