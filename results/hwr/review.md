# HWR independent review checkpoint

## Scope and status

Independent review of the integrated GIZA manifest and analytic geometry fallback, plus the catalogue HWR API and protection path. This checkpoint does not replay R02 or A/B astronomical inputs. The later independent replay of source and astrometry results remains pending their arrival.

## Environment and tree

- Repository HEAD: `fd136de73c56f5c652c0d8c9f3189bf4a91003b5`.
- Working tree was already dirty with the HWR integration files when review began. No author files were changed by this review; the catalogue database, build output, and independent geometry output were kept under `%LOCALAPPDATA%\\Temp\\hwr-review`.
- Windows 10, .NET SDK 10.0.403, Python 3.14.7.
- No `.codegraph` index is present; review used scoped file inspection.
- RTK was used for shell commands.

## Independent commands and results

1. `python analysis/hwr/giza-c1-geometry.py --output C:\\Users\\ppotepa\\AppData\\Local\\Temp\\hwr-review\\geometry.json` — exit 0; four analytic cases passed. Independent run output is temporary and did not overwrite the checked-in geometry record.
2. Independently recomputed SHA-256 for every path in `results/hwr/giza/c1-manifest.json` — all listed artifact hashes match the current bytes.
3. `dotnet build src/Truth.Catalogue/Truth.Catalogue.csproj -c Release -o C:\\Users\\ppotepa\\AppData\\Local\\Temp\\hwr-review\\catalogue` — exit 0, 0 errors, 0 warnings.
4. Imported `tests/hwr/catalogue.py`, redirected its Release DLL and temporary database to the isolated temp directory, and ran `check(...)` — exit 0. Checks covered no-sidecar unavailable response, 100 exported catalogue members, rejection of stale revision and bad seed/catalogue hashes, rejection of duplicate card identity, successful current sidecar publication, eight protected Solar System/preselected targets, allowed exchange of an unprotected pilot member, stale-card suppression after catalogue revision, and continued 100-member export.

## Findings and limits

- GIZA status is `R02 replay blocked; fallback analytic geometry controls passed`. The manifest names the absent inputs: two R02 source objects with expected digests, rights/license record, `run.py`, pinned replay environment, and separate 75-row crossmatch. Expected acceptance counts (75 stars, 750 minima, 78 triangles, 75 crossmatch rows) remain unobserved, not reproduced.
- Geometry controls use constructed unit-sphere examples only and meet the registered `1e-8 degree` tolerance. No site coordinates, chronology, visibility, GIZA outcomes, scan, or significance result were used.
- No defect was found in the exercised catalogue API/protection path. This is a deterministic integration check of the current code and fixture; it does not establish independent scientific validity of any published host state or card content.
- Pending: independently replay A/B source ingestion, host identity/shared-state handling, missing-RV behavior, reference comparison, no-leakage constraints, and output ordering when their frozen inputs and commands are available.

## Refreshed GIZA and NASA capture checks

After the coordinator normalized the checked-in geometry JSON to LF, I reran the geometry script to a separate temporary file. All four cases passed, the temporary output was byte-identical to the checked-in output, and a fresh SHA-256 recomputation matched every artifact entry in the refreshed GIZA manifest. Its geometry digest is `5f0234d9ffa98092eb7c1a2c532aafb028075a2107019e96fbe98866f1604104`.

Independently decompressed and inspected `sources/hwr-nasa-check/pscomppars.vot.gz`: receipt digest and byte count match; HTTP status is 200; TAP `QUERY_STATUS` is `OK`; one table contains eight fields and 6,476 rows; the recorded URL includes `MAXREC=100000`. This establishes the captured response itself was not marked overflow. The independent all-fields/order comparison in `analysis/hwr/nasa_overflow.py` cannot yet be completed because the frozen reference CSV has not arrived.

The reference CSV is now present. I ran `python analysis/hwr/nasa_overflow.py`; it passed with TAP status `OK` and 6,476 ordered rows matching across all eight fields. CSV SHA-256: `28c7bef118d70d29d044578afa416eb7aa5a4dd53432f7a4015cd4c18f106011`; compressed VOTable SHA-256: `477fdde0421861aba66bce0d3cecc352dca35b2ccbe9fa6da0eeebf90030fab2`; the receipt's uncompressed-body digest remains `5f205b8db1b8f9e54e6940ced67920a0b4ba81dfb686e3d436d318d1e4710f09`.

## P-0050 tidal-bound check

Independently derived the bound from the Jacobian of `a(r) = -v^2 r/|r|^2` in the spherical logarithmic potential. Its radial and transverse eigenvalues have magnitude `v^2/r^2`; therefore the spectral norm is `v^2/r^2`. With the registered 8 kpc observer radius and 4 pc maximum separation, every point on a source-observer segment has `r >= 7996 pc`. The differential acceleration is consequently bounded by `(220 km/s)^2/(7996 pc)^2 * 4 pc`. Identical initial positions and velocities make the relative displacement difference at ten Julian years no larger than half this acceleration bound times `T^2`. Dividing by the 1 pc endpoint-distance lower bound and applying `asin` gives the angular bound.

Independent standard-library arithmetic reproduced: `T = 315576000 s`, Jacobian norm `7.950577957499723e-31 s^-2`, differential acceleration `9.813168065342528e-17 km/s^2`, displacement `4.886379297424059 km`, and direction bound `3.266342812608001e-05 mas`. These agree with `results/hwr/tidal-bound.json` to floating-point rounding and are far below 1 mas. No derivation or arithmetic defect found under the stated envelopes.

Scope remains conditional: this bounds the model difference in the simultaneous source-observer relative direction for the specified smooth spherical potential and distance envelope. It is not a measured residual, historical-sky validation, empirical improvement, or evidence that a visit-level correction beats B2. It also does not test the omitted disk/bulge structure, aberration, binary accelerations, or retarded-direction effects. The endpoint-distance lower bound should refer explicitly to the B2 relative vector at evaluation time (the denominator used for the direction comparison) in any future protocol revision; current wording is understandable but could be made unambiguous.
