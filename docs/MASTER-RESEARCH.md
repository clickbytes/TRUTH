# Master research programme — TRUTH v0.1.0

## 0. Mission and scope

Recover useful physical information about matter at a specified reference plane and epoch, not an aesthetically corrected image. ASAP defines distortion relative to a stated comparison. TRUTH designs the acquisition, calibration, physical reference medium and inference chain together. The target might be a line centroid, ratio, polarization, a spatially resolved gas proxy, a timing bit, or a latent physical state. Distinct targets require distinct losses.

Two primary tracks: H (available hardware), M (matter discovery); F is the gated frontier branch of M; X integrates validated outputs. Work on H and conventional M proceeds even if all F models fail.

## 1. Observation model

Let S be the incident space/time/frequency/polarization radiation field (or another explicitly defined field), P the physical propagation operator, A the aperture and optical response, C the calibration state, M the material response, D the detector, and n a noise model. A discrete count model is y_j ~ Poisson([D M A P S]_j + b_j) with separate read-noise, gain, saturation, masks and covariance. For coherent measurements replace intensity-only operators with the relevant field transfer and detection statistics. Do not pretend every stage is invertible. Define which stage is the target and what independent measurement anchors it.

Use a photon-event record (x,y,t,energy proxy,channel,quality,calibration_id), or raw frame/count arrays with integration and response metadata when no event detector is available. Conceptual cube x,y,lambda,t,Stokes components; not every instrument measures all axes. Record PSF/LSF, throughput, WCS, timing, masks, correlations and raw data. Avoid resampling until necessary; preserve native pixels.

## 2. Distortion register

| ID | Mechanism | Required witness/control | Treatment |
|---|---|---|---|
| D01 | geometric aberration, pointing | grid, guide stars, metrology | optics/AO + mapping |
| D02 | PSF mixing, aperture coverage | spatial calibration, IFU, injected fields | spatial reconstruction, coverage |
| D03 | wavelength drift / LSF | comb, lamp, independent lines | simultaneous calibration |
| D04 | throughput, gain, flat, nonlinearity | flat, reference flux, linearity | calibrated likelihood |
| D05 | atmosphere, dust, sky emission | guide/sky/standard stars, weather | model; physical dust preserved |
| D06 | temperature, pressure, vibration | local telemetry, blind modulation | stabilize / fit |
| D07 | shot noise, read noise, dark, dead time | dark frames, repeated flux | uncertainty, not deterministic correction |
| D08 | time integration, jitter, clock error | timestamp calibration / independent clocks | event or fast readout |
| D09 | polarization / phase loss | Mueller matrix or interferometric reference | measure components where identifiable |
| D10 | population selection and censoring | known probabilities and random control | audit, stratify, weighting |
| D11 | spectral fitting / mixing nonlinear proxies | native pixels and full-field truth | test alternate estimators |
| D12 | physical Doppler, redshift, lensing | independent distance/kinematic/geometry | infer; do not erase |
| D13 | latent history degeneracy | independent tracers and physical model | report non-identifiability |
| D14 | causal timing and prediction leakage | randomized fresh event and vacuum reference | separate arrival, detection, prediction |

ASAP reported inter-reduction oxygen proxy RMS disagreement 0.03129 -> 0.01256 dex; a population reweighting changed the sign of a contrast; a PHANGS median mixing proxy offset -0.01598 dex and a fresh MaNGA image-based field-selection gain 45.1% at half virtual fields. These are different estimands, not absolute instrument errors, not an aggregate distortion score, and not proof of new physics. See dependency audit and original reports. Selection remains an observation-design problem, not an isotope property.

## 3. Optimization

For candidate configuration a and physical parameter theta, use risk E[L(theta_hat,theta)] under a specified forward model and noise, at fixed budget. Report bias, RMSE, coverage, throughput, resolution, data volume, time, cost and uncertainty. Prefer Pareto fronts. If a weighted objective is used, normalize its units and freeze weights in advance. Include calibration uncertainty, loss from beam splitting and filtering, and out-of-distribution behavior. Optimize information about theta, not removal of all structure from y.

