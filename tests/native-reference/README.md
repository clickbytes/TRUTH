# Independent P-0008 replay

This optional verifier uses Astropy/WCSLIB and NumPy. It reads the local reconstruction from the CADC collaboration release and the full ESO parent header HTML whose SHA-256 is fixed by P-0006.

With Python 3.14.7 and the pinned packages in `requirements.txt`, run from the repository root:

```powershell
python -m pip install -r tests/native-reference/requirements.txt
python tests/native-reference/replay.py runs/P-0009/offline/cutout.fits runs/P-0008/parent-header.html results/P-0009/reference.json --ranges runs/P-0009/offline
```

The optional `--ranges` checks all retained parent row bytes and their digests against the reconstructed FITS. An offline manifest cannot independently prove HTTP response metadata. The program checks the parent checksum, WCS and units, the complete parent aperture against the cutout, selected native spectral channels, synchronized extension WCS, and mutually exclusive rejection counts. It records all 57 sums and diagonal variances. It does not measure covariance or make an astrophysical inference. The reconstructed cutout is from the CADC collaboration mirror; whole-parent byte identity with ESO has not been established. Follow the ESO archive's [data access and attribution policy](https://www.eso.org/cms/eso-data-access-policy.html).
