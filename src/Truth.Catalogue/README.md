# TRUTH Catalogue

Local .NET 10 ASP.NET Core app for a versioned set of exactly 100 catalogue objects. It takes an explicit frozen JSON seed on first start; seed entries use the canonical shape:

```json
[
  { "id": "earth", "name": "Earth", "kind": "solar-system", "host": "Sun", "distancePc": 0.00000485, "sourceUrl": "https://example.org/source", "role": "reference" }
]
```

The seed must be an array of 100 distinct objects. The app preserves that initial snapshot, stores subsequent snapshots and audit events in SQLite, and serves the browser UI and JSON API from one local process. A submitted proposal is pending until a coordinator decides it. Approval checks the expected revision and swaps one object in a single SQLite transaction; the new revision, proposal decision, and audit event commit together. Request IDs make proposal submissions and decisions idempotent. Stale revisions return HTTP 409 with the current catalogue.

Run from the repository root:

```powershell
dotnet run --project src/Truth.Catalogue -- --seed D:\data\worlds.json --db D:\data\catalogue.db
```

Open `http://127.0.0.1:5080/`. Set `TRUTH_CATALOGUE_URL` to bind a different local URL. If the database already contains a published catalogue, it remains authoritative and the supplied seed is not imported again.

## HTTP API

- `GET /api/catalogue` — current immutable snapshot.
- `GET /api/revisions/{revision}` — retrieve a past snapshot.
- `GET /api/proposals` — pending and decided proposals.
- `POST /api/proposals` — submit `{requestId, actor, expectedRevision, outgoingId, incoming, reason}`.
- `POST /api/proposals/{id}/decision` — decide `{requestId, actor, expectedRevision, approve, reason}`.
- `GET /api/audit?take=200` — newest-first append-only audit entries.
- `GET /api/health` — process and current revision status.
