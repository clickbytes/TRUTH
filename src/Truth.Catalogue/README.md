# TRUTH Catalogue

## Next measurements

The [historical host view](wwwroot/hwr.html) reads `GET /api/hwr`. Load the seven-world pilot with `--hwr-cards results/hwr/catalogue-cards.json` or `TRUTH_CATALOGUE_HWR_CARDS`. The loader checks the seed digest, published revision, canonical export digest and unique member/host pairs. The API reports `unavailable` without a file and `stale` after a catalogue exchange. The view links planet identities to the host-state evidence in the pilot. Membership changes use the existing proposal workflow.

Open `/measurements.html` to compare registered follow-ups for a current catalogue target. Supply a versioned comparison document with `--measurement-cards <path>` or `TRUTH_CATALOGUE_MEASUREMENT_CARDS`. The app checks the document against the frozen seed SHA-256 and enforces matched budgets. `GET /api/measurements` returns the current catalogue revision, the card document digest and comparisons joined by exact target ID. Evidence links identify archived observations, synthetic forecasts and protocols.

The TRAPPIST-1 e card keeps the original three PRISM options separate from two optional records. `archiveReadiness` is P-0039 metadata for a separate b/e comparison. APT charge matches are not verified event windows or usable exposure. `syntheticVisitPlanning` is P-0040 model power under labeled assumptions, not an observed power estimate or a scheduling recommendation. Neither supplies a preferred option. Existing schema-version 1 sidecars without these properties still load and omit both sections. With no sidecar, all targets still have no published card.

Regenerate the current sidecar into an unused path (optional input order is P-0039, then verified P-0040):

```powershell
dotnet run --file analysis/GenerateMeasurementCards.cs -- sources/world-catalogue/seed.json results/P-0030-transit-band-choice.json results/P-0035-joint-windows.json runs/next-measurement-replay.json results/P-0039-readiness.json results/P-0040-paired-power.json
```

The generator checks the P-0039 and P-0040 digests and their provenance linkage before writing. Without either optional source it emits the original card shape. With P-0039 only, it emits archive readiness without synthetic planning. [Readiness audit](../../iterations/I-0039.md) · [Synthetic planning audit](../../iterations/I-0040.md)

Local .NET 10 ASP.NET Core app for a versioned set of exactly 100 catalogue objects. It takes an explicit frozen JSON seed on first start; seed entries use the canonical shape:

```json
[
  { "id": "earth", "name": "Earth", "kind": "solar-system", "host": "Sun", "distancePc": 0.00000485, "sourceUrl": "https://example.org/source", "role": "reference" }
]
```

The seed must be an array of 100 distinct objects. The app preserves that initial snapshot, stores subsequent snapshots and audit events in SQLite, and serves the browser UI and JSON API from one local process. A submitted proposal is pending until a coordinator decides it. Approval checks the expected revision and swaps one object in a single SQLite transaction; the new revision, proposal decision, and audit event commit together. Request IDs make proposal submissions and decisions idempotent. Stale revisions return HTTP 409 with the current catalogue.

Run from the repository root:

```powershell
dotnet run --project src/Truth.Catalogue -- --seed sources/world-catalogue/seed.json --db runs/world-catalogue.db --world-cells results/P-0024-world-cells.json --coverage-registry results/world-catalogue-coverage/coverage-registry.json --measurement-cards results/next-measurement-cards.json
```

Open `http://127.0.0.1:5080/`. Set `TRUTH_CATALOGUE_URL` to bind a different local URL. If the database already contains a published catalogue, it remains authoritative and the supplied seed is not imported again.

## HTTP API

- `GET /api/catalogue` — current immutable snapshot.
- `GET /api/revisions/{revision}` — retrieve a past snapshot.
- `GET /api/proposals` — pending and decided proposals.
- `GET /api/reserve` — candidates derived from earlier published revisions and proposal review history, excluding current members.
- `POST /api/proposals` — submit `{requestId, actor, expectedRevision, outgoingId, incoming, reason}`.
- `POST /api/proposals/{id}/decision` — decide `{requestId, actor, expectedRevision, approve, reason}`.
- `GET /api/audit?take=200` — newest-first append-only audit entries.
- `GET /api/catalogue/export` and `GET /api/revisions/{revision}/export` — canonical object-array JSON with SHA-256 in `X-Catalogue-SHA256` and its revision in `X-Catalogue-Revision`.
- `GET /api/health` — process and current revision status.
- `GET /api/measurements` — next-measurement cards joined to the current revision, including source digest.

Reusing a `requestId` with the same operation, target, and body returns the original result. Reusing it for another operation, target, or body returns HTTP 409. Solar System controls (Earth, Venus, Mars, Titan, Europa and Enceladus, identified by kind, ID or name) cannot be exchanged. The reserved TRAPPIST-1 e and LHS 1140 b science controls must retain their semantic role. Other exoplanets can be exchanged regardless of their current ranking role. Every approval requires an explicit decision reason.

Optional `--world-cells` and `--coverage-registry` paths enable the read-only region context panel. Files are loaded once at startup, capped at 10 MiB, matched by exact frozen-seed IDs, and never written. The coverage registry is checked against its adjacent `coverage-manifest.json` when present, including its SHA-256 and seed hash. The P-0024 assignments report approximate Galactic host positions in nominal 1, 4 and 16 ly cells around the Sun; they do not represent density, epoch-propagated positions, atmosphere similarity, or observability. P-0023 coverage is archive metadata only; it does not establish downloaded spectra, independent visits, quality, methane, or scientific suitability.
