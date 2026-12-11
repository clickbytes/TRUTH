using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Truth.Catalogue;

internal sealed class MeasurementCards
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, MeasurementCard> _byId;

    private MeasurementCards(Dictionary<string, MeasurementCard> byId, string? contentSha256)
    {
        _byId = byId;
        ContentSha256 = contentSha256;
    }

    public string? ContentSha256 { get; }

    public static MeasurementCards Load(string? path, string seedHash, HashSet<string> seedIds)
    {
        var cards = new Dictionary<string, MeasurementCard>(StringComparer.Ordinal);
        if (path is null)
            return new(cards, null);

        byte[] bytes = File.ReadAllBytes(path);
        var document = JsonSerializer.Deserialize<MeasurementDocument>(bytes, JsonOptions);
        if (document is not { SchemaVersion: 1, Cards: not null } ||
            !string.Equals(document.SeedSha256, seedHash, StringComparison.Ordinal))
            throw new InvalidDataException("Measurement cards must match the initial catalogue seed and schema version.");

        foreach (var card in document.Cards)
        {
            if (card is null || string.IsNullOrWhiteSpace(card.TargetId) || !seedIds.Contains(card.TargetId) ||
                !cards.TryAdd(card.TargetId, card))
                throw new InvalidDataException("Measurement card target IDs must be unique and belong to the initial seed.");
            Validate(card);
        }
        return new(cards, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    public MeasurementIndex For(CatalogueSnapshot snapshot) =>
        new(snapshot.Revision, ContentSha256, snapshot.Objects.Select(item =>
            new MeasurementTarget(item.Id, item.Name, _byId.GetValueOrDefault(item.Id))).ToArray());

    private static void Validate(MeasurementCard card)
    {
        if (string.IsNullOrWhiteSpace(card.Question) || string.IsNullOrWhiteSpace(card.Protocol) ||
            string.IsNullOrWhiteSpace(card.Decision) || string.IsNullOrWhiteSpace(card.Scope) ||
            card.Status is not ("conditional" or "unresolved") ||
            card.Explanations is not { Length: 2 } || card.Explanations.Any(string.IsNullOrWhiteSpace) ||
            card.Options is not { Length: >= 2 } || card.References is not { Length: >= 1 })
            throw new InvalidDataException($"Incomplete measurement comparison for {card.TargetId}.");

        foreach (var reference in card.References)
        {
            if (reference is null || string.IsNullOrWhiteSpace(reference.Label) ||
                reference.Evidence is not ("archival observation" or "synthetic analysis" or "protocol") ||
                !Uri.TryCreate(reference.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException($"Invalid measurement reference for {card.TargetId}.");
        }

        var optionIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in card.Options)
        {
            if (option is null || string.IsNullOrWhiteSpace(option.Id) || !optionIds.Add(option.Id) ||
                string.IsNullOrWhiteSpace(option.Label) || !double.IsFinite(option.Cost) || option.Cost <= 0 ||
                string.IsNullOrWhiteSpace(option.CostUnit) || string.IsNullOrWhiteSpace(option.Summary) ||
                option.Metrics is null)
                throw new InvalidDataException($"Invalid measurement option for {card.TargetId}.");

            foreach (var metric in option.Metrics)
            {
                if (metric is null || string.IsNullOrWhiteSpace(metric.Label) || string.IsNullOrWhiteSpace(metric.Unit) ||
                    !double.IsFinite(metric.Estimate) || metric.Lower is { } lo && (!double.IsFinite(lo) || lo > metric.Estimate) ||
                    metric.Upper is { } hi && (!double.IsFinite(hi) || hi < metric.Estimate) ||
                    (metric.Lower is null) != (metric.Upper is null))
                    throw new InvalidDataException($"Invalid measurement metric for {card.TargetId}.");
            }
        }

        if (card.Options.Any(option => option.Cost != card.Options[0].Cost ||
                !string.Equals(option.CostUnit, card.Options[0].CostUnit, StringComparison.Ordinal)))
            throw new InvalidDataException($"Comparison budgets differ for {card.TargetId}.");
        if (card.Status == "unresolved" ? card.PreferredOptionId is not null :
            card.PreferredOptionId is null || !optionIds.Contains(card.PreferredOptionId))
            throw new InvalidDataException($"Preferred measurement does not match the decision status for {card.TargetId}.");
        if (card.Scenarios is { } scenarios)
        {
            if (string.IsNullOrWhiteSpace(scenarios.Label) || string.IsNullOrWhiteSpace(scenarios.Unit) ||
                scenarios.Rows is not { Length: > 0 })
                throw new InvalidDataException($"Incomplete scenario table for {card.TargetId}.");
            var labels = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in scenarios.Rows)
            {
                if (row is null || string.IsNullOrWhiteSpace(row.Label) || !labels.Add(row.Label) ||
                    row.ByOption is null || !optionIds.SetEquals(row.ByOption.Keys) || row.ByOption.Values.Any(value => !double.IsFinite(value)))
                    throw new InvalidDataException($"Invalid scenario row for {card.TargetId}.");
            }
        }

        if (card.ArchiveReadiness is { } readiness)
        {
            if (readiness.Protocol != "P-0039" || readiness.Evidence != "archival metadata" ||
                readiness.Status != "unresolved_metadata_or_design" || card.Status != "unresolved" ||
                card.TargetId != "nasa-exoplanet-archive:TRAPPIST-1 e" ||
                !ValidSource(readiness.SourceSha256, readiness.SourceUrl) ||
                readiness.RepeatPairAptHours <= 0 || !Probability(readiness.ChargeMatchTolerance) ||
                readiness.ArchivedJointVisits <= 0 || readiness.CostMatchedJointVisits < 0 ||
                readiness.CostMatchedJointVisits > readiness.ArchivedJointVisits || readiness.ArchivedRepeatVisits <= 0 ||
                readiness.OptimisticDisjointBlockCeiling < 0 ||
                readiness.OptimisticDisjointBlockCeiling > readiness.ArchivedRepeatVisits / 2 ||
                readiness.RequiredBlockFloor <= readiness.OptimisticDisjointBlockCeiling ||
                readiness.UnresolvedGaps is not { Length: > 0 } || readiness.UnresolvedGaps.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException($"Invalid archival readiness evidence for {card.TargetId}.");
        }

        if (card.SyntheticVisitPlanning is { } planning)
        {
            if (card.ArchiveReadiness is null || planning.Protocol != "P-0040" || planning.Evidence != "synthetic analysis" ||
                !ValidSource(planning.SourceSha256, planning.SourceUrl) || !Probability(planning.HypotheticalRmsGain) ||
                !double.IsFinite(planning.ArmErrorCorrelation) || Math.Abs(planning.ArmErrorCorrelation) > 1 ||
                !double.IsFinite(planning.ValidatorSdPpm) || planning.ValidatorSdPpm < 0 ||
                planning.LargestTestedBlockCount <= 0 || !Probability(planning.ExactModelPowerAtLargestCount) ||
                !Probability(planning.TargetPower) || planning.FirstAdequateBlockCount is <= 0 ||
                planning.FirstAdequateBlockCount > planning.LargestTestedBlockCount)
                throw new InvalidDataException($"Invalid synthetic planning evidence for {card.TargetId}.");
        }
    }

    private static bool Probability(double value) => double.IsFinite(value) && value >= 0 && value <= 1;
    private static bool ValidSource(string? sha256, string? url) =>
        sha256 is { Length: 64 } && sha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
        Uri.TryCreate(url, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps;
}

internal sealed record MeasurementDocument(int SchemaVersion, string SeedSha256, MeasurementCard[] Cards);
internal sealed record MeasurementIndex(int Revision, string? ContentSha256, MeasurementTarget[] Targets);
internal sealed record MeasurementTarget(string Id, string Name, MeasurementCard? Card);
internal sealed record MeasurementCard(string TargetId, string Protocol, string Question, string Status, string Scope,
    string[] Explanations, MeasurementOption[] Options, string? PreferredOptionId, string Decision,
    MeasurementReference[] References, MeasurementScenarios? Scenarios,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MeasurementArchiveReadiness? ArchiveReadiness,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MeasurementSyntheticVisitPlanning? SyntheticVisitPlanning);
internal sealed record MeasurementOption(string Id, string Label, double Cost, string CostUnit, string Summary,
    MeasurementMetric[] Metrics);
internal sealed record MeasurementMetric(string Label, double Estimate, double? Lower, double? Upper, string Unit);
internal sealed record MeasurementReference(string Label, string Url, string Evidence);
internal sealed record MeasurementScenarios(string Label, string Unit, MeasurementScenarioRow[] Rows);
internal sealed record MeasurementScenarioRow(string Label, Dictionary<string, double> ByOption);
internal sealed record MeasurementArchiveReadiness(string Protocol, string Evidence, string SourceSha256, string Status,
    decimal RepeatPairAptHours, double ChargeMatchTolerance, int CostMatchedJointVisits, int ArchivedJointVisits,
    int ArchivedRepeatVisits, int OptimisticDisjointBlockCeiling, int RequiredBlockFloor, string[] UnresolvedGaps, string SourceUrl);
internal sealed record MeasurementSyntheticVisitPlanning(string Protocol, string Evidence, string SourceSha256,
    double HypotheticalRmsGain, double ArmErrorCorrelation, double ValidatorSdPpm, int LargestTestedBlockCount,
    double ExactModelPowerAtLargestCount, double TargetPower, int? FirstAdequateBlockCount, string SourceUrl);
