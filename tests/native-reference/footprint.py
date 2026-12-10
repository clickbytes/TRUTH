"""P-0011 independent geometry, no catalogue intensities."""
import gzip
import hashlib
import json
from collections import Counter
from pathlib import Path
import numpy as np
import astropy
from astropy.coordinates import SkyCoord
from astropy.io import fits
from astropy.wcs import WCS, _wcs
from astropy import units as u

catalog = Path('sources/checkouts/ASAP/results/nebulae/phangs-dr11.fits.gz')
mask_path = Path('runs/P-0011/ngc0628-mask.fits')
cube_path = Path('runs/P-0009/offline/cutout.fits')
with gzip.open(catalog, 'rb') as f:
    digest = hashlib.sha256(f.read()).hexdigest()
assert digest == '07362c128769bba950cff584e6ddd546008d87a455b4bcc145d773f455e355c9'
mask_sha = hashlib.sha256(mask_path.read_bytes()).hexdigest()
center = SkyCoord(24.191156017145*u.deg, 15.788996447671*u.deg, frame='fk5', equinox='J2000')
with fits.open(catalog, memmap=False) as h:
    t = h[1].data
    galaxies = np.char.strip(t['GAL_NAME'].astype(str))
    sel = galaxies == 'NGC0628'
    ids = t['REGION_ID'][sel].astype(int)
    sources = t['SOURCE_ID'][sel].astype(str)
    ra, dec = t['RAJ2000'][sel].astype(float), t['DECJ2000'][sel].astype(float)
    areas = t['REGION_AREA'][sel].astype(float)
    flags_edge, flags_star = t['FLAG_EDGE'][sel], t['FLAG_STAR'][sel]
finite = np.isfinite(ra) & np.isfinite(dec)
indices = np.flatnonzero(finite)
fk = SkyCoord(ra[finite]*u.deg, dec[finite]*u.deg, frame='fk5', equinox='J2000')
ic = SkyCoord(ra[finite]*u.deg, dec[finite]*u.deg, frame='icrs')
fk_sep = fk.separation(center).arcsec
ic_sep = ic.separation(center.icrs).arcsec
def position(i, sep):
    j = indices[i]
    return dict(region_id=int(ids[j]), source_id=str(sources[j]).strip(), ra_deg=float(ra[j]), dec_deg=float(dec[j]), separation_arcsec=float(sep[i]), region_area=float(areas[j]), flag_edge=int(flags_edge[j]), flag_star=int(flags_star[j]))
def match(sep):
    order = np.lexsort((ids[indices],sep))
    return dict(closest=position(order[0],sep), inside=[position(i,sep) for i in order if sep[i] <= 3.0])
with fits.open(cube_path,memmap=False) as c, fits.open(mask_path,memmap=False,checksum=True) as m:
    w = WCS(c['DATA'].header).celestial
    mw = WCS(m[0].header).celestial
    labels = m[0].data
    assert labels.shape == (1426,1412)
    yy,xx=np.indices(c['DATA'].data.shape[1:])
    sky=w.pixel_to_world(xx,yy)
    aperture=sky.separation(center).arcsec <= 3.0
    assert int(aperture.sum()) == 705
    # Frame-aware conversion is essential: native cube WCS is FK5, mask WCS is ICRS.
    mx,my = mw.world_to_pixel(sky[aperture])
    near_x,near_y=np.rint(mx).astype(int),np.rint(my).astype(int)
    dx,dy=mx-near_x,my-near_y
    valid=(near_x>=0)&(near_x<labels.shape[1])&(near_y>=0)&(near_y<labels.shape[0])
    counts=Counter(map(int, labels[near_y[valid],near_x[valid]]))
    assert sum(counts.values()) + int((~valid).sum()) == 705
    known={int(i):int(j) for j,i in enumerate(ids)}
    overlaps=[]
    for label,intersection in sorted(counts.items()):
        if label == -1: continue
        full=int(np.count_nonzero(labels==label))
        cat_idx=known.get(label)
        overlaps.append(dict(region_id=label,intersection=intersection,full_mask_area=full,aperture_fraction=intersection/705,region_fraction=intersection/full,jaccard=intersection/(705+full-intersection),catalog_area=float(areas[cat_idx]) if cat_idx is not None else None))
    out=dict(catalog_decompressed_sha256=digest, mask_sha256=mask_sha, mask_shape=list(labels.shape), cube_frame=w.wcs.radesys, mask_frame=mw.wcs.radesys, numpy=np.__version__,astropy=astropy.__version__,wcslib=_wcs.WCSLIB_VERSION,centroid_convention='H-alpha-intensity-weighted centroid',catalog_ngc0628_rows=len(ids), nonfinite_coordinates=int((~finite).sum()), fk5=match(fk_sep), icrs_sensitivity=match(ic_sep), aperture_count=705,grid=dict(max_abs_dx_pixel=float(np.max(np.abs(dx))),max_abs_dy_pixel=float(np.max(np.abs(dy))), min_dx_pixel=float(np.min(dx)),max_dx_pixel=float(np.max(dx)),min_dy_pixel=float(np.min(dy)),max_dy_pixel=float(np.max(dy)), exact_grid_equivalence=bool(np.all(np.abs(dx)<=0.0001)&np.all(np.abs(dy)<=0.0001)),outside_mask=int((~valid).sum())),label_counts=dict(sorted(counts.items())),regions=overlaps)
Path('results/P-0011').mkdir(parents=True,exist_ok=True)
Path('results/P-0011/reference.json').write_text(json.dumps(out,indent=2,allow_nan=False)+'\n',encoding='utf-8')
