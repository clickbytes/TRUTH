using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Truth.Catalogue;

public sealed class CatalogueTaskStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;

    public CatalogueTaskStore(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS catalogue_tasks(
                id TEXT PRIMARY KEY,
                request_id TEXT NULL UNIQUE,
                request_fingerprint TEXT NULL,
                title TEXT NOT NULL,
                created_by TEXT NOT NULL,
                source_references TEXT NOT NULL,
                status TEXT NOT NULL CHECK(status IN ('open','claimed','closed')),
                created_utc TEXT NOT NULL,
                claimed_utc TEXT NULL,
                lease_owner TEXT NULL,
                lease_expires_utc TEXT NULL,
                closed_utc TEXT NULL,
                closed_by TEXT NULL,
                close_note TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS catalogue_tasks_claim_queue ON catalogue_tasks(status, created_utc, id);
            """;
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<CatalogueTask> List()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = SelectColumns + " ORDER BY created_utc,id";
        using var reader = command.ExecuteReader();
        var rows = new List<CatalogueTask>();
        while (reader.Read()) rows.Add(ReadTask(reader));
        return rows;
    }

    public CatalogueTask Create(CreateTaskRequest? request)
    {
        if (request is null) throw new ArgumentException("Request body is required.");
        ValidateText(request.Title, nameof(request.Title), 500);
        ValidateText(request.CreatedBy, nameof(request.CreatedBy), 200);
        var requestId = string.IsNullOrWhiteSpace(request.RequestId) ? null : request.RequestId.Trim();
        if (requestId is not null) ValidateText(requestId, nameof(request.RequestId), 120);
        var references = request.SourceReferences ?? [];
        if (references.Count > 100) throw new ArgumentException("At most 100 source references may be attached to a task.");
        foreach (var reference in references) ValidateText(reference, "sourceReference", 4000);
        var fingerprint = JsonSerializer.Serialize(new { title = request.Title, createdBy = request.CreatedBy, sourceReferences = references }, JsonOptions);

        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        if (requestId is not null)
        {
            using var existing = db.CreateCommand();
            existing.Transaction = transaction;
            existing.CommandText = SelectColumns + " WHERE request_id=$request_id";
            existing.Parameters.AddWithValue("$request_id", requestId);
            using (var reader = existing.ExecuteReader())
            {
                if (reader.Read())
                {
                    var task = ReadTask(reader);
                    var savedFingerprint = reader.GetString(13);
                    if (!string.Equals(savedFingerprint, fingerprint, StringComparison.Ordinal))
                        throw new CatalogueTaskConflictException("requestId was already used with a different task body.");
                    reader.Close();
                    transaction.Commit();
                    return task;
                }
            }
        }

        var created = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid().ToString("N");
        using (var insert = db.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO catalogue_tasks(id,request_id,request_fingerprint,title,created_by,source_references,status,created_utc)
                VALUES($id,$request_id,$fingerprint,$title,$created_by,$source_references,'open',$created_utc)
                """;
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$request_id", (object?)requestId ?? DBNull.Value);
            insert.Parameters.AddWithValue("$fingerprint", (object?)(requestId is null ? null : fingerprint) ?? DBNull.Value);
            insert.Parameters.AddWithValue("$title", request.Title);
            insert.Parameters.AddWithValue("$created_by", request.CreatedBy);
            insert.Parameters.AddWithValue("$source_references", JsonSerializer.Serialize(references, JsonOptions));
            insert.Parameters.AddWithValue("$created_utc", Format(created));
            insert.ExecuteNonQuery();
        }
        var result = ReadById(db, transaction, id)!;
        transaction.Commit();
        return result;
    }

    public CatalogueTask? Claim(ClaimTaskRequest? request)
    {
        if (request is null) throw new ArgumentException("Request body is required.");
        ValidateText(request.Agent, nameof(request.Agent), 200);
        if (request.LeaseSeconds is < 1 or > 86_400) throw new ArgumentException("leaseSeconds must be between 1 and 86400.");

        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        var now = DateTimeOffset.UtcNow;
        string? id;
        using (var find = db.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = """
                SELECT id FROM catalogue_tasks
                WHERE status='open' OR (status='claimed' AND lease_expires_utc <= $now)
                ORDER BY created_utc,id LIMIT 1
                """;
            find.Parameters.AddWithValue("$now", Format(now));
            id = find.ExecuteScalar() as string;
        }
        if (id is null) { transaction.Commit(); return null; }

        using (var update = db.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE catalogue_tasks
                SET status='claimed', claimed_utc=$now, lease_owner=$agent, lease_expires_utc=$expires
                WHERE id=$id AND (status='open' OR (status='claimed' AND lease_expires_utc <= $now))
                """;
            update.Parameters.AddWithValue("$now", Format(now));
            update.Parameters.AddWithValue("$expires", Format(now.AddSeconds(request.LeaseSeconds)));
            update.Parameters.AddWithValue("$agent", request.Agent);
            update.Parameters.AddWithValue("$id", id);
            if (update.ExecuteNonQuery() != 1) throw new CatalogueTaskConflictException("Task claim changed while it was being acquired; retry the claim.");
        }
        var claimed = ReadById(db, transaction, id)!;
        transaction.Commit();
        return claimed;
    }

    public CatalogueTask Close(string id, CloseTaskRequest? request)
    {
        if (request is null) throw new ArgumentException("Request body is required.");
        ValidateText(id, nameof(id), 120);
        ValidateText(request.Agent, nameof(request.Agent), 200);
        if (request.Note is { } note && note.Length > 2000) throw new ArgumentException("note must be no longer than 2000 characters.");
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        var task = ReadById(db, transaction, id) ?? throw new CatalogueTaskNotFoundException($"Task '{id}' was not found.");
        var now = DateTimeOffset.UtcNow;
        if (task.Status != "claimed" || !string.Equals(task.LeaseOwner, request.Agent, StringComparison.Ordinal) ||
            task.ClaimedUtc != request.ClaimedUtc || task.LeaseExpiresUtc <= now)
            throw new CatalogueTaskConflictException("Only the current claimant may close a task before its lease expires.");
        using (var update = db.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE catalogue_tasks SET status='closed',closed_utc=$now,closed_by=$agent,close_note=$note
                WHERE id=$id AND status='claimed' AND lease_owner=$agent AND lease_expires_utc>$now
                """;
            update.Parameters.AddWithValue("$now", Format(now));
            update.Parameters.AddWithValue("$agent", request.Agent);
            update.Parameters.AddWithValue("$note", (object?)request.Note ?? DBNull.Value);
            update.Parameters.AddWithValue("$id", id);
            if (update.ExecuteNonQuery() != 1) throw new CatalogueTaskConflictException("Task lease changed while closing; retry after reclaiming it.");
        }
        var closed = ReadById(db, transaction, id)!;
        transaction.Commit();
        return closed;
    }

    private SqliteConnection Open() { var db = new SqliteConnection(_connectionString); db.Open(); return db; }
    private const string SelectColumns = "SELECT id,request_id,title,created_by,source_references,status,created_utc,claimed_utc,lease_owner,lease_expires_utc,closed_utc,closed_by,close_note,request_fingerprint FROM catalogue_tasks";
    private static CatalogueTask? ReadById(SqliteConnection db, SqliteTransaction tx, string id)
    {
        using var command = db.CreateCommand(); command.Transaction = tx; command.CommandText = SelectColumns + " WHERE id=$id"; command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader(); return reader.Read() ? ReadTask(reader) : null;
    }
    private static CatalogueTask ReadTask(SqliteDataReader reader) => new(
        reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2), reader.GetString(3),
        JsonSerializer.Deserialize<IReadOnlyList<string>>(reader.GetString(4), JsonOptions) ?? [], reader.GetString(5),
        DateTimeOffset.Parse(reader.GetString(6)), reader.IsDBNull(7) ? null : DateTimeOffset.Parse(reader.GetString(7)),
        reader.IsDBNull(8) ? null : reader.GetString(8), reader.IsDBNull(9) ? null : DateTimeOffset.Parse(reader.GetString(9)),
        reader.IsDBNull(10) ? null : DateTimeOffset.Parse(reader.GetString(10)), reader.IsDBNull(11) ? null : reader.GetString(11),
        reader.IsDBNull(12) ? null : reader.GetString(12));
    private static string Format(DateTimeOffset value) => value.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    private static void ValidateText(string? value, string name, int maximum) { if (string.IsNullOrWhiteSpace(value) || value.Length > maximum) throw new ArgumentException($"{name} must contain 1 to {maximum} characters."); }
}

public sealed record CreateTaskRequest(string? RequestId, string Title, string CreatedBy, IReadOnlyList<string>? SourceReferences);
public sealed record ClaimTaskRequest(string Agent, int LeaseSeconds = 300);
public sealed record CloseTaskRequest(string Agent, DateTimeOffset ClaimedUtc, string? Note);
public sealed record CatalogueTask(string Id, string? RequestId, string Title, string CreatedBy, IReadOnlyList<string> SourceReferences,
    string Status, DateTimeOffset CreatedUtc, DateTimeOffset? ClaimedUtc, string? LeaseOwner, DateTimeOffset? LeaseExpiresUtc,
    DateTimeOffset? ClosedUtc, string? ClosedBy, string? CloseNote);

public sealed class CatalogueTaskConflictException(string message) : Exception(message);
public sealed class CatalogueTaskNotFoundException(string message) : Exception(message);
