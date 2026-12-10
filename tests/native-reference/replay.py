"""Independent P-0008 reduction. Run only on a validated local ESO cutout."""
import argparse
import hashlib
import html
import json
import platform
import re
from pathlib import Path

import astropy
import erfa
import numpy as np
from astropy.coordinates import SkyCoord
from astropy.io import fits
from astropy import units as u
from astropy.wcs import WCS, _wcs

ID = 'ADP.2021-07-16T10:20:56.339'
PARENT_HASH = 'ccc544ee60ca1d219d833170937464b57aadd4fae19c0b159c6eaf7d850e652f'
CENTER = SkyCoord(24.191156017145 * u.deg, 15.788996447671 * u.deg, frame='fk5', equinox='J2000')


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def headers(path):
    assert sha(path) == PARENT_HASH, 'parent header does not match P-0006'
    text = html.unescape(re.search(r'<pre[^>]*>(.*?)</pre>', Path(path).read_text(encoding='utf-8'), re.I | re.S).group(1))
    blocks, block = [], []
    for line in text.splitlines():
        if line.strip() == 'END':
            blocks.append(fits.Header.fromstring('\n'.join(block), sep='\n'))
            block = []
        else:
            block.append(line)
    result = {h.get('EXTNAME'): h for h in blocks if h.get('EXTNAME')}
    result['PRIMARY'] = blocks[0]
    return result


def image_wcs(h):
    assert h['CTYPE1'] == 'RA---TAN' and h['CTYPE2'] == 'DEC--TAN' and h['CTYPE3'] == 'AWAV'
    return WCS(h, preserve_units=True)


def ranges(directory, cutout):
    directory = Path(directory)
    m = json.loads((directory / 'manifest.json').read_text(encoding='utf-8'))
    assert m['failure'] is None and m['cutoutSha256'] == sha(cutout)
    assert m['parentSize'] == 68155401600
    assert m['boundsFitsOneBasedInclusive'] == [392, 426, 836, 870, 1481, 1537]
    receipts = {r['name']: r for r in m['chunks']}
    assert len(receipts) == len(m['chunks'])
    head = {h['name']: h for h in m['headers']}
    verified = 0
    with fits.open(cutout, memmap=False, do_not_scale_image_data=True) as hdus, open(cutout, 'rb') as child:
        for ext, bpp in [('DATA', 4), ('STAT', 4), ('DQ', 1)]:
            assert abs(head[ext]['bitpix']) // 8 == bpp
            data_start = hdus[ext].fileinfo()['datLoc']
            for z in range(1481, 1538):
                name = f'{ext}-{z}.bin'
                r = receipts[name]
                expected_first = head[ext]['dataStart'] + (((z-1)*1426 + 835)*1412 + 391)*bpp
                assert r['first'] == expected_first and r['length'] == (34*1412+35)*bpp
                blob = (directory/name).read_bytes()
                assert len(blob) == r['length'] and hashlib.sha256(blob).hexdigest() == r['sha256']
                for row in range(35):
                    child.seek(data_start + ((z-1481)*35*35 + row*35)*bpp)
                    assert child.read(35*bpp) == blob[row*1412*bpp:row*1412*bpp+35*bpp], (ext, z, row)
                verified += 1
    return dict(manifest_sha256=sha(directory/'manifest.json'), pixel_ranges_verified=verified, rows_verified=verified*35, pixel_identity='exact stored bytes', last_modified=m['lastModified'], limitation='Local replay manifest does not prove original HTTP Content-Range, validator or retrieval time.')


