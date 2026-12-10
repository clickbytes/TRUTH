namespace Truth.Catalogue;

public sealed record CatalogueObject(
    string Id,
    string Name,
    string Kind,
    string Host,
    double? DistancePc,
    string? SourceUrl,
    string? Role);

public sealed record CatalogueSnapshot(int Revision, DateTimeOffset CreatedUtc, IReadOnlyList<CatalogueObject> Objects);
public sealed record ReserveEntry(CatalogueObject Object, string Status, string Reason, IReadOnlyList<string> Provenance);
public sealed record Proposal(
    string Id,
    string RequestId,
    string Actor,
    int ExpectedRevision,
    string OutgoingId,
    CatalogueObject Incoming,
    string Reason,
    string Status,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? DecidedUtc,
    string? DecisionActor,
    string? DecisionReason,
    int? PublishedRevision);
public sealed record AuditEntry(long Sequence, string Event, string RequestId, string Actor, DateTimeOffset AtUtc, string Payload);
public sealed record SubmitProposal(string RequestId, string Actor, int ExpectedRevision, string OutgoingId, CatalogueObject Incoming, string Reason);
public sealed record DecideProposal(string RequestId, string Actor, int ExpectedRevision, bool Approve, string Reason);

public sealed class CatalogueConflictException(string message) : Exception(message);
public sealed class CatalogueNotFoundException(string message) : Exception(message);
