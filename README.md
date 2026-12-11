# TRUTH — Tracer Reconstruction Using Tunable Hyperspectroscopy

**Preserve information. Reconstruct matter. Test the limits of observation.**

**Research status.** TRUTH has a reproducible extraction from archival astronomical data, synthetic instrument and receiver studies, molecular reference calculations and measured software benchmarks. Independent validation of instrument performance, material response and physical timing remains open.

## Mission

ASAP studies how measurement, acquisition, selection and inference distort information about matter. TRUTH reverses the design problem: identify what must be recovered, design an instrument or material to preserve it, and test the result against known truth, strong baselines and independent calibration.

The owner's long-range aspiration (the **holy grail**) is a material that can detect genuinely new information about an event before a vacuum light signal from that event arrives. Under standard relativistic local quantum field theory this is not possible. No known element, isotope, molecule, entanglement protocol or fast-light medium is known to do this. TRUTH will test bounded alternatives only after specifying the physical coupling and causal model. Failure of this branch is a valid result and must not obstruct the practical instrument.

```mermaid
flowchart TD
    A["ASAP: distortion taxonomy & reference measurements"] --> B["TRUTH: shared measurement contract"]
    B --> H["H — existing hardware and calibration"]
    B --> M["M — isotope / molecular / material inverse design"]
    M --> F["F — frontier fields and causal limits"]
    H --> X["X — integrate validated improvements"]
    M --> X
    F -. "Only independently validated results" .-> X
    N["NICEIL + BABE: nuclear states and histories"] --> M
    G["GERG: observation windows"] --> B
    O["Objectivity + AVED + SEED + time-matters"] -. "conditional models, not evidence" .-> F
    T["MATTER: provenance / context"] --> B
    S["SENSILICA + NOVA: measured compute tradeoffs"] --> H
```

| Workstream | Scope | Initial goal |
| --- | --- | --- |
| H | Existing detectors, optical paths, simultaneous calibration, fusion | Recover injected line positions and flux ratios at matched photons/time |
| M | Nuclear atlas, atomic states, molecules, solids, material response | Find Pareto improvements over conventional references |
| F (within M) | Field-sensitive matter, causality and signal speed | Separate prompt detection, prediction, fast group velocity and new information |
| X | Integration | Independent demonstration at equal resources |

H and M are the primary tracks. F is a gated research subtrack. The reference scientific implementations use C# on .NET 10.

| Track | Available today | What remains open |
|---|---|---|
| H | [13,248 synthetic pilot trials](iterations/I-0002.md), a [57-channel archival spectrum](iterations/I-0010.md) and [10,240 paired synthetic line-recovery trials](iterations/I-0014.md). | Empirical covariance, aperture-matched flux references, independently calibrated data and a final evaluation split. |
| M | [Measured CO line inputs](iterations/I-0003.md) and a [comparison of two isotope mass conventions](iterations/I-0013.md). | [¹²CO uncertainty semantics](iterations/I-0009.md), an independent molecular family and measured material response. |
| F | [Noiseless receiver controls](iterations/I-0004.md), [white-noise false alarms](iterations/I-0012.md) and [correlated-noise controls](iterations/I-0015.md). | Independent physical timing, source choices and detector calibration. |

The [next-measurement sprint](iterations/I-0038-next-measurement-hour.md) adds an auditable TRAPPIST-1 e card to the [100-world catalogue](src/Truth.Catalogue/README.md). Current findings and negative results are tracked in [FINDING.MD](FINDING.MD).

The [paired-visit follow-up](iterations/I-0048-paired-visit-hour.md) adds native JWST timing provenance and a separate readiness panel. The paired comparison remains unresolved. [Scoped evidence and falsifiers](claims/paired-visit-readiness.md)

[Comparison of the two TRAPPIST-1 e iterations (Polish)](docs/COMPARISON-TRAPPIST-1.md) shows what changed, which checks failed and what would resolve the comparison.

## Run the reference checks

The [historical host pilot](iterations/I-0049-hwr.md) traces seven catalogue worlds to their host astrometry, tests space-motion and emission-time calculations against controlled references, and records the GIZA replay gate. The [catalogue](src/Truth.Catalogue/README.md) can display the versioned pilot cards at `/hwr.html`.

From the repository root with .NET 10, these checks build the scientific programs, test deterministic scheduling and interrupted-run recovery, replay the timing controls and reproduce the archived H and M calculations.

```powershell
dotnet build TRUTH.slnx -c Release
dotnet run --no-build -c Release --project tests/Truth.Checks
dotnet run --no-build -c Release --project tests/Truth.CliChecks
dotnet run --no-build -c Release --project tests/Truth.CausalChecks
dotnet run --no-build -c Release --project tests/Truth.ArchiveChecks
dotnet run --no-build -c Release --project analysis/Truth.CentroidBaseline -- audit --run results/P-0005-development-001
```

For execution with a worker limit and single-trial replay, see the [pilot CLI](src/Truth.Cli/README.md). Local sibling checkouts are needed only to repeat the [source inventory](docs/SIBLING-CONTEXT.md). The [GPU experiment](analysis/Truth.Acceleration/README.md) has its own package lock and CUDA device requirements.

The [calibrated centroid comparison](iterations/I-0006.md) uses disjoint training and evaluation scenes. The [checkpoint benchmark](iterations/I-0008.md) measures the final runner at 12 and 16 workers.

The [native ESO input inventory](iterations/I-0007.md) identifies the NGC 628 PHANGS-MUSE cube. A [second CADC download](iterations/I-0017.md) reproduced the spectrum for a fixed 3 arcsec aperture. Independent geometry and flux reductions agreed on 705 pixels and all 57 channels. The reported errors include diagonal variance only. The [catalogue footprint check](iterations/I-0011.md) found all 705 pixels outside the segmented nebular regions.

## Research documents

- [Living findings register](FINDING.MD)

- [Master research plan](docs/MASTER-RESEARCH.md)
- [TRUTH-H: hardware](docs/HARDWARE.md)
- [TRUTH-M: matter and molecular design](docs/MATTER-DESIGN.md)
- [TRUTH-F: frontier fields and causal tests](docs/FRONTIER.md)
- [Experiment and benchmark contracts](protocols/P-0001.md)
- [Roadmap and gates](docs/ROADMAP.md)
- [100-world catalogue implementation and agent coordination plan (Polish)](docs/WORLD-CATALOGUE-PLAN.md)
- [100-world catalogue pilot report and evidence (Polish)](iterations/I-0027-world-catalogue.md)
- [Frozen world-seed protocol and replay package](sources/world-catalogue/README.md)
- [NASA spectroscopy coverage protocol and registry](sources/world-catalogue-coverage/README.md)
- [Sibling repository audit](docs/DEPENDENCIES.md)
- [Sources and evidence ledger](sources/README.md)
- [Hypotheses and falsifiers](HYPOTHESIS.md)
- [Development evidence and falsifiers](claims/development.md)
- [C# and parallel execution decision](decisions/D-0002.md)
- [Agent operating instructions](AGENTS.md)

## Principles

A more sensitive detector does not change the speed of propagation. No algorithm may use future samples or inaccessible ground truth. Report both error and throughput; reject a filter that merely destroys information. Real physical transformations (redshift, Doppler, lensing, absorption) are not automatically errors. All empirical claims need a declared reference, uncertainty, control, reproducible code and independent validation. No unmeasured value is silently treated as known.

Hardware, materials and held-out scientific validation remain open.
