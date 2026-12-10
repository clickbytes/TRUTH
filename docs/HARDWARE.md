# TRUTH-H — conventional measurement architecture

## Instrument layers
1. Define field of view, aperture, wavelengths, resolution, sensitivity and target; avoid designing an all-purpose detector first.
2. Foreoptics: mirror/lens, stop, baffles, wavefront and pointing sensor; optional adaptive optics; measure PSF, chromatic distortion, stray light and sky background.
3. Spatial sampling: lenslet/fibre/image-slicer IFU or slit, with independent broad-band imager. Track field geometry, throughput, resolution and mixing. Do not add a high-resolution arm at the expense of photons without budgeting it.
4. Spectral separation: grating/echelle, tunable filter, interferometer or Fourier-transform path; select based on science. Include line-spread function, wavelength solution, polarization and scatter.
5. Sensor: CCD/sCMOS for count images; SPAD for timestamped events in suitable flux/wavelength ranges; SNSPD as cryogenic optional candidate; no presumption that one is globally better. Distinguish frame rate, timing jitter, quantum efficiency, saturation, read noise, dead time, dark count and dynamic range.
6. Simultaneous reference: calibrated lamp/etalon/comb or known atomic/molecular cell; separate reference arm or characterized superposition. Track environmental sensitivity, drift and independent wavelength anchor. A reference does not automatically correct throughput or all field positions.
7. Clock and readout: traceable clock, measured transport/readout latency, temperature and vibration telemetry, raw immutable stream, synchronized events; FPGA only after profiling.
8. Reconstruction: forward fit native measurements; propagate calibration covariance; compare to conventional pipeline. Preserve raw and corrected products and masks.
9. Acquisition policy: equal-real-time field/line exposure comparisons; simple image rule, stratified random and optimized adaptive rule with known inclusion probabilities. ASAP's virtual-budget gain cannot be directly transferred to telescope hours.

## Three minimum variants
H0: calibrated existing spectrograph with standard reductions (strong reference).
H1: H0 + simultaneous independent spectral reference, same total incoming photon budget, calibrated splitting/extra exposure.
H2: H1 + spatially resolved arm / known-imaging guidance. Ablate each change.
H3 optional: polarization or timestamp channel only for specified targets; compare at fixed resources. H1/H2 are not assumed winners.

## Benchmarks
ESO MUSE is an IFU reference for spatial/spectral data; ESPRESSO for high-resolution fibre-fed spectroscopy with simultaneous reference capability. Their configurations address different use cases, not interchangeable hardware. See sources for specs. Use laboratory synthetic line sources with known relative intensity and position; then archive replay; only then instrument-specific designs. First scientific endpoints: centroid error in Hz or m/s, line ratio error, O3N2 proxy error, resolved-vs-integrated offset and uncertainty coverage; photon throughput and elapsed time are constraints.

A comparison may use two paths with matched apertures and known path delay; log photon counts and calibration exposures. Benchmarks must not compare a fully calibrated TRUTH to an intentionally uncalibrated competitor as evidence of superiority. Compare an oracle calibration (diagnostic upper bound, not a deployable arm), production calibration and proposed reference. Track when noise or detector nonlinearity defeats correction.

## Engineering outputs
Optical block diagram; interface and uncertainty budgets; digitized raw/metadata contract; digital twin; configuration trade-off report; archived data replay; independent laboratory dataset; bill of materials with sourced specs and cost only after design. No claim that any hardware is assembled.

Safety: use existing certified laboratory equipment and trained operators; no high-power laser, UV, cryogenic or radioactive experimental construction instructions in this proposal.
