"""Compare a C# extraction with the independent reference under P-0008."""
import json
import math
import sys

r = json.load(open(sys.argv[1], encoding='utf-8'))
c = json.load(open(sys.argv[2], encoding='utf-8'))
assert c['sha256'] == r['cutout_sha256']
assert c['parentApertureCoordinatesSha256'] == r['parent_aperture_coordinates_sha256']
assert len(c['channels']) == len(r['channels']) == 57
mapping = {'geometricPixels': 'geometric_count', 'rejectedDq': 'dq_nonzero',
           'rejectedNonfiniteFlux': 'bad_flux', 'rejectedInvalidVariance': 'invalid_variance',
           'acceptedPixels': 'valid_count'}
for index, (a, b) in enumerate(zip(r['channels'], c['channels']), 1):
    assert abs(a['wavelength_angstrom'] - b['wavelengthAngstromAir']) <= 1e-6, index
    for ck, rk in mapping.items():
        assert b[ck] == a[rk], (index, ck)
    for ck, rk in [('summedData', 'flux_sum'), ('summedVariance', 'variance_sum')]:
        if a[rk] is None:
            assert b[ck] is None, (index, ck)
        else:
            assert b[ck] is not None and math.isfinite(b[ck])
            assert abs(a[rk] - b[ck]) <= 1e-8 + 1e-10 * abs(a[rk]), (index, ck, a[rk], b[ck])
print('PASS: identical parent membership, 57 channel count partitions, flux sums and variance sums')
