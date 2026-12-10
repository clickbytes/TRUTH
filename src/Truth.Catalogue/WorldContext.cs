using System.Security.Cryptography;
using System.Text.Json;

namespace Truth.Catalogue;

public sealed record ContextCell(double SideLy, IReadOnlyList<int> Index, bool? RadialEndpointStable);
public sealed record ContextPosition(double X, double Y, double Z);
public sealed record WorldPosition(string Host, string Status, double? LongitudeDeg, double? LatitudeDeg,
    double? DistancePc, double? ErrorMinusPc, double? ErrorPlusPc, ContextPosition? PositionLy,
    IReadOnlyList<ContextCell> Cells);
public sealed record CoverageContext(string State, int SpectrumEntryCount, int DistinctBibcodeCount,
    int DistinctSpecPathCount, int? UniqueVisitCount, string UniqueVisitCountStatus,
    int? PipelineCount, string PipelineCountStatus);
public sealed record ObjectContext(string Id, WorldPosition? Position, CoverageContext? Coverage);
public sealed record ContextSource(string? Protocol, string? Sha256, int? RecordCount,
    string? InterpretationLimit, string? StatusCounts);
public sealed record ContextResponse(ContextSource WorldCells, ContextSource Coverage, IReadOnlyList<ObjectContext> Objects);

