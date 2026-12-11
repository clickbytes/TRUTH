using System.Security.Cryptography;
using System.Text.Json;

namespace Truth.Catalogue;

public sealed record HistoricalDirection(string Frame, double ReceptionJdTdb, double RaDeg, double DecDeg);

public sealed record HistoricalWorldCard(string TargetId, string Host, string IdentityStatus,
    string StateStatus, string Source, HistoricalDirection? Direction = null);

public sealed record HistoricalWorldDocument(int SchemaVersion, int Revision, string SeedSha256,
    string CatalogueSha256, List<HistoricalWorldCard> Cards);

public sealed class HistoricalWorldCards
{
    private readonly HistoricalWorldDocument? document;
    private readonly string? digest;

    public HistoricalWorldCards(string? path, string seedSha256, CatalogueStore store)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var bytes = File.ReadAllBytes(path);
        document = JsonSerializer.Deserialize<HistoricalWorldDocument>(bytes, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidDataException("Empty HWR document.");
        var snapshot = store.Current();
        if (document.SchemaVersion != 1 || document.Revision != snapshot.Revision ||
            document.SeedSha256 != seedSha256 || document.CatalogueSha256 != store.CanonicalExport(snapshot.Revision).Sha256)
            throw new InvalidDataException("HWR document does not match the published catalogue.");
        var members = snapshot.Objects.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (document.Cards is null) throw new InvalidDataException("Missing HWR cards.");
        foreach (var card in document.Cards)
        {
            if (card is null || string.IsNullOrWhiteSpace(card.TargetId) || !seen.Add(card.TargetId) ||
                !members.TryGetValue(card.TargetId, out var member) || member.Host != card.Host ||
                string.IsNullOrWhiteSpace(card.IdentityStatus) || string.IsNullOrWhiteSpace(card.StateStatus) ||
                string.IsNullOrWhiteSpace(card.Source))
                throw new InvalidDataException("Invalid HWR identity, status or source.");
            if (card.Direction is { } direction && (direction.Frame != "ICRS" ||
                !double.IsFinite(direction.ReceptionJdTdb) || direction.RaDeg is < 0 or >= 360 ||
                direction.DecDeg is < -90 or > 90))
                throw new InvalidDataException("Invalid HWR direction or epoch.");
        }
        digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public object For(CatalogueSnapshot snapshot)
    {
        var current = document?.Revision == snapshot.Revision;
        return new { snapshot.Revision, status = document is null ? "unavailable" : current ? "current" : "stale",
            sha256 = digest, cards = current ? document!.Cards : [] };
    }
}
