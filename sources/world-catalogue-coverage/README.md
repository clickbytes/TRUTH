# Frozen NASA Atmospheric Spectroscopy metadata inventory

This package freezes the NASA Exoplanet Archive `spectra` TAP table before exact-name matching against the P-0022 seed. It stores only the accessible spectrum-panel metadata, not spectrum payloads.

## Replay

From the repository root with Python 3.10 or later, generate into fresh files (the generator refuses to overwrite):

```powershell
python sources/world-catalogue-coverage/generate_registry.py `
  --seed sources/world-catalogue/seed.json `
  --seed-manifest sources/world-catalogue/seed-manifest.json `
  --input sources/world-catalogue-coverage/nasa-spectra.csv `
  --input-manifest sources/world-catalogue-coverage/input-manifest.json `
  --output results/world-catalogue-coverage/replay-registry.json `
  --manifest results/world-catalogue-coverage/replay-manifest.json
```

Compare the generated files by SHA-256 with `coverage-registry.json` and `coverage-manifest.json`. `capture_tap.py` is only for a future archive revision; it also refuses to overwrite existing files.

## Frozen source and limits

The saved TAP query retrieves `pl_name,spec_type,bibcode,authors,num_datapoints,instrument,facility,minwavelng,maxwavelng,mintranmid,maxtranmid,note,spec_path` from the complete `spectra` table, ordered by name, spectrum type, reference and file path. The exact CSV response is frozen in `nasa-spectra.csv`; `input-manifest.json` records its request, UTC time, HTTP metadata, byte count and SHA-256. The official NASA [TAP guide](https://exoplanetarchive.ipac.caltech.edu/docs/TAP/usingTAP.html) identifies `spectra` as the Atmospheric Spectroscopy table and notes that only panel 1 spectrum metadata is accessible through TAP. The [column definitions](https://exoplanetarchive.ipac.caltech.edu/docs/atmospheres/atmospheres_columns.html) describe its spectrum type, reference, number of points, instrument/facility, wavelength limits, observation-date bounds, notes and file path. NASA lists Atmospheric Spectroscopy service DOI [10.26133/NEA36](https://doi.org/10.26133/NEA36).

The registry uses exact `pl_name` matching only. It reports archive spectrum entries, distinct nonempty bibliographic codes and distinct nonempty file paths separately. These counts do not give unique observing visits or reduction pipelines. The metadata may summarize combined epochs; the accessible columns do not provide visit IDs or a pipeline ID. A missing exact-name row means only that this snapshot has no such row. It does not show that no spectrum exists elsewhere. A metadata row does not show a successful file download, data quality, methane, or scientific suitability.

`coverage-registry.json` includes a row for each of the 100 seed IDs. Solar System controls are explicitly marked `control_out_of_domain`; any exact-name metadata row would still be preserved without treating this exoplanet table as a Solar System coverage census.