def run(path, parent_path):
    parent = headers(parent_path)
    ph = parent['DATA']
    assert ph.get('SPECSYS', parent['PRIMARY'].get('SPECSYS')) == 'BARYCENT'
    pw = image_wcs(ph)
    with fits.open(path, memmap=False, checksum=True) as hdus:
        assert hdus[0].header['OBJECT'] == parent['PRIMARY']['OBJECT'] == 'NGC0628-P1'
        assert hdus[0].header['INSTRUME'] == parent['PRIMARY']['INSTRUME'] == 'MUSE'
        names = ['DATA', 'STAT', 'DQ']
        hs = [hdus[n].header for n in names]
        arrays = [hdus[n].data for n in names]
        assert all(a.shape == arrays[0].shape for a in arrays)
        assert all(h['NAXIS'] == 3 for h in hs)
        w = image_wcs(hs[0])
        assert hs[0]['BUNIT'] == ph['BUNIT'] and hs[1]['BUNIT'] == parent['STAT']['BUNIT']
        for name, h in zip(names, hs):
            for key, default in [('BSCALE', 1), ('BZERO', 0)]:
                assert h.get(key, default) == parent[name].get(key, default), (name, key)
        assert all(h.get('SPECSYS', hdus[0].header.get('SPECSYS')) == 'BARYCENT' for h in hs)
        for h in hs[1:]:
            for k in ('CTYPE1','CTYPE2','CTYPE3','CUNIT1','CUNIT2','CUNIT3','CRPIX1','CRPIX2','CRPIX3','CRVAL1','CRVAL2','CRVAL3','CD1_1','CD1_2','CD1_3','CD2_1','CD2_2','CD2_3','CD3_1','CD3_2','CD3_3'):
                assert h.get(k) == hs[0].get(k), f'unsynchronised {k}'
        z, ny, nx = arrays[0].shape
        yy, xx = np.indices((ny, nx))
        world = w.celestial.pixel_to_world(xx, yy)
        mask = world.separation(CENTER).arcsec <= 3.0
        px, py = pw.celestial.world_to_pixel(world)
        ix, iy = np.rint(px).astype(int), np.rint(py).astype(int)
        assert np.max(np.abs(px - ix)) < 1e-5 and np.max(np.abs(py - iy)) < 1e-5
        assert np.all((ix >= 0) & (ix < ph['NAXIS1']) & (iy >= 0) & (iy < ph['NAXIS2']))
        cx, cy = pw.celestial.world_to_pixel(CENTER)
        ry, rx = np.mgrid[max(0,int(cy)-30):min(ph['NAXIS2'],int(cy)+31), max(0,int(cx)-30):min(ph['NAXIS1'],int(cx)+31)]
        parent_mask = pw.celestial.pixel_to_world(rx, ry).separation(CENTER).arcsec <= 3.0
        expected = set(zip(rx[parent_mask].tolist(), ry[parent_mask].tolist()))
        actual = set(zip(ix[mask].tolist(), iy[mask].tolist()))
        assert actual == expected and len(actual) == int(mask.sum()), 'parent aperture differs or is clipped'
        channels = w.spectral.pixel_to_world_values(np.arange(z))
        unit = u.Unit(hs[0]['CUNIT3'])
        channels = (channels * unit).to_value(u.AA)
        selected = np.flatnonzero((channels >= 6550 - 1e-6) & (channels <= 6620 + 1e-6))
        assert len(selected) == 57 and np.allclose(channels[selected], 6550 + 1.25*np.arange(57), atol=1e-6, rtol=0)
        parent_z = pw.spectral.world_to_pixel_values(channels[selected])
        assert np.all(np.abs(parent_z - np.rint(parent_z)) < 1e-6)
        assert np.all((parent_z >= 0) & (parent_z < ph['NAXIS3']))
        output = []
        for i in selected:
            flux, var, dq = (a[i][mask] for a in arrays)
            badq = dq != 0
            badf = ~badq & ~np.isfinite(flux)
            badv = ~badq & ~badf & (~np.isfinite(var) | (var <= 0))
            good = ~(badq | badf | badv)
            n = int(good.sum())
            output.append(dict(wavelength_angstrom=float(channels[i]), geometric_count=int(mask.sum()), dq_nonzero=int(badq.sum()), bad_flux=int(badf.sum()), invalid_variance=int(badv.sum()), valid_count=n, coverage_fraction=n/int(mask.sum()), flux_sum=float(np.sum(flux[good], dtype=np.float64)) if n else None, variance_sum=float(np.sum(var[good], dtype=np.float64)) if n else None))
        return dict(product_id=ID, source='CADC PHANGS-MUSE DR1.0 mirror; whole-parent byte identity with ESO not established', target=hdus[0].header['OBJECT'], instrument=hdus[0].header['INSTRUME'], cutout_sha256=sha(path), parent_header_sha256=sha(parent_path), versions=dict(python=platform.python_version(), numpy=np.__version__, astropy=astropy.__version__, pyerfa=erfa.__version__, wcslib=_wcs.WCSLIB_VERSION), parent=dict(shape=[ph['NAXIS3'],ph['NAXIS2'],ph['NAXIS1']], ctype=[ph[f'CTYPE{i}'] for i in (1,2,3)], unit=ph['BUNIT'], stat_unit=parent['STAT']['BUNIT'], spectral_unit=ph['CUNIT3'], spectral_frame=ph.get('SPECSYS',parent['PRIMARY'].get('SPECSYS'))), returned=dict(shape=list(arrays[0].shape), ctype=[hs[0][f'CTYPE{i}'] for i in (1,2,3)], unit=hs[0]['BUNIT'], stat_unit=hs[1]['BUNIT'], spectral_unit=hs[0]['CUNIT3'], spectral_frame=hs[0].get('SPECSYS', hdus[0].header.get('SPECSYS'))), parent_aperture_pixel_count=len(expected), parent_aperture_coordinates_sha256=hashlib.sha256(json.dumps(sorted(expected),separators=(',',':')).encode()).hexdigest(), channels=output)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('cutout')
    parser.add_argument('parent_header')
    parser.add_argument('output')
    parser.add_argument('--ranges', help='P-0009 directory containing manifest and retained ranges')
    args = parser.parse_args()
    result = run(args.cutout, args.parent_header)
    if args.ranges:
        result['range_audit'] = ranges(args.ranges, args.cutout)
    Path(args.output).write_text(json.dumps(result, indent=2, allow_nan=False) + '\n', encoding='utf-8')
