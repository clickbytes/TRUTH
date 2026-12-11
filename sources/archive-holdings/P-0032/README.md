# P-0032 archive holdings capture

P-0032 and Q-0032 define the four-target metadata audit. `capture_mast.py` issued target- and proposal-scoped MAST queries; `build_catalog.py` reads local responses and writes the compact catalog and manifest under `results/archive-holdings/P-0032/`.

MAST response files are kept locally and ignored here because the archive's response terms were not checked for redistribution. The manifest records each response's SHA-256, byte count, request and status so the local evidence can be identified. No spectral data file was downloaded or opened. The compact output contains only selected catalog metadata and public product URIs.

The audit found exact target and seed-host queries with zero rows for eps Ind A, LTT 1445 A and GJ 486. Linked JWST proposal queries recovered candidate holdings for all three; the eps Ind F1140C records do not match the P-0028 F1065C/F1550C entry and remain unmapped. See [I-0032](../../../iterations/I-0032.md) for visit and reduction distinctions.