For local design, J_ij = derivative of predicted measurement i with respect to parameter j; W = inverse noise covariance; Fisher F = J^T W J for a local Gaussian model (include covariance dependence where appropriate). For Poisson means use sum_j derivative(mu_j) derivative(mu_j)^T / mu_j. Marginalize nuisance parameters; inspect rank, singular values, condition number and parameter correlations. Use Bayesian expected information gain or experiment-specific loss where local linearization fails. No inversion recovers a null space without extra assumptions or observations.

## 4. Matter representation and search

Use the nuclear 7D coordinates (Z,N,s_n,t,T,rho,Y_e) as a starting index, not a universal complete state. Separate composition, nuclear level, abundance vector, environmental history and observables. A reaction network evolves dY_i/dt = sum_r S_ir R_r(Y,T,rho,...); enforce baryon/charge/energy conservation in the appropriate closed system, including exchanged particles and reservoirs. Stellar origin is a latent history distribution, not a tag carried by identical atoms. Nuclear stability does not imply chemical stability or detector utility.

Then atomic structure (charge, electronic/hyperfine state, transition frequencies and widths); molecular graphs (isotope labels, charge, geometry, electronic/vibrational/rotational states, competing products); condensed matter (lattice, phase, defects, surfaces, excitations); photonic response (complex susceptibility vs frequency, intensity, polarization, temperature and fields); readout response (noise, bandwidth, loss, device latency). Link with IDs, conditions, uncertainty and provenance rather than a single dense tensor. Search known stable species before extrapolation.

## 5. Frontier scope

Current theory: local causal response to a field cannot detect a freely chosen distant event outside the causal cone. New fields may reveal matter not seen in optical light, but standard scalar, electromagnetic, gravitational and massive particle propagation does not provide an FTL channel. Matter may be a detector of another field, not a way to outrun it. AVED's scalar potential and Objectivity's O6 differential scale response are conditional research inputs only. See FRONTIER for theory gates and fresh-bit protocol.

## 6. Interfaces

- NuclearState: Z,N,A,state_id, excitation_eV, spin/parity, mass and uncertainty, decay branches, lifetime/range, measured/extrapolated flag, source.
- History: trajectory_id, t,T,rho,Y_e, abundance vector, reaction-set version, initial/boundary conditions, uncertainty.
- Species: isotope IDs, electronic state, charge, graph/geometry, phase, conditions, stability and model IDs.
- Response: species_id, conditions, frequency interval, tensor susceptibility or cross-section, units, line shape and widths, covariance, calibration, model and evidence class.
- Observation: obs_id, target, frame, timebase, path, raw checksum, calibration IDs, masks, response, resource ledger and split.
- Candidate: model, allowed range, source dependencies, posterior or uncertainty, manufacturability, safety class, metrics, excluded reasons.
- Claim: exact observable/reference, interval, control, hypothesis, evidence status, run ID and independent replication.

Use JSON manifests and Parquet/HDF5/Zarr or FITS as appropriate. Fit into existing formats before creating a new universal format. Preserve immutable inputs and separate training, validation and final test.

## 7. Implementation and experiment order

Stage A: digital twin + conventional baseline; synthetic lines and two spatial regions with known fluxes; paired drift, noise and throughput. Stage B: archive replay on ASAP data, blind injected perturbations and independent calibration; real observation labels are estimates. Stage C: known stable atomic/molecular reference comparisons. Stage D: validated material response predictor on held-out families, candidate search and independent spectra. Stage E: partner-led device validation. F0 literature + causal simulation can run in parallel; F1 theory and coupling, F2 bounded null experiment only after viability gates. X integrates only demonstrated gains.

## 8. Expected outputs and boundaries

Baseline reproducibility; distortion-specific error budgets; negative results; response atlas with validity ranges; ranked Pareto candidates, not an invented list of materials; hardware digital twin; calibrated physical prototypes only with appropriate facilities; frontier exclusions stated with parameter ranges. No promise of universal recovery, a new element, a complete cosmic history or new physics.

Computing: a workstation with multicore CPU, RAM and GPU can support sparse networks, spectral convolutions, candidate ranking and reduced models. High-level many-body/relativistic calculations can be much more expensive; use measured data and validated solvers, adaptive screening, cache and uncertainty-triggered escalation. Profile time/memory/error before CUDA, SIMD or mixed precision; exact/tolerance-sensitive comparisons remain FP64 where justified. Hardware acceleration cannot make non-identifiable data identifiable.
