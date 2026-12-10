# Persistent catalogue tasks

`CatalogueTaskStore` uses the same SQLite database file as the catalogue and creates an independent `catalogue_tasks` table. Register the routes in the host after constructing the stores:

```csharp
app.MapTaskRoutes(new CatalogueTaskStore(dbPath));
```

The host can place this call beside its existing route mappings; catalogue snapshot and proposal operations do not change.

## Routes and semantics

- `GET /api/tasks` lists tasks oldest first.
- `POST /api/tasks` accepts `{ requestId?, title, createdBy, sourceReferences? }`. A `requestId` is optional; when supplied, repeating an identical create returns the same task, while reusing it for different content returns 409. Source references are stored as supplied.
- `POST /api/tasks/claim` accepts `{ agent, leaseSeconds? }`; the default lease is 300 seconds, bounded to 1–86,400. It returns 200 and the claimed task, or 204 when no open or expired task is available.
- `POST /api/tasks/{id}/close` accepts `{ agent, claimedUtc, note? }`. Echo the exact `claimedUtc` from the claim response. Only the current claimant and current lease can close a task before expiry. A missing task returns 404. Expired, superseded or wrong-owner claims return 409.

Claim and close each acquire a SQLite `BEGIN IMMEDIATE` transaction. Candidate selection and claim update happen in that same transaction, so concurrent processes sharing this database cannot both claim one live lease. An expired task becomes eligible for a new claim; reclaim replaces the lease owner and timestamps. All times are stored as UTC ISO-8601 values. Closed tasks are terminal.

## Replay competing claims and lease expiry

With the host routes registered and the app running, create one task with a short lease:

```powershell
$task = Invoke-RestMethod -Method Post http://127.0.0.1:5080/api/tasks `
  -ContentType 'application/json' `
  -Body '{"requestId":"lease-demo-1","title":"Check a source record","createdBy":"coordinator","sourceReferences":["sources/example.json"]}'
```

In two agents/processes, send `POST /api/tasks/claim` at nearly the same time with different `agent` values and `leaseSeconds: 3`. For this single task, exactly one response should be 200 and the other 204. Repeat the request from the winner while the lease is live; it should be 204. After more than three seconds, another agent can reclaim the same task and receive a new lease. Closing with the old owner should return 409; closing with the new owner should return 200 and leave the task `closed` in `GET /api/tasks`.

The database is persistent across process restarts. This is a minimal queue: it does not yet include task priority, claim history, renewal, cancellation, retry policy, or automatic task creation from catalogue proposals.
