# Truth.Cli

This .NET 10 command line runs the P-0001 development simulator from `Truth.Core`.
It is a development pilot runner; its outputs are simulation results, not measurements
or a final holdout.

## Commands

From the repository root:

```powershell
dotnet run --project src/Truth.Cli -- help
dotnet run -c Release --project src/Truth.Cli -- run --manifest protocols/P-0001-DEVELOPMENT.json --out runs/H-development --workers 8
dotnet run -c Release --project src/Truth.Cli -- replay --run runs/H-development --id <trial-id>
```

`--workers` defaults to the reported processor count. A run directory is dedicated
to one normalized manifest and one exact `Truth.Core.dll` binary. Re-run the same
command to resume. A different manifest, model, or CLI binary hash is rejected.
`run.json` is an atomically replaced integrity lock containing normalized
manifest/config, core/CLI hashes, command line, and runtime metadata;
`trials.jsonl` is the row data. Each row has an `integrity` SHA-256 over its full
payload. Records are written in stable ID order in checkpoints of 64. On startup,
an incomplete final JSONL line is truncated after every complete prefix line and
payload checksum has been validated; malformed committed lines and duplicate IDs
stop recovery. The run verifies that existing records form a prefix of expected
IDs and match their declared scenario. `performance/compute-*.json` contains the
sum of per-trial elapsed ticks and a separate run wall time, away from scientific
trial rows. Ctrl+C cancels at the current batch boundary, leaving a durable prefix
that the same command can resume.

## Manifest and units

Manifest schema is `pilot-v1`; current grids are fixed by the development protocol.
`photons` is the total incoming science photon count per trial (dimensionless count).
`driftFwhm` is wavelength drift expressed in units of the spectrograph line-spread
function FWHM. `separationFwhm` is the spatial separation in units of spatial PSF
FWHM. `heterogeneous` selects the two-region flux contrast in the simulator.
`referenceFraction` is the fraction of incoming light directed to the reference
channel. `driftCorrelation` is the scene/reference drift correlation coefficient.
At zero injected drift, B/C use correlation 0. Arm A fixes reference fraction and
correlation to 0 and omits those grid dimensions. Every scene's generated RNG seed
is shared across A/B/C and reference parameter settings; readout randomness is
arm-specific inside the core simulator. `sourceSeed` is the manifest seed and
`repetition` is its zero-based repeat index; `seed` is derived only from those two
values, so all grid cells, heterogeneity classes, and arms within a repeat share
the latent source RNG draw. The hash-to-integer conversion is explicitly
little-endian.

The checked development grid produces 414 arm/config rows per repetition: 54 A,
180 B and 180 C. Each JSONL row uses `trial-v1` and contains `id`, `sourceSeed`,
`seed`, `repetition`, string `arm`, complete `scene`, and the `Truth.Core` result
object. Nullable endpoint fields remain null when the simulator reports a failure.
The stable `id` is a lowercase SHA-256 digest of normalized identifying inputs;
`integrity` checks the full serialized scenario and result content.

To reproduce a single result, use its ID with `replay`. It checks the manifest
configuration and current model and CLI binaries against `run.json`, derives the
scene from the locked manifest, and prints the corresponding JSON row to stdout
without changing the run directory.
