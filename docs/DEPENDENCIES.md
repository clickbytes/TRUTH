# Sibling repository audit — 2026-12-10

TRUTH was an empty public repo before initialization. The accessible clickbytes list was enumerated (63 returned repositories). Relevant README or selected documents were inspected, not every source file or independently reproduced result. The exact user-mentioned SPECIAL-THEORY-OF-RELATIVITY and ANDROMEDA names did not resolve through the connector; SPECIAL-THEORY-OF-OBJECTIVITY and GERG were found and inspected instead. This is an evidence/role audit, not a full scientific code review. No other repository was changed.

| Project and inspected document | Blob SHA (not a commit pin) | Role and boundary |
|---|---|---|
| [ASAP distortion](https://github.com/clickbytes/ASAP/blob/main/docs/INFORMATION-DISTORTION.md), [dependency audit](https://github.com/clickbytes/ASAP/blob/main/docs/DEPENDENCIES.md) | audit 4f97d63b75a38cbae784b97d288b12bf698a0ca0 | owns distortion definitions, calibrated comparisons, population selection and archive replay; results not independently re-run here |
| [ASAP observation demo](https://github.com/clickbytes/ASAP-SPACE-FINGERPRINTS/blob/main/README.md) | 4abd4252aee77d27355670743cb9a8bb6465ce7f | synthetic optical/FUV and geometry demo, raw/calibrated difference; not empirical detector |
| [NICEIL master research](https://github.com/clickbytes/NICEIL/blob/main/NICEIL_MASTER_RESEARCH.md) | e8817cbafa4933f686cb856dff2791e5c95c882d | existing nuclear state/configuration landscape incl hypothetical; don't rebuild |
| [BABE README](https://github.com/clickbytes/BABE/blob/main/README.md) | 3cad3ad81ec9d90da695eb0696786ba2ee8eb3ff | weighted conservation-constrained matter transformations; primordial/cosmic variants speculative/refuted in part |
| [MATTER README](https://github.com/clickbytes/MATTER/blob/main/README.md) | 8f985df60b720518b39b9e47a9618c730922671f | cross-scale provenance/relations and reductions; existing SQL alternatives are comparators |
| [GERG README](https://github.com/clickbytes/GERG/blob/main/README.md) | 415d8651a9d2774bc11a5fb9423ebc6e499a15ea | Window simulation and recoverability, not evidence of life or new physics |
| [SPECIAL-THEORY-OF-OBJECTIVITY README](https://github.com/clickbytes/SPECIAL-THEORY-OF-OBJECTIVITY/blob/main/README.md) | 92bff6cac53e4d0254a562439f74aa3f93014e61 | proposal: five admissible description changes; causal class retained, c not derived; O6 differential ratio conditional, not empirical confirmation |
| [Objectivity correspondence](https://github.com/clickbytes/SPECIAL-THEORY-OF-OBJECTIVITY/blob/main/docs/correspondence.md) | eccf8c36b82851e9c4cc9fd5168b6e4b6beca0b9 | invariant ratios and clocks; preserve correspondence limit |
| [objectivity README](https://github.com/clickbytes/objectivity/blob/main/README.md) | 3a0fddc2e618269bd5845c4f36d2582627143438 | sibling proposal and trace-based framework, not separate confirmation |
| [AVED hypothesis](https://github.com/clickbytes/AVED/blob/main/HYPOTHESIS.md) | 5b029f6a00635afcaedd6d2354e7327d934d96ab | scalar potential tangency and inflation conditional; no FTL prediction, no validated lab coupling |
| [SEED README](https://github.com/clickbytes/SEED/blob/master/README.md) | 2490a82928d625e4c894757dad64f8b8c4f39145 | dimensionless inputs and conditional criticality; no successful universal seed |
| [time-matters README](https://github.com/clickbytes/time-matters/blob/main/README.md) | b053d96e18b4babd931d7600dce0eff833bd1b41 | relational clocks, explicit separation of rate and causal structure |
| [mass-confusion README](https://github.com/clickbytes/mass-confusion/blob/main/README.md) | 6728c20fe4261e17f8a6a67c8a8dbb255394e2c3 | differential matter scale conjectures, not evidence |
| [SENSILICA README](https://github.com/clickbytes/SENSILICA/blob/main/README.md) | 6f1e035638934f7afa71c6c34d8e99b935a4b091 | measured workload/budget hardware co-design; human safety nonnegotiable |
| [NOVA README](https://github.com/clickbytes/NOVA/blob/main/README.md) | 810ed6e894bbffde71e3a50362746d96f4b41383 | experimental REL core; benchmark before use, no claim of faster physics |
| [research-boilerplate](https://github.com/clickbytes/research-boilerplate/blob/main/README.md) | a3682f70f6cdadfaa6cadb9f8b072dcddcb722 | append-only research records, reproduction gates; full tooling not yet installed |

Other projects referenced in ASAP's own audit (not individually re-read this iteration): dessert (high-energy matching), time-matters-paradox-studies (timing controls), half-life-3 (chronometer controls), fate-of-carbon (material history), quasars (astrophysical context). Treat as optional references, not required dependencies. ASAP has an actual pinned submodule registry; TRUTH does not yet have any gitlinks. Do not claim integration merely from links.

## Proposed integration contract
TRUTH owns detector/material response, inverse instrument design, causal test protocol. ASAP owns science target/selection evaluation; GERG forward observation windows; NICEIL/BABE state and trajectory; MATTER metadata/provenance; Objectivity/AVED/SEED/time-matters conditional models; SENSILICA/NOVA optional benchmarked implementation. Pin commit IDs and check licenses before importing any code/data, do not recursively clone all siblings by default. First use read-only adapters or exported manifests; no shared API assumed to exist. Avoid evidence double counting when two projects share data.

## Follow-up checkout audit

The [full repository scan](SIBLING-CONTEXT.md) adds commit and tree IDs, available data and code, historical submodule pins, licence files and a searchable local catalogue. It identifies the original ANDROMEDA documents inside GERG and records the corrected research-boilerplate README blob. The [version manifest](../sources/sibling-revisions.json) preserves both the historical entries and the identifiers verified against the acquired Git objects.
