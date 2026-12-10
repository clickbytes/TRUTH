using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Truth.Catalogue;

public sealed class CatalogueStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CatalogueStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString();
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS revisions(revision INTEGER PRIMARY KEY, created_utc TEXT NOT NULL, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS state(singleton INTEGER PRIMARY KEY CHECK(singleton=1), current_revision INTEGER NOT NULL REFERENCES revisions(revision));
            CREATE TABLE IF NOT EXISTS proposals(id TEXT PRIMARY KEY, request_id TEXT NOT NULL UNIQUE, status TEXT NOT NULL, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS audit(sequence INTEGER PRIMARY KEY AUTOINCREMENT, event TEXT NOT NULL, request_id TEXT NOT NULL UNIQUE, actor TEXT NOT NULL, at_utc TEXT NOT NULL, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS idempotency(request_id TEXT PRIMARY KEY, operation TEXT NOT NULL, target TEXT NOT NULL, fingerprint TEXT NOT NULL, result TEXT NOT NULL);
            """;
        cmd.ExecuteNonQuery();
    }

    public async Task<CatalogueSnapshot> EnsureInitializedAsync(IReadOnlyList<CatalogueObject> seed)
    {
        await _gate.WaitAsync();
        try
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            if (CurrentRevision(db, tx) == 0)
            {
                ValidateCatalogue(seed);
                var snapshot = new CatalogueSnapshot(1, DateTimeOffset.UtcNow, seed);
                InsertRevision(db, tx, snapshot);
                using var state = db.CreateCommand();
                state.Transaction = tx;
                state.CommandText = "INSERT INTO state(singleton,current_revision) VALUES(1,1)";
                state.ExecuteNonQuery();
                AddAudit(db, tx, "catalogue.initialized", "catalogue:revision:1", "system", snapshot);
                tx.Commit();
                return snapshot;
            }
            tx.Commit();
            return ReadCurrent(db);
        }
        finally { _gate.Release(); }
    }

    public CatalogueSnapshot Current()
    {
        using var db = Open();
        return ReadCurrent(db);
    }

    public CatalogueSnapshot? Revision(int revision)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM revisions WHERE revision=$revision";
        cmd.Parameters.AddWithValue("$revision", revision);
        var json = cmd.ExecuteScalar() as string;
        return json is null ? null : Deserialize<CatalogueSnapshot>(json);
    }

    public IReadOnlyList<object> Revisions()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT revision,created_utc FROM revisions ORDER BY revision DESC";
        using var reader = cmd.ExecuteReader();
        var rows = new List<object>();
        while (reader.Read()) rows.Add(new { revision = reader.GetInt32(0), createdUtc = DateTimeOffset.Parse(reader.GetString(1)) });
        return rows;
    }

    public IReadOnlyList<AuditEntry> Audit(int take = 200)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT sequence,event,request_id,actor,at_utc,payload FROM audit ORDER BY sequence DESC LIMIT $take";
        cmd.Parameters.AddWithValue("$take", Math.Clamp(take, 1, 1000));
        using var reader = cmd.ExecuteReader();
        var rows = new List<AuditEntry>();
        while (reader.Read()) rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), DateTimeOffset.Parse(reader.GetString(4)), reader.GetString(5)));
        return rows;
    }

    public IReadOnlyList<Proposal> Proposals()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM proposals ORDER BY rowid DESC";
        using var reader = cmd.ExecuteReader();
        var rows = new List<Proposal>();
        while (reader.Read()) rows.Add(Deserialize<Proposal>(reader.GetString(0)));
        return rows;
    }

    public IReadOnlyList<ReserveEntry> Reserve()
    {
        using var db = Open();
        var current = ReadCurrent(db);
        var activeIds = current.Objects.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var candidates = new Dictionary<string, (CatalogueObject Item, string Status, string Reason, List<string> Provenance)>(StringComparer.Ordinal);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT revision,body FROM revisions ORDER BY revision";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var rev = reader.GetInt32(0);
                var snapshot = Deserialize<CatalogueSnapshot>(reader.GetString(1));
                foreach (var item in snapshot.Objects.Where(x => !activeIds.Contains(x.Id)))
                {
                    AddCandidate(candidates, item, "available", $"Previously published in revision {rev}.", $"revision:{rev}");
                }
            }
        }
        foreach (var proposal in Proposals().Where(p => !activeIds.Contains(p.Incoming.Id)))
        {
            var status = proposal.Status switch { "pending" => "pending", "rejected" => "rejected", _ => "available" };
            var reason = proposal.DecisionReason ?? proposal.Reason;
            AddCandidate(candidates, proposal.Incoming, status, reason, $"proposal:{proposal.Id}");
        }
        return candidates.Values.Select(x => new ReserveEntry(x.Item, x.Status, x.Reason, x.Provenance))
            .OrderBy(x => x.Object.Name, StringComparer.Ordinal).ThenBy(x => x.Object.Id, StringComparer.Ordinal).ToArray();
    }

    public (byte[] Bytes, string Sha256) CanonicalExport(int revision)
    {
        var snapshot = Revision(revision) ?? throw new CatalogueNotFoundException($"Revision '{revision}' was not found.");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var item in snapshot.Objects.OrderBy(x => x.Id, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("id", item.Id);
                writer.WriteString("name", item.Name);
                writer.WriteString("kind", item.Kind);
                writer.WriteString("host", item.Host);
                if (item.DistancePc is double distance) writer.WriteNumber("distancePc", distance); else writer.WriteNull("distancePc");
                if (item.SourceUrl is null) writer.WriteNull("sourceUrl"); else writer.WriteString("sourceUrl", item.SourceUrl);
                if (item.Role is null) writer.WriteNull("role"); else writer.WriteString("role", item.Role);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        var bytes = stream.ToArray();
        return (bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    public async Task<Proposal> SubmitAsync(SubmitProposal? request)
    {
        if (request is null) throw new ArgumentException("Request body is required.");
        ValidateRequestId(request.RequestId); ValidateText(request.Actor, nameof(request.Actor)); ValidateText(request.OutgoingId, nameof(request.OutgoingId)); ValidateText(request.Reason, nameof(request.Reason)); ValidateObject(request.Incoming);
        await _gate.WaitAsync();
        try
        {
            using var db = Open(); using var tx = db.BeginTransaction();
            var fingerprint = Fingerprint(request with { RequestId = "" });
            var duplicate = FindIdempotency(db, tx, request.RequestId);
            if (duplicate is not null) { EnsureSameOperation(duplicate, "proposal.submit", "catalogue", fingerprint); tx.Commit(); return Deserialize<Proposal>(duplicate.Result); }
            if (FindProposalByRequest(db, tx, request.RequestId) is not null || FindAuditByRequest(db, tx, request.RequestId) is not null)
                throw new CatalogueConflictException("requestId is already recorded in catalogue history.");
            var current = ReadCurrent(db, tx);
            if (request.ExpectedRevision != current.Revision) throw new CatalogueConflictException($"Expected revision {request.ExpectedRevision}; current revision is {current.Revision}.");
            if (!current.Objects.Any(x => x.Id == request.OutgoingId)) throw new CatalogueNotFoundException($"Outgoing object '{request.OutgoingId}' is not in the catalogue.");
            if (current.Objects.Any(x => x.Id == request.Incoming.Id)) throw new CatalogueConflictException($"Object '{request.Incoming.Id}' is already in the catalogue.");
            var proposal = new Proposal(Guid.NewGuid().ToString("N"), request.RequestId, request.Actor, request.ExpectedRevision, request.OutgoingId, request.Incoming,
                request.Reason, "pending", DateTimeOffset.UtcNow, null, null, null, null);
            SaveProposal(db, tx, proposal);
            AddAudit(db, tx, "proposal.submitted", request.RequestId, request.Actor, proposal);
            SaveIdempotency(db, tx, request.RequestId, "proposal.submit", "catalogue", fingerprint, proposal);
            tx.Commit(); return proposal;
        }
        finally { _gate.Release(); }
    }

    public async Task<(Proposal Proposal, CatalogueSnapshot? Snapshot)> DecideAsync(string id, DecideProposal? request)
    {
        if (request is null) throw new ArgumentException("Request body is required.");
        ValidateRequestId(request.RequestId); ValidateText(request.Actor, nameof(request.Actor)); ValidateText(request.Reason, nameof(request.Reason));
        await _gate.WaitAsync();
        try
        {
            using var db = Open(); using var tx = db.BeginTransaction();
            var fingerprint = Fingerprint(request with { RequestId = "" });
            var cached = FindIdempotency(db, tx, request.RequestId);
            if (cached is not null)
            {
                EnsureSameOperation(cached, "proposal.decision", id, fingerprint);
                var cachedResult = Deserialize<DecisionResponse>(cached.Result);
                tx.Commit(); return (cachedResult.Proposal, cachedResult.Snapshot);
            }
            if (FindAuditByRequest(db, tx, request.RequestId) is not null)
                throw new CatalogueConflictException("requestId is already recorded in catalogue history.");
            var proposal = FindProposal(db, tx, id) ?? throw new CatalogueNotFoundException($"Proposal '{id}' was not found.");
            if (proposal.Status != "pending") throw new CatalogueConflictException($"Proposal is already {proposal.Status}.");
            var current = ReadCurrent(db, tx);
            if (request.ExpectedRevision != current.Revision || proposal.ExpectedRevision != current.Revision)
                throw new CatalogueConflictException($"Expected revision {request.ExpectedRevision}; current revision is {current.Revision}. The proposal was based on revision {proposal.ExpectedRevision}.");
            if (request.Approve && !current.Objects.Any(x => x.Id == proposal.OutgoingId)) throw new CatalogueConflictException("The outgoing object is no longer in the catalogue.");
            if (request.Approve && current.Objects.Any(x => x.Id == proposal.Incoming.Id)) throw new CatalogueConflictException("The incoming object is already in the catalogue.");
            if (request.Approve)
            {
                var outgoing = current.Objects.Single(x => x.Id == proposal.OutgoingId);
                if (IsProtectedSolarControl(outgoing)) throw new CatalogueConflictException($"'{outgoing.Name}' is a protected Solar System control and cannot be exchanged.");
                if (IsReservedScienceControl(outgoing) && !string.Equals(outgoing.Role, proposal.Incoming.Role, StringComparison.OrdinalIgnoreCase))
                    throw new CatalogueConflictException($"The semantic role '{outgoing.Role}' must be retained by the incoming object.");
                if (string.IsNullOrWhiteSpace(request.Reason)) throw new ArgumentException("An explicit decision reason is required to publish an exchange.");
            }
            CatalogueSnapshot? published = null;
            if (request.Approve)
            {
                var next = current.Objects.Where(x => x.Id != proposal.OutgoingId).Append(proposal.Incoming).ToArray();
                ValidateCatalogue(next);
                published = new CatalogueSnapshot(current.Revision + 1, DateTimeOffset.UtcNow, next);
                InsertRevision(db, tx, published);
                using var update = db.CreateCommand(); update.Transaction = tx;
                update.CommandText = "UPDATE state SET current_revision=$revision WHERE singleton=1";
                update.Parameters.AddWithValue("$revision", published.Revision); update.ExecuteNonQuery();
            }
            var decided = proposal with { Status = request.Approve ? "approved" : "rejected", DecidedUtc = DateTimeOffset.UtcNow,
                DecisionActor = request.Actor, DecisionReason = request.Reason, PublishedRevision = published?.Revision };
            SaveProposal(db, tx, decided);
            AddAudit(db, tx, request.Approve ? "proposal.approved" : "proposal.rejected", request.RequestId, request.Actor, decided);
            SaveIdempotency(db, tx, request.RequestId, "proposal.decision", id, fingerprint, new DecisionResponse(decided, published));
            tx.Commit(); return (decided, published);
        }
        finally { _gate.Release(); }
    }

    private SqliteConnection Open() { var db = new SqliteConnection(_connectionString); db.Open(); return db; }
    private static int CurrentRevision(SqliteConnection db, SqliteTransaction tx) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "SELECT current_revision FROM state WHERE singleton=1"; return Convert.ToInt32(cmd.ExecuteScalar() ?? 0); }
    private static CatalogueSnapshot ReadCurrent(SqliteConnection db, SqliteTransaction? tx = null) { var revision = tx is null ? ReadState(db) : CurrentRevision(db, tx); return ReadRevision(db, tx, revision) ?? throw new InvalidOperationException("Catalogue is not initialized."); }
    private static int ReadState(SqliteConnection db) { using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT current_revision FROM state WHERE singleton=1"; return Convert.ToInt32(cmd.ExecuteScalar() ?? 0); }
    private static CatalogueSnapshot? ReadRevision(SqliteConnection db, SqliteTransaction? tx, int revision) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "SELECT body FROM revisions WHERE revision=$revision"; cmd.Parameters.AddWithValue("$revision", revision); var json = cmd.ExecuteScalar() as string; return json is null ? null : Deserialize<CatalogueSnapshot>(json); }
    private static void InsertRevision(SqliteConnection db, SqliteTransaction tx, CatalogueSnapshot snapshot) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "INSERT INTO revisions(revision,created_utc,body) VALUES($revision,$created,$body)"; cmd.Parameters.AddWithValue("$revision", snapshot.Revision); cmd.Parameters.AddWithValue("$created", snapshot.CreatedUtc.ToString("O")); cmd.Parameters.AddWithValue("$body", Serialize(snapshot)); cmd.ExecuteNonQuery(); }
    private static Proposal? FindProposal(SqliteConnection db, SqliteTransaction tx, string id) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "SELECT body FROM proposals WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id); var json = cmd.ExecuteScalar() as string; return json is null ? null : Deserialize<Proposal>(json); }
    private static Proposal? FindProposalByRequest(SqliteConnection db, SqliteTransaction tx, string id) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "SELECT body FROM proposals WHERE request_id=$id"; cmd.Parameters.AddWithValue("$id", id); var json = cmd.ExecuteScalar() as string; return json is null ? null : Deserialize<Proposal>(json); }
    private static AuditEntry? FindAuditByRequest(SqliteConnection db, SqliteTransaction tx, string id) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "SELECT sequence,event,request_id,actor,at_utc,payload FROM audit WHERE request_id=$id"; cmd.Parameters.AddWithValue("$id", id); using var r = cmd.ExecuteReader(); return r.Read() ? new(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), DateTimeOffset.Parse(r.GetString(4)), r.GetString(5)) : null; }
    private static void SaveProposal(SqliteConnection db, SqliteTransaction tx, Proposal p) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "INSERT INTO proposals(id,request_id,status,body) VALUES($id,$request,$status,$body) ON CONFLICT(id) DO UPDATE SET status=excluded.status,body=excluded.body"; cmd.Parameters.AddWithValue("$id", p.Id); cmd.Parameters.AddWithValue("$request", p.RequestId); cmd.Parameters.AddWithValue("$status", p.Status); cmd.Parameters.AddWithValue("$body", Serialize(p)); cmd.ExecuteNonQuery(); }
    private static void AddAudit(SqliteConnection db, SqliteTransaction tx, string ev, string request, string actor, object payload) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "INSERT INTO audit(event,request_id,actor,at_utc,payload) VALUES($event,$request,$actor,$at,$payload)"; cmd.Parameters.AddWithValue("$event", ev); cmd.Parameters.AddWithValue("$request", request); cmd.Parameters.AddWithValue("$actor", actor); cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O")); cmd.Parameters.AddWithValue("$payload", Serialize(payload)); cmd.ExecuteNonQuery(); }
    private static IdempotencyRecord? FindIdempotency(SqliteConnection db, SqliteTransaction tx, string id) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "SELECT operation,target,fingerprint,result FROM idempotency WHERE request_id=$id"; cmd.Parameters.AddWithValue("$id", id); using var r = cmd.ExecuteReader(); return r.Read() ? new(id, r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)) : null; }
    private static void SaveIdempotency(SqliteConnection db, SqliteTransaction tx, string id, string operation, string target, string fingerprint, object result) { using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = "INSERT INTO idempotency(request_id,operation,target,fingerprint,result) VALUES($id,$operation,$target,$fingerprint,$result)"; cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$operation", operation); cmd.Parameters.AddWithValue("$target", target); cmd.Parameters.AddWithValue("$fingerprint", fingerprint); cmd.Parameters.AddWithValue("$result", Serialize(result)); cmd.ExecuteNonQuery(); }
    private static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Serialize(value)))).ToLowerInvariant();
    private static void EnsureSameOperation(IdempotencyRecord existing, string operation, string target, string fingerprint) { if (existing.Operation != operation || existing.Target != target || existing.Fingerprint != fingerprint) throw new CatalogueConflictException("requestId was already used for a different operation, target, or body."); }
    private static void AddCandidate(Dictionary<string, (CatalogueObject Item, string Status, string Reason, List<string> Provenance)> candidates, CatalogueObject item, string status, string reason, string provenance)
    {
        if (!candidates.TryGetValue(item.Id, out var current)) { candidates[item.Id] = (item, status, reason, [provenance]); return; }
        var statusRank = status == "pending" ? 0 : status == "rejected" ? 1 : 2;
        var currentRank = current.Status == "pending" ? 0 : current.Status == "rejected" ? 1 : 2;
        candidates[item.Id] = (item, statusRank < currentRank ? status : current.Status, statusRank < currentRank ? reason : current.Reason, current.Provenance.Append(provenance).Distinct().ToList());
    }
    private static bool IsProtectedSolarControl(CatalogueObject item)
    {
        if (item.Kind.Contains("solar", StringComparison.OrdinalIgnoreCase)) return true;
        var protectedNames = new[] { "earth", "venus", "mars", "titan", "europa", "enceladus" };
        static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var id = Normalize(item.Id); var name = Normalize(item.Name);
        return protectedNames.Any(x => id == x || id.EndsWith(x, StringComparison.Ordinal) || name == x || name.StartsWith(x, StringComparison.Ordinal));
    }
    private static bool IsReservedScienceControl(CatalogueObject item)
    {
        static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var id = Normalize(item.Id); var name = Normalize(item.Name);
        return new[] { "trappist1e", "lhs1140b" }.Any(x => id == x || id.EndsWith(x, StringComparison.Ordinal) || name == x || name.StartsWith(x, StringComparison.Ordinal));
    }
    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);
    private static T Deserialize<T>(string value) => JsonSerializer.Deserialize<T>(value, JsonOptions)!;
    private static void ValidateRequestId(string id) { if (string.IsNullOrWhiteSpace(id) || id.Length > 120) throw new ArgumentException("requestId must contain 1 to 120 characters."); }
    private static void ValidateText(string value, string name) { if (string.IsNullOrWhiteSpace(value) || value.Length > 2000) throw new ArgumentException($"{name} must contain 1 to 2000 characters."); }
    private static void ValidateObject(CatalogueObject? item) { if (item is null) throw new ArgumentException("Catalogue objects cannot be null."); ValidateText(item.Id, nameof(item.Id)); ValidateText(item.Name, nameof(item.Name)); ValidateText(item.Kind, nameof(item.Kind)); ValidateText(item.Host, nameof(item.Host)); if (item.DistancePc is double distance && (!double.IsFinite(distance) || distance <= 0)) throw new ArgumentException("distancePc must be finite and positive when supplied."); if (item.SourceUrl is { } source && (source.Length > 4000 || !Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))) throw new ArgumentException("sourceUrl must be an absolute HTTP or HTTPS URL no longer than 4000 characters."); }
    private static void ValidateCatalogue(IReadOnlyList<CatalogueObject> objects) { if (objects is null) throw new ArgumentException("Seed array is required."); if (objects.Count != 100) throw new ArgumentException($"A published catalogue must contain exactly 100 objects; got {objects.Count}."); foreach (var item in objects) ValidateObject(item); var duplicate = objects.GroupBy(x => x.Id, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1); if (duplicate is not null) throw new ArgumentException($"Duplicate object id '{duplicate.Key}'."); }
    private sealed record IdempotencyRecord(string RequestId, string Operation, string Target, string Fingerprint, string Result);
    private sealed record DecisionResponse(Proposal Proposal, CatalogueSnapshot? Snapshot);
}
