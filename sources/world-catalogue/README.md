# Frozen 100-world seed

This directory contains a verbatim NASA Exoplanet Archive TAP snapshot, the input capture manifest, the frozen selection protocol, the deterministic generator, the canonical 100-object JSON array and its output manifest.

## Replay

From the repository root, with Python 3.10 or later. For an independent replay, use fresh output paths such as:

```powershell
python sources/world-catalogue/generate_seed.py `
  --input sources/world-catalogue/nasa-pscomppars.csv `
  --output results/world-catalogue-replay/seed.json `
  --manifest results/world-catalogue-replay/seed-manifest.json
```

The generator refuses to overwrite an existing output or manifest, so replay into fresh files and compare their checksums with `seed.json` and `seed-manifest.json`. To capture a new archive revision, choose new input and manifest paths. The capture utility also refuses to overwrite an existing snapshot; never replace the frozen CSV or its `input-manifest.json`. Record any refresh as a new source revision and apply the selection rule in [P-0022](../../protocols/P-0022-world-seed.md).

The recorded response contains 6,448 positive-distance PSCompPars rows. Both preselected spectroscopy targets were present, so the pool contains 6,446 rows after excluding them; no malformed, duplicate-name or incomplete rows were encountered. The generator selected the 92 nearest remaining rows using numeric `sy_dist`, followed by exact planet name for ties. The resulting 100 IDs are unique. No planet observations, spectra or methane outcomes were accessed.

`distancePc` is the archive's `sy_dist` system distance in parsecs for exoplanets. No uncertainty field is carried by this seed schema. The six local bodies have `null` because the exoplanet system distance is not applicable; this does not encode a zero-distance measurement. Solar-System roles describe the intended use of each seed identity, not a finding about its atmosphere. `sourceUrl` points to a NASA object overview. Archive values and rankings are scoped to the retrieved snapshot and can change in later revisions.

## Frozen files

- `nasa-pscomppars.csv`: raw TAP response bytes.
- `input-manifest.json`: request URL/query, retrieval time, HTTP response metadata, byte count and SHA-256, created before selection.
- `seed.json`: canonical JSON array, in fixed insertion order: six Solar System objects, two preselected targets, then the 92 distance-ranked exoplanets.
- `seed-manifest.json`: source/output checksums, rank order, pool size, missing targets and exclusions.
- `capture_tap.py`: one-shot capture utility for a future revision; it does not select objects.
- `generate_seed.py`: offline replay generator; it does not access the network.

The query uses the NASA TAP service and `pscomppars` table. See NASA's [TAP guide](https://exoplanetarchive.ipac.caltech.edu/docs/TAP/usingTAP.html) and [PS/PSCompPars column definitions](https://exoplanetarchive.ipac.caltech.edu/docs/API_PS_columns.html). This catalogue is an identity seed only. It does not establish target-product availability, observation geometry, methane abundance, or scientific readiness.
