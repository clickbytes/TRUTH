# P-0028 product metadata inventory

This package catalogs only the metadata already present in the frozen P-0023 NASA Exoplanet Archive `spectra` response, plus carefully bounded archive and paper links. It does not retrieve any spectra, uncertainty vectors, plots or atmospheric retrieval outputs. LHS 1140 b is a metadata-only holdout.

Reproduce the two outputs from the immutable inputs:

```powershell
python sources/product-metadata/generate_catalog.py
```

The generated [catalog](../../results/product-metadata/catalog.json) retains every exact-name P-0023 row and file path. Archive spectrum rows, nominal observing visits, and reduction products are separate concepts: where row notes show alternative reductions or combined visits, the catalog states that explicitly. A P-0023 `spec_path` is a listed path, not a verified successful download.

The [manifest](../../results/product-metadata/manifest.json) records input and output hashes and the holdout access boundary. Wavelength range and passband/filter text are copied from P-0023 fields; the archive snapshot does not contain native visit IDs, uncertainty fields, spectral resolving power, software versions, exposure totals/overheads or comparable monetary cost. These remain missing rather than zero. Current cross-archive product availability has not been exhaustively audited.

Alias assertions are target identity aids, not additional exact-match counts. One eps Ind alias is explicitly marked unresolved and must not be used to merge products without a primary-source identity check.
