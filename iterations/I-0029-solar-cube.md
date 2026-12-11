# I-0029 — foreground absorption in a Solar-origin 1 ly cube

## What works

Under frozen P-0029, a deterministic C# calculation built a uniform 33×33×33 synthetic cube spanning one light year on a side and centered at the Solar origin. The central 33-voxel ray integrated to the registered five-channel normalized source vector (maximum floating-point residual below 1e-12). The two observing alternatives shared that cube, line vector, identity LSF, aperture, calibration, zero-noise assumption, and ray geometry; only the declared foreground optical-depth vector changed.

At the 1e-6 absolute normalized-flux threshold, Ly-alpha, Mg II, Fe II and O I were indistinguishable between alternatives because their optical depths were equal. The H I 21 cm channel differed: its normalized flux was 0.1960397 for tau=0.02 and 0.0270671 for tau=2.0, difference 0.1689727. With the registered ideal independent channel-specific tau measurement and Beer–Lambert correction, all five channels returned to the input vector within 1e-12. This demonstrates structural identifiability under the noiseless, perfectly known-tau model; it does not establish practical measurement precision.

The separate +X background rays gave Earth and Titan impact parameters of 0 and 0.0001502188 ly (9.5 AU), and in-cube path lengths of 0.5000158125 and 0.5000000 ly. An independent Python standard-library computation re-derived the Beer–Lambert fluxes, correction, and slab intersections; all channel and geometry comparisons passed at 1e-12. Exact inputs, environment, commands, and source hashes are in the [protocol](../protocols/P-0029.md), [lock](../analysis/P-0029-environment.lock.json), [result](../results/P-0029-solar-cube.json), and [independent check](../results/P-0029-independent-check.json).

## What fails and what remains unresolved

This calculation contains no measured local gas, absorption, instrument noise, or calibrated foreground-tau uncertainty. The actual published comparator from P-0021 is a table of integrated stellar H I sightlines with no endpoints inside 4 ly; it cannot validate this 1 ly voxel. Earth/Titan controls are parallel-ray geometry only and exclude atmospheric, heliospheric, Saturn, and time-dependent effects. Their path difference is entirely from the chosen observer coordinates and is not interpreted as a physical absorption difference.

Two implementation failures occurred before the successful outcome: a compile-time anonymous-type error and a file-based JSON serialization configuration error. Both were corrected without changing the registered scientific model; both are recorded in [initial-build-failure.txt](../results/P-0029-initial-build-failure.txt). No test or measurement is implied by the successful deterministic run.

## Decision and next minimal discriminating test

Keep P-0029 as a synthetic measurement-design result only. Under the declared assumptions, the H I 21 cm signature is absorption-sensitive; the other four signatures do not distinguish these two tau alternatives. Independent foreground optical depth is sufficient in this noiseless model to recover the input fluxes. No claim follows about which real local spectral lines are present or measurable.

The empirical validation gap remains open. The next minimal discriminating input would be a calibrated observation that independently constrains line-of-sight foreground optical depth and intrinsic emission for a local volume, with stated uncertainties and geometry; the P-0021 target table does not supply a 1 ly endpoint. See [D-0029](../decisions/D-0029.md).

Reproduce from repository root with .NET SDK 10.0.403: `dotnet run --file analysis/P-0029-solar-cube.cs`. Re-derive the arithmetic independently with Python 3.14.7: `python analysis/P-0029-independent-check.py`. Protocol P-0029 was frozen before the scientific output.
