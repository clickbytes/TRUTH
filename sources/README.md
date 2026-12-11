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
| S014 | [PHANGS-MUSE archive and paper attribution](P-0008-provenance.md), [CADC acquisition lock](P-0009-cutout-lock.json) | Native reduced NGC 628 spectrum, units, WCS, variance and retained source digests. |
| S015 | [Groves et al. release mask and geometry](../iterations/I-0011.md) | NGC 628 catalogue centers and the ESO DR1.1 segmentation image. The catalogue and cube share observational lineage. |
| S016 | [NIST isotope mass inputs](P-0013-mass-inputs.json), [primary CO uncertainty review](P-0010-mader-primary-source.md) | Evaluated neutral-atom masses, measured line provenance and unresolved uncertainty semantics. |
| S017 | [Frozen NASA Exoplanet Archive PSCompPars snapshot](world-catalogue/README.md), [I-0022](../iterations/I-0022.md) | Confirmed exoplanet identities, host names and composite system distances for the initial 100-world seed; not observation products or methane evidence. |
| S018 | [Frozen NASA Atmospheric Spectroscopy metadata snapshot](world-catalogue-coverage/README.md), [I-0023](../iterations/I-0023.md) | Exact-name coverage metadata for the seed identities; not file retrieval, unique visits, pipeline accounting or methane evidence. |
| S019 | [Youngblood et al. (2025), AJ 170, 342](https://doi.org/10.3847/1538-3881/ae0d88), [pinned LISM_map table](P-0021-source.json) | Published 164-target H I sightline table; pinned commit/blob, license, local checksum and field semantics are recorded for P-0021. The input compiles measurements from many sources and does not provide row-level censoring status. |
| S020 | [P-0023 frozen NASA spectra metadata](world-catalogue-coverage/README.md), [P-0028 product metadata inventory](product-metadata/README.md), [I-0028](../iterations/I-0028-product-metadata.md) | Listed spectrum records and paths for five exact-name seed matches; product rows are not verified downloads or unique visits. P-0028 keeps LHS 1140 b metadata-only. |
| S021 | [P-0029 provenance note](P-0029-source.md), reusing S019 / P-0021 | Reference boundary for the synthetic Solar-origin absorption calculation. The published sightlines are line-integrated and have no endpoint within 4 ly; they cannot validate a 1 ly voxel. No empirical rows are imported into P-0029. |
| S022 | [P-0034 bounded archive source record](P-0034-source.md) | Metadata-only EPOXI Earth HRII, EPOXI transit photometry, and Cassini Titan solar-occultation records; no spectra or image arrays retrieved. |
| S023 | [P-0032 archive holdings protocol](../protocols/P-0032.md), [Q-0032](../questions/Q-0032.md) | Prospective, metadata-only MAST holdings lookup for four P-0023 matches; LHS 1140 b and all associated identifiers are excluded. |
| S024 | [MAST CAOM field guide](https://mast.stsci.edu/api/v0/_c_a_o_mfields.html), [MAST API services](https://mast.stsci.edu/api/v0/_services.html), [P-0032 catalog](../results/archive-holdings/P-0032/catalog.json), [I-0032](../iterations/I-0032.md) | Public observation and product metadata; no science payloads downloaded. Response bodies remain local with checksums in the manifest. |
| S025 | [P-0039 archive metadata](P-0039.md) | CAOM, NIRSpec keyword and APT visit-charge records for the paired comparison. |
| S026 | [P-0041 host matches](P-0041.md), [P-0043 residual designs](P-0043.md) | Numbered public Phase II observation scope. Planning roles are not measured contacts. |
| S027 | [P-0042 clock and forecast provenance](P-0042.md) | Barycentric keyword records with a separately identified 2024 transit forecast. |
| S028 | [P-0045 sparse clock slices](P-0045.md), [P-0047 cadence diagnostics](P-0047.md) | Exact FITS header and INT_TIMES ranges only; no spectral or data-quality arrays. |

## Claim ledger
The [claim ledger](../claims/development.md) identifies the scope and falsifier of each development result. The archival extraction uses observed astronomical data. Instrument and timing comparisons use simulations. The [P-0001 development subset](../iterations/I-0002.md) has been executed. The full held-out evaluation and physical validation of the [research hypotheses](../HYPOTHESIS.md) remain open.

## Repository source collection

The [source and integration report](../docs/SIBLING-CONTEXT.md) identifies concrete inputs for each TRUTH track. The [revision manifest](sibling-revisions.json) records the acquired commits, file counts, nested pins, historical document identifiers and verified source digests. The [local full-text index](checkouts/context.sqlite) and [working copies](checkouts/) can be restored using the commands in the report.
