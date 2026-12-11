# Development evidence register

These records track bounded results and their dependencies. Each scientific roadmap gate has its own acceptance criteria in the [roadmap](../docs/ROADMAP.md).

## C-0001 · Computational reproducibility

**Statement.** On the recorded workstation, all eight CPU worker limits produced identical ordered trial bytes for the registered public spectrograph grid.

**Scope and status.** Reproduced engineering property of the Windows x64 .NET 10.0.14 development run. The comparator is the serial FP64 executable with the identical instrument model, photon budget and input manifest. The grid contained 414 configurations and 32 repeat indices. Twenty-four timing runs and one warm-up had the same digest. This finite, deterministic comparison has no sampling error for byte equality. Runtime varies with CPU, storage and other load. [Protocol](../protocols/P-0001-development.md) · [Inputs and execution locks](../results/P-0001-development/benchmark-locks.json) · [Timings and uncertainty](../iterations/I-0002.md)

**Falsifier and reproduction.** A verified difference among the ordered row files for the locked inputs would refute the claim for those executions. The `analysis/BenchmarkPilot.cs` command in I-0002 repeats the sweep. The portable archive check is `dotnet run -c Release --project tests/Truth.ArchiveChecks` after building the root solution. Cross-platform floating-point equivalence of newly generated observations is a separate question.

## C-0002 · Known molecular reference

**Statement.** For the specified ¹³C¹⁶O/¹²C¹⁶O ground-state J=1←0 transition, the equal-bond nominal-mass rigid rotor overpredicts the source frequency ratio by 27.05760 ppm.

**Scope and status.** Public single-pair calculation using published laboratory component estimates, theoretical relative line strengths and a NIST observed line. The comparator is the intensity-weighted center of the two ¹³CO lines divided by the ¹²CO line frequency. The resulting ratio is 0.9560180885. Conditional on the NIST quoted value being one standard uncertainty, arbitrary allowed correlations give first-order ratio standard uncertainty from 1.075×10⁻⁸ to 2.243×10⁻⁸. The NIST uncertainty type and physical model uncertainty remain unresolved. The catalogue calculation shares spectroscopic lineage and supplies a separate numerical check. [Protocol](../protocols/P-0002.md) · [Primary source transcriptions and rights](../sources/P-0002-source.md) · [Observed result](../results/P-0002-observed-result.json)

**Falsifier and reproduction.** Incorrect line identification, weights or transcription would invalidate this comparison. Recompute with `dotnet run --file analysis/P-0002-observed.cs -- sources/P-0002-observed-v1.json`. Independent measured pairs and a detector response would be needed to extend the scope to general prediction or instrument utility.

## C-0003 · Causal receiver control

**Statement.** In the registered two-tap retarded filter, reshaping advanced the pulse peak by one tick while the first nonzero sample and the decoder's decision arrived at the same respective ticks as in the ordinary delay.

**Scope and status.** Independently reconstructed deterministic software control. Across three delays, two clock offsets and both signed choices, the first nonzero sample appears at delay, the decision at delay+1, the ordinary peak at delay+2 and the reshaped peak at delay+1. All 12 sham rows abstained. Integer clock labels and deterministic waveforms give exact ticks in this model. Hardware latency, clock uncertainty, independent source entropy and signals beyond the simulated model are outside its scope. The original audits had incomplete continuation evidence. [Protocol](../protocols/P-0003.md) · [Final traces and alternatives](../results/P-0003-causal-development-003/causal-results.json) · [Review history](../iterations/I-0004.md)

**Falsifier and reproduction.** A changed prearrival history for opposite signs or a threshold decision before its causal input would refute the implementation claim. After building the solution, run `dotnet run --no-build -c Release --project tests/Truth.CausalChecks`. The control exercises the fixed source, filter, threshold and timing convention.

## C-0004 · Dependence on the conventional estimator

**Statement.** At the registered 1-FWHM drift condition, giving both arms the same affine calibration reduced the simulated A-minus-B centroid RMSE difference from 0.28535 to 0.00581 FWHM.

**Scope and status.** Synthetic development evaluation. The ordinary spectrograph and the simultaneous-reference arm shared 512 training draws, followed by 512 disjoint evaluation draws. Both had the same opportunity to learn from the bounded source distribution. The exploratory paired 95% interval for the calibrated difference was 0.00231 to 0.00930 FWHM. Changes in source population, baseline strength, detector noise or reference correlation can change the comparison. [Frozen design](../protocols/P-0005.md) · [Coefficients, data provenance and full results](../iterations/I-0006.md)

**Falsifier and reproduction.** A different result from the frozen coefficients, same paired observations and stated RMSE definition would refute the numerical claim. After building the root solution, run `dotnet run --no-build -c Release --project analysis/Truth.CentroidBaseline -- audit --run results/P-0005-development-001`. The next comparison needs an independently calibrated pixel-level estimator.

## C-0005 · Reproducible extraction of an archival spectrum

**Statement.** For the fixed NGC 628 aperture, two implementations selected the same 705 spatial pixels in each of 57 native channels and reproduced the per-channel flux-density sums and diagonal variance sums within the registered tolerances.

**Scope and evidence.** One archival PHANGS-MUSE DR1 mosaic retrieved from the CADC release, a 3 arcsec radius and 6550–6620 Å barycentric air wavelengths. All selected samples passed the registered validity checks. The independent reduction shares the underlying astronomical observation. Covariance and systematic calibration uncertainties remain open. [Estimator](../protocols/P-0008.md) · [Data lineage, uncertainty and reproduction commands](../iterations/I-0010.md)

**Falsifier.** A membership, count, flux or variance discrepancy outside the frozen tolerances on the locked cutout refutes the extraction comparison. [Frozen acquisition identity](../sources/P-0009-cutout-lock.json) · [Independent results](../results/P-0009/reference.json)

## C-0006 · Local H I column prediction on a fixed sightline holdout

**Statement.** Under P-0021, adding the prespecified Galactic direction terms to log distance did not demonstrate lower held-out RMSE than the distance-only baseline on the pinned LISM_map target table.

**Scope and status.** Inconclusive single-split comparison conditional on treating 164 numeric reported log10 N(H I) table values as point estimates, with 130 training rows and 34 held-out rows. The direction-plus-distance model RMSE was 0.35526 dex versus 0.35750 dex for distance alone, paired difference -0.00224 dex (95% paired bootstrap interval -0.03718 to +0.02659 dex). The interval includes zero. The table has no row-level censoring status, so this is not evidence that every underlying literature fit was uncensored. This is a prediction audit of published sightline columns, not validation of the interpolated maps or an estimate of volume density. [Frozen protocol](../protocols/P-0021.md) · [Input provenance](../sources/P-0021-source.json) · [Result and row accounting](../results/P-0021/summary.json) · [Iteration](../iterations/I-0021.md)

**Falsifier and reproduction.** A different score or interval from the pinned input, recorded SHA-256 split, OLS features and PCG64 bootstrap would refute the numerical result. From the repository root with the locked runtime, run `python analysis/P-0021-local-hi.py`. Measurement-source systematics, row-level censoring status and distance uncertainties are not available in the table; independent nearby sightlines are needed for a broader test.


