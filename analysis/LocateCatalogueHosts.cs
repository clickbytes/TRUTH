using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

if (args.Length != 3)
    throw new ArgumentException("Supply frozen seed, archive position response and an unused output path.");

byte[] seedBytes = ReadLocked(args[0], "42da5d3129ad4771519b40d71c302811963dabd24112872126434bb22823d6cf");
byte[] sourceBytes = ReadLocked(args[1], "7059fe35492d621a697085986dcae21c5b159e5f303a97cbc05337cdfda88b7d");
using var seed = JsonDocument.Parse(seedBytes);
using var response = JsonDocument.Parse(sourceBytes);
var positions = response.RootElement.EnumerateArray().ToDictionary(row => String(row, "pl_name"), StringComparer.Ordinal);
var hosts = new List<Host>();
string[] identifiers = seed.RootElement.EnumerateArray().Select(row => String(row, "id")).ToArray();
if (identifiers.Length != 100 || identifiers.Distinct(StringComparer.Ordinal).Count() != 100 || positions.Count != 94)
    throw new InvalidDataException("The locked snapshot has unexpected membership.");
int[] sides = [1, 4, 16];
int distanceDifferences = 0;
foreach (var group in seed.RootElement.EnumerateArray().GroupBy(row =>
    String(row, "kind") == "exoplanet" ? String(row, "host") : "Sun", StringComparer.Ordinal))
{
    string[] ids = group.Select(row => String(row, "id")).ToArray();
    if (group.Key == "Sun")
    {
        var origin = new Point(0, 0, 0);
        hosts.Add(new(group.Key, ids, "reference-origin", null, null, null, null, null, origin,
            sides.Select(side => new Cell(side, [0, 0, 0], null)).ToArray()));
        continue;
    }

    var coordinates = group.Select(row =>
    {
        var name = String(row, "name");
        if (!positions.TryGetValue(name, out var item) || String(item, "hostname") != group.Key)
            throw new InvalidDataException($"Archive join failed for {name}.");
        var coordinate = new Coordinate(Number(item, "glon"), Number(item, "glat"), Number(item, "sy_dist"),
            Number(item, "sy_disterr1"), Number(item, "sy_disterr2"));
        if (coordinate.Distance != row.GetProperty("distancePc").GetDouble())
            distanceDifferences++;
        return coordinate;
    }).ToArray();
    var first = coordinates[0];
    if (first is not { Longitude: double longitude, Latitude: double latitude, Distance: > 0 } ||
        longitude is < 0 or > 360 || latitude is < -90 or > 90 ||
        coordinates.Any(item => !Agrees(first, item)))
    {
        hosts.Add(new(group.Key, ids, "position-unresolved", null, null, null, null, null, null, []));
        continue;
    }
    double distance = first.Distance.Value;
    Point position = Project(longitude, latitude, distance);
    if (Math.Abs(Math.Sqrt(position.X * position.X + position.Y * position.Y + position.Z * position.Z)
        / 3.261563777 - distance) > 1e-10)
        throw new InvalidDataException($"Projection norm differs for {group.Key}.");
    double? lower = coordinates.All(item => item.ErrorMinus is <= 0) ? coordinates.Min(item => item.ErrorMinus) : null;
    double? upper = coordinates.All(item => item.ErrorPlus is >= 0) ? coordinates.Max(item => item.ErrorPlus) : null;
    Cell[] cells = sides.Select(side =>
    {
        int[] nominal = CellAt(position, side);
        bool? stable = lower is double boundLower && upper is double boundUpper && distance + boundLower > 0
            ? nominal.SequenceEqual(CellAt(Project(longitude, latitude, distance + boundLower), side)) &&
              nominal.SequenceEqual(CellAt(Project(longitude, latitude, distance + boundUpper), side))
            : null;
        return new Cell(side, nominal, stable);
    }).ToArray();
    hosts.Add(new(group.Key, ids, "archive-position", longitude, latitude, distance, lower, upper, position, cells));
}
if (hosts.Single(host => host.Status == "reference-origin").TargetIds.Length != 6)
    throw new InvalidDataException("Wrong local control membership.");

using var output = File.Open(args[2], FileMode.CreateNew);
JsonSerializer.Serialize(output, new Map("P-0024", 100, hosts.Count, distanceDifferences, hosts), new MapJson(new JsonSerializerOptions(MapJson.Default.Options) { NewLine = "\n" }).Map);
output.WriteByte(10);

static Point Project(double longitude, double latitude, double distancePc)
{
    double l = longitude * Math.PI / 180, b = latitude * Math.PI / 180;
    double radius = distancePc * 3.261563777;
    return new(radius * Math.Cos(b) * Math.Cos(l), radius * Math.Cos(b) * Math.Sin(l), radius * Math.Sin(b));
}

static int[] CellAt(Point point, int side) =>
    new[] { point.X, point.Y, point.Z }.Select(axis => (int)Math.Floor(axis / side + 0.5)).ToArray();

static bool Agrees(Coordinate first, Coordinate candidate) =>
    Math.Abs((first.Longitude - candidate.Longitude) ?? double.PositiveInfinity) <= 1e-6 &&
    Math.Abs((first.Latitude - candidate.Latitude) ?? double.PositiveInfinity) <= 1e-6 &&
    Math.Abs((first.Distance - candidate.Distance) ?? double.PositiveInfinity) <= 1e-6;

static string String(JsonElement row, string property) => row.GetProperty(property).GetString()!;
static double? Number(JsonElement row, string property) =>
    row.GetProperty(property) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;

static byte[] ReadLocked(string path, string expected)
{
    byte[] bytes = File.ReadAllBytes(path);
    if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != expected)
        throw new InvalidDataException($"Input checksum mismatch for {path}.");
    return bytes;
}

record Coordinate(double? Longitude, double? Latitude, double? Distance, double? ErrorPlus, double? ErrorMinus);
record Point(double X, double Y, double Z);
record Cell(int SideLy, int[] Index, bool? RadialEndpointStable);
record Host(string Name, string[] TargetIds, string Status, double? LongitudeDeg, double? LatitudeDeg,
    double? DistancePc, double? ErrorMinusPc, double? ErrorPlusPc, Point? PositionLy, Cell[] Cells);
record Map(string Protocol, int Targets, int HostGroups, int PlanetDistanceDifferences, List<Host> Hosts);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(Map))]
partial class MapJson : JsonSerializerContext;
