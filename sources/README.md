# Source register (initial reading, 2026-12-10)

The [sibling inventory](../docs/SIBLING-CONTEXT.md) pins the repositories examined for the development pilot. The [CO source record](P-0002-source.md) identifies the measured frequencies, their hyperfine weights, separate catalogue values, uncertainty definitions and original source hashes.

Evidence classes: primary paper/official documentation, sibling proposal or computation, planned source. Links inspected at abstract/landing-page level unless noted; not a full literature review. A source supports only its stated scope. Pin data releases and licenses and preserve checksums before download/reuse.

| ID | Source | Use / scope |
|---|---|---|
| S001 | [ASAP Information Distortion](https://github.com/clickbytes/ASAP/blob/main/docs/INFORMATION-DISTORTION.md), [I-0010](https://github.com/clickbytes/ASAP/blob/main/iterations/I-0010.md) | internal exploratory evidence, different targets and reference definitions; no absolute ground truth for sky |
| S002 | [Stenner, Gauthier, Neifeld, Nature 425 (2003)](https://doi.org/10.1038/nature02016) | fast-light group speed and information arrival test; abstract inspected |
| S003 | [Stenner et al., PRL 94 053902 (2005)](https://doi.org/10.1103/PhysRevLett.94.053902) | slow group velocity vs information velocity; abstract inspected |
| S004 | [Kostelecky and Russell, Data Tables for Lorentz and CPT Violation](https://doi.org/10.1103/RevModPhys.83.11), [updated arXiv record](https://arxiv.org/abs/0801.0287) | empirical constraints by sector; no specific coefficient adopted yet |
| S005 | [LIGO/Virgo GW170817 and GRB170817A](https://doi.org/10.3847/2041-8213/aa920c) | relative gravity/light propagation bound under emission assumptions, abstract and official summary |
| S006 | [Search for Ultralight Dark Matter from Long-Term Frequency Comparisons of Optical and Microwave Atomic Clocks, PRL 129 241301 (2022)](https://doi.org/10.1103/PhysRevLett.129.241301) | example differential field-sensitive matter measurement and limits; not FTL |
| S007 | [NUBASE2020](https://doi.org/10.1088/1674-1137/abddae) | 3340 ground-state nuclide entries and 1938 isomers, including estimates for unobserved species; no assertion that all measured |
| S008 | [NIST Atomic Spectra Database](https://www.nist.gov/pml/atomic-spectra-database) | measured/evaluated atomic/ion spectra, levels and transition probabilities where available; not all isotope shifts |
| S009 | [ExoMol 2024](https://doi.org/10.1016/j.jqsrt.2024.109083) | 91 molecules, 224 isotopologues, almost 10^12 transitions in that release; not universal chemical coverage |
| S010 | [ESO instrument summary](https://www.eso.org/sci/facilities/lpo/cfp/cfp103/instrument_summary.html) | MUSE spatial spectroscopy and ESPRESSO high resolution / reference fibres |
| S011 | [HITRAN](https://hitran.org/), [JINA REACLIB](https://reaclib.jinaweb.org/), [SkyNet](https://jonaslippuner.com/research/skynet/) | planned data/solver evaluation; not ingested |
| S012 | [PySCF](https://pyscf.org/), [Psi4](https://psicode.org/), [Quantum ESPRESSO](https://www.quantum-espresso.org/), [ExoMol](https://www.exomol.com/) | candidate toolchain, versions not installed or benchmarked |
| S013 | [Sibling audit](../docs/DEPENDENCIES.md) | reviewed versions and boundaries; internal proposals not independent verification |

## Claim ledger
No empirical TRUTH claims. Hypotheses H-H01, H-M01, H-M02, H-F01, H-F02 are proposed in HYPOTHESIS.md. Standard causality is the null assumption; the causal-support argument is a conditional deduction, not an experiment. First protocol P-0001 is proposed, not frozen or executed. No measured medium or FTL result.

## Repository source collection

The [source and integration report](../docs/SIBLING-CONTEXT.md) identifies concrete inputs for each TRUTH track. The [revision manifest](sibling-revisions.json) records the acquired commits, file counts, nested pins, historical document identifiers and verified source digests. The [local full-text index](checkouts/context.sqlite) and [working copies](checkouts/) can be restored using the commands in the report.
