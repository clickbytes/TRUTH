"""Independent metadata-only geometry/coverage check for P-0034."""
import hashlib
import json
import math
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
EARTH_RADIUS_M = 6_371_008.8

def interval(a, b, c, d):
    width = max(0.0, min(b, d) - max(a, c))
    smaller = min(b - a, d - c)
    return {"intersection_um": width, "fraction_of_narrower": width / smaller}

phase_deg = 57.521
range_km = 27_220_559.8234
f = (1 + math.cos(math.radians(phase_deg))) / 2
angular_diameter_rad = 2 * math.asin(EARTH_RADIUS_M / (range_km * 1000))
clear6 = (0.350, 0.950)
earth_hrII = (1.05, 4.8)
titan_vims = (0.8842, 5.1225)

sources = {}
for path in sorted((ROOT / "sources").glob("P-0034-*")):
    if path.is_file() and path.suffix != ".md":
        sources[path.name] = {
            "bytes": path.stat().st_size,
            "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
        }

out = {
    "method": "standard-library math and hashlib; metadata endpoints only",
    "earth": {
        "phase_deg": phase_deg,
        "illuminated_fraction": f,
        "range_km": range_km,
        "mean_radius_m": EARTH_RADIUS_M,
        "angular_diameter_rad": angular_diameter_rad,
        "angular_diameter_arcsec": angular_diameter_rad * 180 / math.pi * 3600,
        "HRII_vs_Clear6": interval(*earth_hrII, *clear6),
    },
    "titan_vims_vs_Clear6": interval(*titan_vims, *clear6),
    "source_files": sources,
    "limits": "No spectrum/pixel/FITS/QUBE samples read; overlap is metadata envelope only.",
}
dest = ROOT / "results" / "P-0034-metadata-audit.json"
dest.parent.mkdir(exist_ok=True)
reference = json.loads(dest.read_text(encoding="utf-8"))
for key in reference.keys() - {"source_files"}:
    assert reference[key] == out[key], key
for filename, digest in sources.items():
    assert reference["source_files"][filename] == digest, filename
print(f"Verified arithmetic and {len(sources)} locally available source digests.")
print(json.dumps(out, indent=2))
