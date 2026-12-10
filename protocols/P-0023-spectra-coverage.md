# P-0023 — NASA atmospheric spectroscopy metadata coverage

Status: frozen before downloading the `spectra` rows. Question: [Q-0023](../questions/Q-0023.md). Input identities are the committed [P-0022 seed](../sources/world-catalogue/seed.json), whose SHA-256 is captured in the snapshot manifest.

## Source and query

- Source: NASA Exoplanet Archive Table Access Protocol (TAP), `spectra` table, also labeled Atmospheric Spectroscopy.
- Retrieve the complete table, without target filters, in CSV, selecting the currently documented TAP-accessible spectrum-panel metadata columns: `pl_name,spec_type,bibcode,authors,num_datapoints,instrument,facility,minwavelng,maxwavelng,mintranmid,maxtranmid,note,spec_path`. Request deterministic ordering by `pl_name,spec_type,bibcode,spec_path`.
- Capture the exact response bytes first. The input manifest must record the exact URL/query, UTC request time, HTTP status and response headers, byte count and SHA-256 before any join or count is computed. A failed request is recorded and does not change the seed.

## Frozen matching and registry rules

1. Match the frozen seed's `name` to `spectra.pl_name` by exact Unicode string equality after CSV parsing. Do not normalize capitalization, punctuation or spacing and do not resolve aliases or use fuzzy matches.
2. Produce one registry row for each of the 100 seed IDs. For exoplanets, report `metadata_present` when there is at least one exact-name row and `no_exact_name_match` otherwise. Include every matching snapshot row, without collapsing different references, instruments, facilities, filenames or spectrum types.
3. For the six Solar System targets, report `control_out_of_domain` because this NASA table is an exoplanet atmospheric spectroscopy table. Include any exact-name rows if unexpectedly present, but do not interpret this table as a census of Solar System observations.
4. Report `spectrumEntryCount`, distinct nonempty `bibcode` count and distinct nonempty `spec_path` count separately. Do not label any of these as unique visits or pipelines. `mintranmid` and `maxtranmid` may bracket combined epochs; panel 1 does not provide visit identifiers or a pipeline column. Set `uniqueVisitCount` and `pipelineCount` to `null` with an explicit reason that they are not derivable from the queried fields.
5. A zero match means only that this frozen table snapshot has no exact `pl_name` match. It does not mean no observations exist in other archive tables, mission archives, repositories, papers or local/in-situ datasets. A metadata row does not establish that its spectrum file was downloaded or independently validated.

## Output and reproduction

The optional JSON registry is generated offline from the frozen seed and CSV. Preserve every source metadata field as returned; do not infer quality, detectability, atmospheric content or synthesis readiness. The manifest records the seed/input/output SHA-256 values, source query and counts. Keep source snapshot, query and output separate from later scoring or scientific analysis.
