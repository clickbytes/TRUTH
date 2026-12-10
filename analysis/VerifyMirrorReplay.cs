#:property PublishAot=false
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

if (args.Length != 1) throw new ArgumentException("Supply the fresh P-0017 network acquisition directory, containing spectrum.json.");
string dir = Path.GetFullPath(args[0]);
JsonObject Read(string path) => JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
string Sha(string path) { using var f = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(f)); }
void Check(bool ok, string detail) { if (!ok) throw new InvalidDataException(detail); }
var archived = Read("results/P-0009/ranges.json");
var network = Read(Path.Combine(dir,"manifest.json"));
var version = Read("results/P-0009/remote-spots.json")["spots"]!.AsArray()[0]!["lastModified"]!.GetValue<DateTimeOffset>();
var expected = archived["chunks"]!.AsArray().ToDictionary(c => (string)c!["name"]!);
Check((string?)network["mode"] == "network" && network["failure"] is null, "A successful network manifest is required.");
Check((long)network["parentSize"]! == (long)archived["parentSize"]! && network["lastModified"]!.GetValue<DateTimeOffset>() == version, "Parent version mismatch.");
Check(JsonNode.DeepEquals(network["boundsFitsOneBasedInclusive"], archived["boundsFitsOneBasedInclusive"]) &&
    JsonNode.DeepEquals(network["headers"], archived["headers"]) && JsonNode.DeepEquals(network["publicUrl"], archived["publicUrl"]), "Addressing or source changed.");
int count = 0;
long bytes = 0;
foreach (var entry in network["chunks"]!.AsArray())
{
    string name = (string)entry!["name"]!;
    if (!expected.Remove(name, out var previous) || !JsonNode.DeepEquals(previous, entry)) throw new InvalidDataException($"Changed, unknown or duplicate range: {name}");
    string path = Path.Combine(dir, name);
    Check(new FileInfo(path).Length == (int)entry["length"]! && Sha(path) == (string)entry["sha256"]!, $"Range file mismatch: {name}");
    bytes += (int)entry["length"]!;
    count++;
}
Check(count == 182 && expected.Count == 0 && (int)network["requestCount"]! == count && (long)network["reservedBodyBytes"]! == bytes, "Incomplete range coverage.");
string cutout = Sha(Path.Combine(dir,"cutout.fits"));
Check(cutout == (string)archived["cutoutSha256"]! && cutout == (string)network["cutoutSha256"]!, "FITS hash mismatch.");
string scientific = File.ReadAllText(Path.Combine(dir,"spectrum.json")).ReplaceLineEndings("\n");
Check(scientific == File.ReadAllText("results/P-0009/spectrum.json").ReplaceLineEndings("\n"), "Normalized spectrum changed.");
var s = JsonNode.Parse(scientific)!;
Console.WriteLine(JsonSerializer.Serialize(new { protocol = "P-0017", mode = "network", outcome = "passed",
    rangesVerified = count, payloadBytes = bytes, fitsSha256 = cutout, spectrumNormalizedSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scientific))),
    lastModified = version, startUtc = network["startUtc"], finishedUtc = network["finishedUtc"],
    parentApertureCoordinatesSha256 = s["parentApertureCoordinatesSha256"], channels = s["channels"]!.AsArray().Count,
    normalizedSpectrumIdentical = true, dotnet = Environment.Version.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
