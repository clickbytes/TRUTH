# P-0018 — frozen 100-world seed catalogue

Status: frozen before downloading the archive rows. This iteration answers only whether the initial 100 identities can be generated deterministically from the proposed composition and a dated public snapshot. It does not assess atmospheric products or methane detectability.

## Selection rule

1. Include the six named Solar System targets: Earth, Venus, Mars, Titan, Europa and Enceladus. Their distance is `null`; their host field records the parent body or Sun.
2. Include TRAPPIST-1 e and LHS 1140 b as preselected spectroscopic targets, regardless of their distance rank.
3. From the NASA Exoplanet Archive PSCompPars TAP snapshot, consider rows with finite positive `sy_dist`. The table represents confirmed planets and supplies one composite row per planet. Exclude the two named targets from the rank pool, sort by numeric `sy_dist` ascending and then exact `pl_name` Unicode code-point order ascending, and take the first 92. The archived full response is the candidate input; do not query or amend individual rows during replay.
4. Record any malformed, duplicate-name or incomplete host/distance rows as exclusions. Do not silently coerce invalid or absent distances to zero. A repeated name in the selected output is an error.

## Frozen source and execution

- Source: NASA Exoplanet Archive TAP `pscomppars` table, queried for `pl_name,hostname,sy_dist` where `sy_dist IS NOT NULL AND sy_dist > 0`, ordered by `sy_dist,pl_name`.
- The exact response bytes are saved before running selection. `input-manifest.json` records UTC retrieval time, TAP URL/query, HTTP status and headers where available, byte count and SHA-256. A changed or unavailable live service does not alter this snapshot.
- Reproduction: `python sources/world-catalogue/generate_seed.py --input sources/world-catalogue/nasa-pscomppars.csv --output sources/world-catalogue/seed.json --manifest sources/world-catalogue/seed-manifest.json`.
- The generator reads only the frozen CSV, the fixed six local targets, and these rules. It writes UTF-8 JSON with LF line endings and a final newline. The seed manifest records input hash, output hash, selected IDs, rank rule and exclusions.

## Scope and uncertainty

`sy_dist` is the archive's composite system-distance value in parsecs; its published uncertainty is not part of this minimal seed schema and distance rank is not a claim of precision or measurement suitability. Solar-System distances are intentionally unavailable in this seed. `sourceUrl` points to the NASA source record or official Solar System object page. This identity seed does not establish product availability, observational readiness, chemical composition, atmospheric methane, or source-of-gas claims. Preserve failed or missing archive fields in the manifest/exclusion list; never invent replacements.
