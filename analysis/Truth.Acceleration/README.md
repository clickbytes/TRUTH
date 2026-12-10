# Optional isolated H pixel-kernel experiment

This project is not referenced by `Truth.Core` or the normal CLI path. It profiles the expected-count spectral-cube and line-window kernels only; it does not run the full Poisson observation/calibration/score pipeline and does not establish a full-model GPU speedup.

## Reproduce

From the repository root, with the .NET 10 SDK:

```powershell
dotnet restore analysis/Truth.Acceleration/Truth.Acceleration.csproj --locked-mode
dotnet build analysis/Truth.Acceleration/Truth.Acceleration.csproj -c Release --no-restore
dotnet run --project analysis/Truth.Acceleration/Truth.Acceleration.csproj -c Release -- --probe
dotnet run --project analysis/Truth.Acceleration/Truth.Acceleration.csproj -c Release -- --benchmark
```

`--probe` reports CUDA availability without benchmarking. `--benchmark` builds one deterministic batch using 414 distinct configurations × 4 input realizations (1,656 trials; 138 configurations per arm), with 2 spatial channels × 241 spectral bins per trial. Each trial has four seeded positive line totals, two regional splits, a source-plus-drift shift, and the same two-region PSF mixing equation as the pilot. The dataset is analytic **expected photon counts**, not realized Poisson counts. The kernels evaluate the Gaussian line-spread profiles and weighted line-window sums. Inputs are hashed into each raw JSON record so the generated batch can be reproduced and checked.

The output JSON contains ten raw wall-time samples for every method, summaries (mean, p50, p05, p95, min, max), workload shape, environment, input hashes, numeric errors, tolerance, buffer/transfer notes, and cold setup/compile times. It is written under `analysis/Truth.Acceleration/results/`. GPU timings are collected in paired, alternating order. GPU buffers are allocated once and reused; each steady-state transfer sample uploads flux/shift/mix/arm arrays, launches weight/forward/fit kernels, synchronizes, then reads back expected cubes and line fits. The kernel-only sample uses the same allocations, runs all three kernels and synchronization, and excludes host-device copies. CPU input/output arrays are also allocated once outside timing; the reusable-weight CPU method rebuilds its weight array inside each call, and the parallel method includes its parallel-loop overhead.

FP64 agreement is checked against CPU sequential references with absolute error limit `1e-10 * max(1, max(expected pixel))`. The report records the measured maximum errors, rather than only a pass flag. Kernel input arrays and device buffers are limited to this explicit batch; no larger synthetic workload is silently substituted.

## Current profile (2026-12-10)

The first instrumented core profile ran 414 scenario/arm configs × 4 repeats serially after 10 warmups: 1,656 calls, 138 per arm. Instrumentation measured generation 0.361 ms, observation/forward+Poisson 65.917 ms, fit 85.600 ms, score 0.432 ms, total 152.610 ms. Fit accounted for 56.2%, observation 43.3%.

The expected-count GPU comparison used the same 1,656-trial batch; 10 timed samples after one warm-up per method. The paired run gave maximum expected pixel 20,362.953784570283 and absolute tolerance 2.0362953784570283e-6. GPU forward max absolute error was 5.093170329928398e-11; CPU profile reuse max error was 5.4569682106375694e-12; GPU fit max error was 1.4551915228366852e-10; CPU reusable/parallel fit errors were 5.820766091346741e-11. All were below the same tolerance. Full sample arrays, input hashes and timings are in [the raw JSON profile](results/gpu-profile-20261210T203448Z.json).

| Batch timing | Mean ms | p50 ms | p05–p95 ms | Min–max ms |
|---|---:|---:|---:|---:|
| CPU forward reference, 2 profile evaluations/line/bin | 28.710 | 28.415 | 28.308–31.044 | 28.308–31.044 |
| CPU forward reusing each profile across regions | 15.942 | 15.927 | 15.861–16.103 | 15.861–16.103 |
| CPU fit reference, recompute window per channel | 81.877 | 81.518 | 81.483–83.879 | 81.483–83.879 |
| CPU fit, precomputed window weights reused across channels | 13.464 | 13.672 | 11.820–14.032 | 11.820–14.032 |
| CPU parallel fit, reused weights | 13.491 | 13.127 | 11.598–16.161 | 11.598–16.161 |
| CUDA weight + forward + fit kernels, sync only | 65.719 | 65.409 | 65.104–66.749 | 65.104–66.749 |
| CUDA input transfer + kernels + sync + cube/fit readback | 66.939 | 66.618 | 66.182–68.200 | 66.182–68.200 |

CUDA context/accelerator creation took 217.359 ms; device allocation, initial input upload, and kernel-loader setup took 214.048 ms; first kernel compilation/launch plus sync took 76.517 ms. Kernel-only time includes three launches and synchronization. Transfer time includes four input uploads, three launches, synchronization, and readback of expected cubes and fits. The GPU kernels were slower than the simplified CPU alternatives: about 65.7 ms versus 29.4 ms for reusable sequential CPU forward plus fit, and 29.4 ms for reusable forward plus parallel fit. The measured CPU parallel fit did not improve on sequential fit. These measurements cover a roughly 0.8-million-pixel expected-count batch only. No detector-noise sampling, calibration solve, allocation across pipeline calls, or end-to-end `Spectrograph.Run` GPU version was measured. Ten samples on one workstation are a local feasibility profile, not a general hardware benchmark.

The CPU simplification is independently useful: computing each line-window vector once and reusing it for the two channels reduced fit time from 81.9 ms to 13.5 ms in this batch. Reusing the line profile across the two source regions reduced forward time from 28.7 ms to 15.9 ms. These are isolated-kernel candidate results; adopt them only after comparison against the real `Truth.Core` implementation with unchanged summation semantics.
