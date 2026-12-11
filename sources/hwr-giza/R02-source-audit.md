# HWR-GIZA R02 source audit (C1 fallback)

Status: **blocked for replay; fallback geometry control completed** under P-0048.

## Objects and provenance

P-0048 requires an audit of two R02 source objects before replay. The approved plan does not name those objects, give expected SHA-256 values, identify a distribution location, or state reuse rights. No R02 bytes, `run.py`, environment lock, or separate crossmatch were found in this checkout or in the searched `D:\Git\physics` directory. The plan's recorded earlier search also reports no `GIZA_R02*` files in `Downloads`.

| Object | Expected identity | Bytes available | Computed SHA-256 | Rights / license |
|---|---|---:|---|---|
| R02 source object 1 | Missing; filename and expected digest not supplied | No | Missing | Unknown |
| R02 source object 2 | Missing; filename and expected digest not supplied | No | Missing | Unknown |
| Separate 75-row crossmatch | Required by plan; identity and expected digest not supplied | No | Missing | Unknown |
| `run.py` and pinned environment | Required for replay; identity not supplied | No | Missing | Unknown |

No digest was inferred from filenames, search results, or the expected output counts. Replay cannot be attempted until the owner supplies the exact source identities, bytes, expected hashes, rights information, and pinned runtime. Expected replay accounting remains 75 stars, 750 minima, 78 triangle records, and 75 separate crossmatch rows; these are acceptance counts, not observed counts.

## Fallback input requirements

No GIZA sites or outcomes are used by the fallback. A future geodetic record must include, per site and epoch:

- coordinate values and units, surveyed reference frame and realization, reference epoch, datum/geoid model, and transformation chain;
- coordinate covariance or stated component uncertainties, correlation assumptions, survey instrument, calibration, and provenance;
- event chronology in a named time scale, clock source, synchronization uncertainty, and any leap-second conversion;
- line of sight / baseline geometry, horizon and elevation masks, terrain or obstruction model, and the rule defining visibility;
- missingness and exclusion reasons, recorded before computing any site result.

The requested measurements and all their uncertainties remain **missing**, not zero. No scan or global significance calculation is authorized by this record.
