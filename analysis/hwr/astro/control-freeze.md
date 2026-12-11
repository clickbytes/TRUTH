# Astro controlled-run freeze — P-0048

Status: frozen before implementation execution and before viewing the A1 pilot output.
Question: on admitted astrometric states, what are the angular differences between B0 fixed direction, B1 proper-motion-only propagation and B2 uniform space motion at a common observation epoch; can a Solar System barycentre observer solve the emission time without exceeding a 1 s light-time residual?

## Frozen inputs and scope

- Protocol: `protocols/P-0048.md`; input revision `fd136de73c56f5c652c0d8c9f3189bf4a91003b5`; seed SHA-256 `42da5d3129ad4771519b40d71c302811963dabd24112872126434bb22823d6cf`.
- Include all seven named pilot planets when A1 provides them; do not filter by residual. The controlled 1000 pc case is synthetic and excluded from archive coverage.
- Gaia DR3 astrometry is treated as ICRS at Julian epoch 2016.0. Angular rates use Gaia `pmra = mu_alpha*cos(dec)`. Angles are radians internally, distance parsecs, radial velocity km/s, epoch Julian years; ERFA receives its documented units.
- Evaluation observer event: Solar System barycentre fixed at ICRS origin, coordinate time `JD(TDB)=2461041.5`, exactly 10 Julian years (3652.5 d) after Gaia's reference Julian epoch `J2016.0 = JD(TCB)=2457389.0`. ERFA `tdbtcb` maps the reception event to TCB for propagation, and `tcbtdb` maps the solved emission event back to TDB for reporting. This is a geometric control, not a topocentric observation.
- Gaia DR3 astrometric parameters and proper motions use TCB; ERFA `starpv` documents proper motions as rates with respect to TCB. The reference is represented in TCB and rates are passed directly to `starpv`. For the ERFA `pmsafe` cross-check, proper-motion rates are scaled by the IAU linear TCB/TDB rate factor `1.00000001550519768`. This time-scale conversion is recorded; no claim is made that the simplified uniform-motion model reproduces Gaia's full relativistic observation model.
- Light-time convention: flat-spacetime coordinate distance/c in the same inertial ICRS frame, c=299792.458 km/s; use retarded source position for emission and observer position at reception. No Galactic potential, gravitational delay, Solar-system ephemeris, aberration, parallax factor, or cosmological terms.

## Synthetic cases fixed before execution

Each row is a truth at reference epoch. RA is wrapped to [0,360); proper motion is (mu_alpha*cos(dec), mu_delta) in mas/yr, parallax in mas, radial velocity positive receding in km/s.

| case | RA deg | Dec deg | pmRA* | pmDec | parallax | RV | purpose |
|---|---:|---:|---:|---:|---:|---:|---|
| stationary | 45 | 20 | 0 | 0 | 100 | 0 | analytic fixed-direction / finite distance |
| high-motion | 120 | -30 | 1000 | -500 | 100 | 50 | large angular displacement and perspective |
| RA-wrap | 359.999 | 0.2 | 900 | 0 | 100 | -20 | RA wrap and unit-vector comparison |
| near-pole | 10 | 89.999 | 500 | 100 | 100 | 30 | coordinate singularity / pmRA* convention |
| 1000-pc | 250 | 10 | 25 | -12 | 1 | 15 | controlled distance, separate from archive counts |
| missing-RV | 15 | -60 | 50 | 20 | 20 | missing | B1 admitted; B2/emission solution unavailable |
| invalid-parallax | 210 | 40 | 80 | -30 | 0 | 10 | B0/B1 direction only; B2 must reject nonpositive distance |

B0 holds the catalog unit direction fixed. B1 integrates the tangent proper-motion vector at constant angular rate on the unit sphere; no distance or radial velocity is used. For B2, catalog RA/Dec are observer-apparent directions at reference epoch. ERFA `starpv` converts these observables to barycentric position+velocity; its position is the source position at emission, and the coordinate direction at the catalog epoch is reconstructed by advancing that position by velocity times reference distance/c, per ERFA's documented convention. The resulting simultaneous position and velocity are advanced linearly in the same ICRS frame. Missing/nonpositive parallax or missing RV excludes B2 for that row with an explicit reason; it never becomes zero. The reception apparent direction is evaluated by the retarded-time solver; do not apply a second reference light-time correction.

## Uncertainty and coverage

- Synthetic input covariance is diagonal in parameter order `(ra*, dec, pmra*, pmdec, parallax, RV)` with standard deviations `(0.1 mas, 0.1 mas, 0.1 mas/yr, 0.1 mas/yr, 0.1 mas, 1 km/s)`; the RA term is tangent-plane `ra*=ra*cos(dec)`. No cross-correlation is assumed in this controlled test. This is a numerical design covariance, not Gaia measurement uncertainty.
- Seed 48. Draw 10,000 independent multivariate-normal perturbations per admissible truth, split in order into 5,000 calibration draws and 5,000 held-out pseudo-observation draws. Propagate each sample to the fixed observation epoch. The 95% spherical-cap radius is the 95th percentile of calibration-draw angular separations from the propagated noiseless truth. Coverage is the share of held-out propagated pseudo-observations within that fixed radius of the truth; report the 5,000 denominator and binomial standard error. These synthetic draws test code and local uncertainty transport only.
- Compare the B2 retarded apparent direction against ERFA `pmsafe` output at the same reception epoch/frame/convention for fully admitted synthetic cases. Acceptance: maximum angular separation <=1 mas over all such cases. B0/B1/B2 rows and exclusions all retained. The B2 simultaneous position direction is reported separately and is never compared to an apparent catalog direction.

