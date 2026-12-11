# I-0028 — product metadata audit of the P-0023 exact matches

Question: [Q-0028](../questions/Q-0028.md). Prospective protocol: [P-0028](../protocols/P-0028.md). Machine-readable output: [catalog](../results/product-metadata/catalog.json) and [manifest](../results/product-metadata/manifest.json). Reproduction: `python sources/product-metadata/generate_catalog.py`.

## What works

- The five P-0023 exact matches were resolved to their stored canonical seed IDs, and all 26 exact-name snapshot rows and product paths are retained with the original metadata fields. Per-target counts are 6 TRAPPIST-1 e, 5 LHS 1140 b, 5 eps Ind A b, 5 LTT 1445 A b and 5 GJ 486 b.
- Product-row distinctions are visible: TRAPPIST-1 e has two HST rows and four NIRSpec PRISM rows; LTT 1445 A b includes pipeline-specific MIRI combined products and a G280 three-visit average; GJ 486 b has three NIRSpec reduction rows and two MIRI reduction rows. These are row-level descriptions, not claims about independent visits.
- Passbands and wavelength endpoints are preserved wherever the P-0023 row provides them. Paper and archive links are included to guide later metadata-only resolution of program and alias identity.
- LHS 1140 b remained metadata-only. A search preview displayed outcome-bearing text; it was not transcribed or opened. The catalog retains only the frozen P-0023 fields and public identifiers for this holdout.

## What fails or remains unresolved

- The NASA panel 1 metadata does not verify successful product retrieval, expose a complete visit-to-product map or provide observation/exposure identifiers. Therefore, unique visit counts remain unknown for most targets and alternative reductions cannot be counted as independent measurements.
- Resolution, uncertainty column definitions, reduction software versions, total exposures and acquisition overhead are absent from this snapshot. No comparable monetary observing costs were found in the records captured here.
- One possible eps Ind host designation is included only as unresolved; it is not safe for joining. Further alias resolution needs primary archive cross-identifications.
- This iteration did not make an exhaustive current MAST/ESO/ground-archive query. P-0023 paths are catalog references, not verified present-day downloads.

## Changed decisions

None. The frozen 100-world seed and P-0023 snapshot were not changed. No spectrum payload was downloaded or read, and no scientific endpoint was computed. The LHS 1140 b holdout boundary is recorded for any later work.

## Next minimal discriminating test

Freeze a metadata-only archive holdings query for the four non-holdout targets, recording native observation IDs, program IDs, product levels, pipeline/version and response hashes. Keep LHS 1140 b restricted to metadata fields and do not open payload products or outcome-bearing paper sections. Before any spectral values are examined, register a separate question, protocol, input checksums, target/reference, measurement units, baseline, resource budget and decision rule.