public sealed class WorldContextStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
    private readonly Dictionary<string, WorldPosition> _positions;
    private readonly Dictionary<string, CoverageContext> _coverage;
    private readonly ContextSource _cellSource;
    private readonly ContextSource _coverageSource;

    private WorldContextStore(Dictionary<string, WorldPosition> positions, Dictionary<string, CoverageContext> coverage,
        ContextSource cellSource, ContextSource coverageSource)
    { _positions = positions; _coverage = coverage; _cellSource = cellSource; _coverageSource = coverageSource; }

    public static WorldContextStore Load(string? worldCellsPath, string? coverageRegistryPath, string expectedSeedSha256, IReadOnlySet<string> expectedIds)
    {
        var positions = new Dictionary<string, WorldPosition>(StringComparer.Ordinal);
        var coverage = new Dictionary<string, CoverageContext>(StringComparer.Ordinal);
        var cellSource = new ContextSource(null, null, null, null, null);
        var coverageSource = new ContextSource(null, null, null, null, null);
        if (!string.IsNullOrWhiteSpace(worldCellsPath))
        {
            var bytes = ReadBounded(worldCellsPath);
            var cells = JsonSerializer.Deserialize<WorldCellsDocument>(bytes, JsonOptions) ?? throw new InvalidDataException("World-cell sidecar is empty.");
            if (cells.Protocol != "P-0024" || cells.Targets != 100 || cells.Hosts is null) throw new InvalidDataException("World-cell sidecar must be a P-0024 report for 100 targets.");
            foreach (var host in cells.Hosts)
            {
                var unresolved = host.Status == "position-unresolved";
                var cellWidths = host.Cells?.Select(x => x.SideLy).Order().ToArray() ?? [];
                if (host.TargetIds is null || host.Cells is null ||
                    (unresolved ? host.PositionLy is not null || host.Cells.Count != 0 : host.PositionLy is null || !cellWidths.SequenceEqual(new[] { 1d, 4d, 16d })) ||
                    host.Cells.Any(x => x.Index is null || x.Index.Count != 3) ||
                    (host.PositionLy is not null && new[] { host.PositionLy.X, host.PositionLy.Y, host.PositionLy.Z }.Any(x => !double.IsFinite(x))))
                    throw new InvalidDataException($"Invalid host record in P-0024 sidecar: {host.Name}.");
                var position = new WorldPosition(host.Name, host.Status, host.LongitudeDeg, host.LatitudeDeg, host.DistancePc,
                    host.ErrorMinusPc, host.ErrorPlusPc, host.PositionLy is null ? null : new(host.PositionLy.X, host.PositionLy.Y, host.PositionLy.Z),
                    host.Cells.Select(x => new ContextCell(x.SideLy, x.Index, x.RadialEndpointStable)).ToArray());
                foreach (var id in host.TargetIds)
                    if (!positions.TryAdd(id, position)) throw new InvalidDataException($"Duplicate target id in P-0024 sidecar: {id}.");
            }
            if (positions.Count != cells.Targets || !positions.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(expectedIds))
                throw new InvalidDataException($"P-0024 sidecar does not exactly match the frozen seed IDs ({positions.Count} records).");
            cellSource = new(cells.Protocol, Hash(bytes), positions.Count,
                "Approximate Galactic host coordinates; no epoch propagation or angular covariance. Radial endpoint checks hold sky angle fixed and assign no joint probability.", null);
        }
        if (!string.IsNullOrWhiteSpace(coverageRegistryPath))
        {
            var bytes = ReadBounded(coverageRegistryPath);
            VerifyCoverageManifest(coverageRegistryPath, bytes, expectedSeedSha256);
            var registry = JsonSerializer.Deserialize<CoverageDocument>(bytes, JsonOptions) ?? throw new InvalidDataException("Coverage registry is empty.");
            if (registry.Protocol != "P-0023" || registry.SeedSha256 != expectedSeedSha256 || registry.Worlds is null || registry.Worlds.Count != 100)
                throw new InvalidDataException("Coverage registry does not match the frozen seed or expected P-0023 schema.");
            foreach (var world in registry.Worlds)
            {
                if (string.IsNullOrWhiteSpace(world.Id) || !coverage.TryAdd(world.Id, new(world.CoverageState, world.SpectrumEntryCount,
                    world.DistinctBibcodeCount, world.DistinctSpecPathCount, world.UniqueVisitCount, world.UniqueVisitCountStatus,
                    world.PipelineCount, world.PipelineCountStatus))) throw new InvalidDataException("Coverage registry contains an empty or duplicate world ID.");
            }
            if (!coverage.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(expectedIds))
                throw new InvalidDataException("Coverage registry world IDs do not exactly match the frozen seed.");
            var counts = string.Join(", ", registry.StateCounts?.OrderBy(x => x.Key).Select(x => $"{x.Key}: {x.Value}") ?? []);
            coverageSource = new(registry.Protocol, Hash(bytes), coverage.Count, registry.InterpretationLimit, counts);
        }
        return new(positions, coverage, cellSource, coverageSource);
    }

    public ContextResponse For(IReadOnlyList<CatalogueObject> objects) => new(_cellSource, _coverageSource,
        objects.Select(x => new ObjectContext(x.Id, _positions.GetValueOrDefault(x.Id), _coverage.GetValueOrDefault(x.Id))).ToArray());

    private static byte[] ReadBounded(string path)
    {
        var info = new FileInfo(Path.GetFullPath(path));
        if (!info.Exists) throw new FileNotFoundException("Read-only catalogue sidecar not found.", path);
        if (info.Length > 10 * 1024 * 1024) throw new InvalidDataException("Catalogue sidecar exceeds the 10 MiB size limit.");
        return File.ReadAllBytes(info.FullName);
    }

    private static void VerifyCoverageManifest(string registryPath, byte[] bytes, string seedHash)
    {
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(registryPath))!, "coverage-manifest.json");
        if (!File.Exists(path)) return;
        var manifestBytes = ReadBounded(path);
        var manifest = JsonSerializer.Deserialize<CoverageManifest>(manifestBytes, JsonOptions) ?? throw new InvalidDataException("Coverage manifest is empty.");
        if (manifest.OutputFileName != Path.GetFileName(registryPath) || manifest.OutputSha256 != Hash(bytes) || manifest.SeedSha256 != seedHash)
            throw new InvalidDataException("Coverage manifest does not match registry bytes or frozen seed.");
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed record WorldCellsDocument(string Protocol, int Targets, List<HostDocument>? Hosts);
    private sealed record HostDocument(string Name, List<string>? TargetIds, string Status, double? LongitudeDeg, double? LatitudeDeg,
        double? DistancePc, double? ErrorMinusPc, double? ErrorPlusPc, PositionDocument? PositionLy, List<CellDocument>? Cells);
    private sealed record PositionDocument(double X, double Y, double Z);
    private sealed record CellDocument(double SideLy, List<int> Index, bool? RadialEndpointStable);
    private sealed record CoverageDocument(string Protocol, string SeedSha256, string InterpretationLimit,
        Dictionary<string, int>? StateCounts, List<CoverageWorldDocument>? Worlds);
    private sealed record CoverageWorldDocument(string Id, string CoverageState, int SpectrumEntryCount,
        int DistinctBibcodeCount, int DistinctSpecPathCount, int? UniqueVisitCount, string UniqueVisitCountStatus,
        int? PipelineCount, string PipelineCountStatus);
    private sealed record CoverageManifest(string OutputFileName, string OutputSha256, string SeedSha256);
}