## Observer/emission control

For each B2-admitted control, use `r_source(t)=r_ref + v*(t-t_ref)` where `r_ref` is the simultaneous barycentric position at the catalog epoch reconstructed above, then solve `t_emit = t_obs - ||r_source(t_emit)-r_observer(t_obs)||/c` by fixed point iteration initialized by reception distance/c; stop only when the time update is <=1e-6 s, cap at 100 iterations, record iteration count and final independently recomputed residual. Acceptance: residual <=1 s. Observer is the fixed ICRS barycentre above. Report line-of-sight angular direction at reception and retarded emission, plus emission epoch; do not call the difference an observed parallax or a measurement.

## Environment and execution

- Reference implementation: Python 3.14.7, NumPy 2.5.4, pyerfa 2.0.1.5, matching existing P-0021 locked environment; environment versions captured in `results/hwr/astro/environment.json` before the run. No network access or GPU. One process; deterministic NumPy generator `PCG64(48)`.
- Source and tests in `analysis/hwr/astro/` and `tests/hwr/astro/`; run manifest and outputs in `results/hwr/astro/`.
- Real A1 rows are processed only after this freeze, through the versioned pilot-input schema. Host state is deduplicated by accepted Gaia identity, but planet rows and missing reasons are preserved.
- HWR-05 eligibility is judged only after this package: a proposed potential improvement requires a named independent reference, uncertainty model and specified Galactic potential. No potential is assumed by this protocol.

## Pre-outcome amendment history

- 2026-12-11, before implementation or outcomes: corrected the initially entered calendar-midnight epoch to exact Julian epoch J2016.0 (JD 2457389.0), and shifted reception to JD 2461041.5 to retain a 10-Julian-year baseline. This follows P-0048's J2016.0 convention.
- 2026-12-11, before implementation or outcomes: updated uncertainty design to use 5,000 calibration draws and a distinct 5,000 held-out pseudo-observation sample. The earlier same-sample coverage wording would have made coverage tautological.
- 2026-12-11, before implementation or outcomes: clarified ERFA `starpv` catalog apparent-state semantics from its local API documentation. B2 reconstructs simultaneous catalog-epoch position once, then propagates and retards at reception; avoids counting reference light time twice.
- 2026-12-11, before implementation outcomes: corrected the catalogue time scale to Gaia DR3 TCB and added ERFA TCB↔TDB conversion for the reception/emission events. Gaia documentation identifies the DR3 epoch and astrometric parameters as TCB; the P-0048 comparison remains a bounded uniform-space-motion model, not Gaia's complete observation model.
- 2026-12-11, after synthetic control run and before reading A1 pilot outcomes: added a separate real-input uncertainty adapter per coordinator direction. For Gaia DR3 rows, construct the published five-parameter covariance from all five formal errors and ten correlation coefficients, in catalog tangent order `(alpha*, dec, parallax, pmra*, pmdec)`. Missing errors or any missing correlations make the propagated ellipse unavailable; never substitute zero correlations. Propagate the full covariance through the B2 retarded apparent-direction map by central finite-difference Jacobian, condition on the catalog radial-velocity point value as fixed, and report a 2D tangent-plane 1-sigma covariance plus 95% Gaussian ellipse (chi-square 2 dof quantile 5.991464547). RV uncertainty/correlation is excluded by this conditional statement, not assumed as a measured zero. The real covariance stage is descriptive uncertainty propagation, not a held-out validation.
- After the first synthetic uncertainty run, five of 50,000 perturbations were excluded when emission-time iteration used differences of large absolute Julian dates: high-motion 2, near-pole 2, 1000-pc 1. This failed run is retained in `results/hwr/astro/initial-absolute-jd-failure.json`. Suspected cause: absolute-JD floating-point cancellation at the predeclared 1 microsecond convergence threshold; the original run did not capture exception text, so this diagnosis is not treated as proven. The solver was changed to iterate a delay relative to reception, then the same frozen seed and controls were rerun with zero excluded perturbations.
- Gaia time/frame/covariance documentation: [Gaia DR3 reference systems and time scales](https://gea.esac.esa.int/archive/documentation/GDR3/Data_processing/chap_cu3ast/sec_cu3ast_intro/ssec_cu3ast_intro_refsystems.html), [Gaia DR3 covariance transformation and propagation](https://gea.esac.esa.int/archive/documentation/GDR3/Data_processing/chap_cu3ast/sec_cu3ast_intro/ssec_cu3ast_intro_tansforms.html).
