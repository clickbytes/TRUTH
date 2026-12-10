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

H and M are the primary tracks. F is a gated research subtrack. The first H implementation runs a public synthetic pilot in C# on .NET 10. Its 414 configurations cover an integrated spectrograph, a simultaneous reference and two spatial channels. The [development report](iterations/I-0002.md) includes the complete trial archive, missing endpoints and measured CPU scaling.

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
- [Agent operating instructions](AGENTS.md)

## Principles

A more sensitive detector does not change the speed of propagation. No algorithm may use future samples or inaccessible ground truth. Report both error and throughput; reject a filter that merely destroys information. Real physical transformations (redshift, Doppler, lensing, absorption) are not automatically errors. All empirical claims need a declared reference, uncertainty, control, reproducible code and independent validation. No unmeasured value is silently treated as known.

Hardware, materials and held-out scientific validation remain open.
