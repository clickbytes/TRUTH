# Native aperture spectrum utility

This standalone .NET 10 BCL-only program reduces an already acquired, bounded FITS cutout. It does not retrieve archive data. The input is limited to 8 MiB and must contain 3-D `DATA`, `STAT`, and `DQ` image extensions with matching shapes, FK5/J2000 RA/DEC TAN WCS, barycentric AWAV channels, native flux-density units, 0.2 arcsec spatial sampling, and the 57 native wavelength centers from 6550 through 6620 Å at 1.25 Å spacing. Identity is checked using an acquisition-only product lock and the supplied native parent DATA-header blocks.

Run the synthetic checks:

```powershell
dotnet run --project analysis/NativeCutout/NativeCutout.csproj -- --selftest
```

Run on an already acquired bounded cutout with a P-0006 identity record:

```powershell
dotnet run --project analysis/NativeCutout/NativeCutout.csproj -- path\to\cutout.fits sources\P-0006-native.json
```

For the P-0009 CADC cutout, provide the acquisition lock and both preserved parent DATA-header blocks. The cutout SHA-256 and both block hashes must match the lock. Parent and cutout WCS, units, and CRPIX offsets are checked; the reducer emits a sorted zero-based parent [x,y] membership digest for external comparison. The lock does not contain that digest or results from the independent reduction.

```powershell
dotnet run --project analysis/NativeCutout/NativeCutout.csproj -- runs\P-0009\cadc\cutout.fits sources\P-0009-cutout-lock.json runs\P-0009\cadc\DATA-header-0.bin runs\P-0009\cadc\DATA-header-1.bin
```

The reducer accepts extra wavelength planes outside the registered window, then requires all 57 native centers exactly once. It checks complete FITS block padding, synchronized extension WCS and units, and rejects unsupported coupled or PC-matrix WCS. The P-0006 route validates the primary target and instrument and the original filename in either the image or primary header; it does not establish a cutout byte hash. The P-0009 route additionally checks the acquisition lock. If `SPECSYS` or `EQUINOX` is absent from the image header, the reader uses an explicitly supplied primary-header value; conflicting or missing required frame metadata are rejected.

The reducer applies the fixed 3.000 arcsec inclusive spherical aperture at each native pixel center. For each of the 57 channels it reports geometric count, mutually exclusive rejection counts (DQ, nonfinite DATA, invalid STAT), accepted count, unrenormalized flux-density sum, summed variance, and `sqrt(sum(STAT))`. Empty support yields null sum and error. Pixel reads are plane-streamed; full parent cubes are rejected by the input byte limit. The uncertainty is diagonal-only; spatial/spectral covariance, calibration systematics, detailed DQ-bit meanings, and line flux or S/N inference are outside scope.

The reducer verifies the acquired cutout and header blocks against the acquisition lock but does not claim whole-file byte identity between the CADC mirror and ESO cube. The independent reduction is compared separately under P-0008; its result is not reducer input.
