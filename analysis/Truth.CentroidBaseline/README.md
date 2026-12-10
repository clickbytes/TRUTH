# Truth.CentroidBaseline

A BCL-only .NET 10 implementation of the frozen P-0005 synthetic development
study. It fits an affine prior-aware centroid calibration on one seed split,
freezes coefficients with hashes, then evaluates them on a disjoint split.
`Truth.Core` is referenced directly and is not modified.

## Commands

Run from the repository root with a new run directory:

```powershell
dotnet build analysis/Truth.CentroidBaseline/Truth.CentroidBaseline.csproj --nologo
dotnet run --project analysis/Truth.CentroidBaseline -- train --run runs/centroid-dev
dotnet run --project analysis/Truth.CentroidBaseline -- evaluate --run runs/centroid-dev
dotnet run --project analysis/Truth.CentroidBaseline -- audit --run runs/centroid-dev
```

The `train` command derives and checks the 512 training and 512 evaluation seeds,
generates the training split, fits exactly six OLS models, and writes
`training.jsonl` and `frozen-coefficients.json` before the run lock. It does not
generate evaluation observations. `evaluate` verifies the frozen protocol,
manifest, core binary, CLI binary, training data and coefficient hashes before
generating or scoring any evaluation draw. It refuses to overwrite an existing
evaluation report. `audit` is a separate calculation that checks full data
coverage and hashes, shared truth, coefficients, every prediction, metrics and
paired bootstrap contrasts. Evaluation labels are never used by the prediction
calculation; they enter only residual scoring after the coefficient freeze.

The run directory contains:

- `training.jsonl`: every training observation and full `Truth.Core` result.
- `frozen-coefficients.json`: six intercept/slope fits, denominators, freeze time,
  and training/protocol/model hashes.
- `run.json`: manifest, exact CLI/model/protocol hashes, runtime and command,
  data hashes, and evaluation start/hash.
- `evaluation.json`: every evaluation observation and result, all three predictor
  outputs and residuals, 18 condition metrics, six paired contrasts and intervals.

All values are synthetic development results. No physical data or final P-0001
holdout is used. Intercepts/slopes apply only to the frozen source population,
scene and model in P-0005.
