# P-0021 execution note — verified source schema

This append-only note records input facts found after the P-0021 protocol freeze and before model scoring. It does not change the estimand, split, predictors, loss, coverage radii, bootstrap, or decision rule in [P-0021](P-0021.md).

- The pinned ECSV contains 164 rows, all with unique `Latex Name` identifiers. The columns `l` and `b` are Galactic longitude and latitude in degrees; `distance (pc)` is used as the published endpoint distance.
- `N(HI)` is the table's reported log10 column density in cm^-2 (dex scale). It is the only prediction target. `nhi` and its uncertainty columns are the paper's derived average volume-density values, retained in the row audit but excluded from both the column-density prediction and endpoint geometry metrics.
- The ECSV has no mask, missing marker, or bound/limit status column. Its numeric `N(HI)` entries are retained as published. Therefore the table-level analysis can report only the absence of an explicit censoring qualifier in this input; it cannot establish that every literature analysis was uncensored. No row is converted to a point from a stated limit because no such row-level limit is identified in this table.
- The repository commit is returned by GitHub's HTTPS API and its target blob SHA matches both the registration and local Git object hash. GitHub reports the source commit as unsigned. SHA-256 of archived bytes is recorded in `sources/P-0021-source.json`.

## Point-value handling note

Review after the first registered run identified that “uncensored” cannot be verified per row from this ECSV. The paper describes the tabulated records as N(H I) measurements and the table provides finite numeric log columns, so the prespecified numerical comparison is retained as a comparison of the values *as reported*. The score is conditional on treating those reported values as point estimates; it does not establish that each underlying literature fit was uncensored. No identified bound was substituted, dropped or converted, and the split, feature sets, model, loss, and bootstrap were not changed. The executable labels this point-value assumption explicitly in its row audit and summary.

Execution command: `python analysis/P-0021-local-hi.py` from repository root. Runtime versions are in `analysis/P-0021-environment.lock.txt`. The program runs locally with one CPU worker after the pinned table has been acquired; it makes no network requests.
