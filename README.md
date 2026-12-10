# TRUTH — Tracer Reconstruction Using Tunable Hyperspectroscopy

**Preserve information. Reconstruct matter. Test the limits of observation.**

**Research status.** TRUTH is an instrument and materials research programme with a synthetic development pilot and measured software benchmarks. Astronomical, instrument and laboratory validation remain open.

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
| H | [414 configurations and 13,248 synthetic trials](iterations/I-0002.md). The [CPU/GPU comparison](iterations/I-0005.md) includes paired end-to-end CPU timings and an isolated GPU pixel benchmark. | Stronger calibrated estimators, real detector effects, independent spectra and a final evaluation split. |
| M | [CO rotational isotope shift](iterations/I-0003.md) from two measured ¹³CO hyperfine components and a ¹²CO line. The fit-derived catalogue comparison is recorded separately. | Empirical uncertainty of the ¹²CO input, independent replication and response of a usable material. |
| F | [36 deterministic receiver traces](iterations/I-0004.md) with a sham, a delayed signal and a causal reshaping filter. | Independent physical timing, source choices and detector calibration. |

## Run the reference checks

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

The [native ESO input inventory](iterations/I-0007.md) identifies the NGC 628 PHANGS-MUSE cube. The [observational baseline](iterations/I-0010.md) uses the collaboration's CADC release to recover a spectrum in a fixed 3 arcsec aperture. An independent implementation reproduced the 705-pixel membership and all 57 channel sums. The reported errors include diagonal variance only.

## Research documents

- [Master research plan](docs/MASTER-RESEARCH.md)
- [TRUTH-H: hardware](docs/HARDWARE.md)
- [TRUTH-M: matter and molecular design](docs/MATTER-DESIGN.md)
- [TRUTH-F: frontier fields and causal tests](docs/FRONTIER.md)
- [Experiment and benchmark contracts](protocols/P-0001.md)
- [Roadmap and gates](docs/ROADMAP.md)
- [Sibling repository audit](docs/DEPENDENCIES.md)
- [Sources and evidence ledger](sources/README.md)
- [Hypotheses and falsifiers](HYPOTHESIS.md)
- [Development evidence and falsifiers](claims/development.md)
- [C# and parallel execution decision](decisions/D-0002.md)
- [Agent operating instructions](AGENTS.md)

## Principles

A more sensitive detector does not change the speed of propagation. No algorithm may use future samples or inaccessible ground truth. Report both error and throughput; reject a filter that merely destroys information. Real physical transformations (redshift, Doppler, lensing, absorption) are not automatically errors. All empirical claims need a declared reference, uncertainty, control, reproducible code and independent validation. No unmeasured value is silently treated as known.

Hardware, materials and held-out scientific validation remain open.
