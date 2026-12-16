# Separating source evolution from spectral measurement

**Research proposal · 16 December 2026.** This note records a question and proposed checks. It does not change the active hypothesis, register an experiment, advance a milestone or certify a result. H1–H8 and R01–R15 below are local discussion labels. Existing project IDs retain their meanings.

Which spectral changes can be assigned to source history after instrument response and propagation are considered? Preserve TRUTH as the extraction and calibration layer.

## Model and inputs

Forward model a source spectrum at emission, line-of-sight transfer, wavelength mapping, line spread function, aperture and noise. Record transition identification, rest-frequency provenance, calibration version and correlated uncertainties. Use local dimensionless ratios where justified.

## Proposed checks

Inject a common wavelength shift, differential line shift, blended component, calibration drift and changing population mixture separately. Repeat with an alternative line set and independent calibration. Include an unchanged source at different propagation distances.

## Decision and handoff

Report recovered shifts, uncertainty, missed injections and indistinguishable causes. A common shift cannot establish an ageing law. Pass calibrated products and nuisance information to DFID or ASAP. Preserve raw spectra and avoid applying the same correction twice.

Record the source revision, units, initial conditions, uncertainty, control outcomes and unresolved alternatives with any future run. Keep synthetic examples separate from measurements.

[Full derivation, H1–H8 and R01–R15](https://github.com/clickbytes/SPECIAL-THEORY-OF-OBJECTIVITY/blob/b6afc6585b7673bc3b98d76ac459cf52f4e7e346/docs/material-evolution.md) · [Integration review](https://github.com/clickbytes/SPECIAL-THEORY-OF-OBJECTIVITY/pull/15).
