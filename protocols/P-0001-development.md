# P-0001 development and execution study

This pilot asks whether repeated configurations of a two-region spectrograph model can be evaluated reproducibly on the local workstation and which configurations warrant a later blinded test. It implements a restricted case of [P-0001](P-0001.md). It uses synthetic inputs with public development seeds. The final experimental split and minimum scientifically useful effect remain open. No holdout is allocated to this run.

## Comparisons and inputs

Use the same incident scene, aperture and exposure for the calibrated integrated instrument (A), simultaneous-reference instrument (B), and simultaneous-reference instrument with two spatial channels (C). The simulated loss of source photons is charged to B and C. Pair by incident photon level, drift scale, separation, spectral heterogeneity, seed and repeat. Reuse an A observation across the B fractions and reference correlations for that scene. Keep these shared observations together in any subsequent resampling.

| Input | Development values |
|---|---|
| Total incident photon budget over the fixed observation and calibration time | 1,000, 10,000, 100,000 |
| Wavelength drift scale, in instrumental line FWHM | 0, 0.25, 1 |
| Source separation, in spatial PSF FWHM | 0, 1, 2 |
| Subregion spectra | Homogeneous and heterogeneous at the same four integrated line totals |
| Simultaneous reference fraction for B/C | 0.05, 0.15 |
| Drift correlation for B/C when drift is present | 0, 0.9 |
| Drift correlation at zero drift | 0 by convention |

This gives 54 A, 180 B and 180 C configurations for each repeat. A zero simultaneous fraction and deliberate failures can be evaluated as controls outside the grid. The first public pilot uses 32 repeats per configuration for engineering and variance estimation. The number of completed configurations and trials is reported against this fixed denominator. This count has no bearing on the completion of a scientific roadmap gate.

## Endpoints and interpretation

The centroid residual is expressed in instrumental line FWHM in this reduced model. The integrated four-line endpoint is the residual of log10(([O III]/Hβ)/([N II]/Hα)) in dex. The separate spatial endpoint is a contrast between the two latent region ratios. Only quantities identifiable by a given observation may be scored. A missing value stays missing. The integrated estimator must not be credited with knowing the two input spectra.

For each fixed condition and arm report count attempted, count valid per endpoint, failure or nonidentifiability, mean residual, root mean square residual and mean detected science counts. For arm comparisons, use common valid pairs, report the valid and attempted denominators, and subtract the compared-arm RMSE from the baseline RMSE. Calculate exploratory 95% percentile intervals by resampling paired draws within each condition with replacement 1,000 times (analysis seed 26317 on the recorded .NET runtime). This preserves the common scene for both arms. No independent pooled significance test across cells is defined. The exploratory results do not set a detection threshold or select a winning arm. The subsequent confirmatory protocol needs a new seed set, a joint or multiplicity-controlled decision rule, adequate precision and quantitative throughput and coverage criteria.

## Execution and resource measurements

Target the single-workstation .NET 10 environment. Begin with serial FP64. For CPU scaling use the same build, manifest and outputs, a fresh output directory per run, and worker limits 1, 2, 4, 6, 8, 10, 12 and 16 when feasible. Record elapsed time, valid and failed trials, trials per second, and available memory metrics. Report compute-only and end-to-end timings under distinct names if both are available. Warm up before timing, vary the order of worker counts between repetitions, and identify any competing process or I/O condition known during measurement. Select a practical worker setting from repeated timings with identical scientific outputs.

Engineering acceptance requires deterministic trial replay and the same scientific records with 1, 4 and 16 workers on the same runtime and hardware. Interrupting a partially completed run must permit a verified resume with each trial present exactly once. Preserve all failed attempts in the iteration record. A GPU path must match an independent CPU calculation within prespecified observable tolerances and improve measured end-to-end performance including transfers. The full hardware and validation budget of P-0001 is deferred to its own preregistration.
