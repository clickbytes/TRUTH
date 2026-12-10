# Proposed roadmap and measurable gates

The [source audit](../iterations/I-0001.md), [H development pilot](../iterations/I-0002.md), [CO positive control](../iterations/I-0003.md), [causal software control](../iterations/I-0004.md) and [compute comparison](../iterations/I-0005.md) have reproducible records. This ordering tracks scientific gates. H and M can proceed concurrently, F is conditional, and X requires validated gains.

| ID | Work | Deliverable | Exit condition |
|---|---|---|---|
| R00 | Definition and audit | charter, sources, interfaces | scope and references recorded; owner review |
| H01 | Distortion taxonomy and baseline | raw data contract, error budget | named observables and independent references |
| H02 | Digital twin | native pixel simulation | test conservation, noise, PSF/LSF and calibration injections |
| H03 | Conventional calibration | reproducible estimators | injected lines recovered and uncertainty tested |
| H04 | Spatial / spectral acquisition | IFU/replay + selection | matched time, photon budget and blind data |
| H05 | Multi-channel tradeoffs | ablation, timing, SNR | no unaccounted overhead or selection |
| H06 | Lab validation | independently calibrated spectra | repeatable gains or documented null |
| M01 | Evaluated nuclear atlas | source/version/uncertainty manifest | reproduce known masses/states; no invented records |
| M02 | Sparse 7D trajectories | reaction graph, convergence | conserved quantities and independent solver comparison |
| M03 | Atomic response | verified energies and widths | held-out lines and uncertainties |
| M04 | Molecules/isotopologues | graph generator, spectroscopy benchmark | physical feasibility and held-out isotope shifts |
| M05 | Material response | susceptibility / noise / stability records | validated response and causal checks |
| M06 | Inverse design | Pareto candidates | outperform strong reference in digital twin or report failure |
| M07 | Hypothetical nuclei/elements | model ensemble and exclusions | explicit survival/availability gate; conditional only |
| M08 | Lab candidate validation | external measured spectra | independently reproduce gain, reject infeasible media |
| F00 | Causal null and fast-light study | proof/reproduction | distinguish all speed definitions |
| F01 | Field and coupling literature | model/constraint inventory | finite candidate or documented no-go |
| F02 | Theory viability | action, cones, stability, constraints | recover tested physics, identify discriminating observable |
| F03 | Field-sensitive candidate | response and sensitivity | identifiable finite effect with realistic noise |
| F04 | Timing test | frozen protocol and independent results | fresh-bit endpoint and full causal/uncertainty controls |
| X01 | Integrate validated H/M outputs | matched-resource demonstrator | held-out performance and ablation |
| X02 | External validation | reproduction package | independent reproduction; limitations and negative results |

### Dependency graph

```mermaid
flowchart LR
 R00 --> H01 --> H02 --> H03 --> H04 --> H05 --> H06
 R00 --> M01 --> M02
 M01 --> M03 --> M04 --> M05 --> M06 --> M08
 M02 --> M07
 H02 --> M06
 R00 --> F00 --> F01 --> F02 --> F03 --> F04
 H06 --> X01
 M08 --> X01
 F04 -. "only validated compatible output" .-> X01
 X01 --> X02
```

### First work packet

Implement P-0001 without claiming real-world results. Start with standard calibrated spectrograph and reference arm; inject known spectral drift, PSF mixing, photon noise and actual throughput penalty. Compare full spatial reference with integrated-only, and calibrated baseline with proposed measurement. Freeze seeds and holdouts. If no gain, improve baseline or stop specific configuration, not redefine outcome.

Parallel M: validate nominal isotope shift against measured/held-out CO spectra; catalogue known molecular/atomic references across relevant band; choose one accessible measured medium. Parallel F: reproduce published distinction between pulse peak and information; derive a no-go for a causal linear detector and log its domain. F beyond this is blocked until a finite physical alternative is specified.

Track statuses include proposed, protocol-frozen, implemented, reproduced, independently validated, failed and blocked. The H02/H03 development subset has a runnable simulation and regression checks. Full gate acceptance requires the remaining instrument effects, budgets and validation in P-0001. R00 awaits owner review. All scientific exit conditions remain open.

### Results guiding the next work packet

| Track | Completed check | Next discriminating input |
|---|---|---|
| H | A [repeat acquisition](../iterations/I-0017.md) reproduced one native spectrum. Its footprint has [no catalogue counterpart](../iterations/I-0011.md). Two matched-resource fits were compared on [synthetic paired exposures](../iterations/I-0014.md). | Register a region by its segmentation mask, match PSF and line definition, then obtain independent exposure or residual data for covariance. |
| M | Replacing integer masses with evaluated neutral-atom masses [increased the CO model discrepancy](../iterations/I-0013.md). | Obtain the primary laboratory paper to resolve its [uncertainty definition](../iterations/I-0009.md) before assigning significance. |
| F | Two paired source signs gave the same early alarms in the [white-noise simulation](../iterations/I-0012.md). [AR(1) noise](../iterations/I-0015.md) changed the expected crossing frequency. | Characterize real receiver noise and clocks independently before using this software control to design a physical timing comparison. |
