"""Independent NumPy dense GLS check of the pooled P-0030 calculation.

Reads only wavelength centres and reported errors from the P-0020 files.
"""
import argparse
import hashlib
import json
import platform
from pathlib import Path

import numpy as np

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("visit_directory", type=Path)
parser.add_argument("reference_report", type=Path)
parser.add_argument("output", type=Path)
args = parser.parse_args()
result = json.loads(args.reference_report.read_bytes())
VISITS = []
for index, entry in enumerate(result["inputs"], 1):
    source = args.visit_directory / f"visit{index}.txt"
    if hashlib.sha256(source.read_bytes()).hexdigest() != entry["sha256"]:
        raise SystemExit(f"Input checksum mismatch for {source.name}.")
    VISITS.append(np.loadtxt(source, skiprows=1, usecols=(0, 4)))
if len(VISITS) != 4:
    raise SystemExit("Expected all four locked P-0020 visits.")
BANDS = ((3.15, 3.55), (2.20, 2.50))


def mode(n, rho):
    r = rho ** np.abs(np.subtract.outer(np.arange(n), np.arange(n)))
    return np.linalg.cholesky(r) @ np.ones(n) / np.sqrt(n)


def pooled_sd(rho, prior_rho, arm):
    groups = []
    for vi, visit in enumerate(VISITS):
        for bi, (lo, hi) in enumerate(BANDS):
            rows = visit[(visit[:, 0] >= lo) & (visit[:, 0] <= hi)]
            groups.append((vi, bi, rows, False))
    bi = 0 if arm == "repeat_3.15_3.55" else 1
    lo, hi = BANDS[bi]
    selected = VISITS[0][(VISITS[0][:, 0] >= lo) & (VISITS[0][:, 0] <= hi)]
    errs = np.sqrt(np.mean(np.stack([v[(v[:, 0] >= lo) & (v[:, 0] <= hi), 1] ** 2 for v in VISITS]), axis=0))
    groups.append((4, bi, np.column_stack((selected[:, 0], errs)), True))

    n = sum(len(g[2]) for g in groups)
    p = 2 + 2 * len(groups)
    x = np.zeros((n, p))
    sigma = np.zeros((n, n))
    offsets = []
    off = 0
    for gi, (visit, band, rows, follow) in enumerate(groups):
        offsets.append(off)
        lam, err = rows[:, 0], rows[:, 1]
        mid, half = (lam.min() + lam.max()) / 2, (lam.max() - lam.min()) / 2
        g33 = np.exp(-0.5 * ((lam - 3.30) / 0.12) ** 2)
        g235 = np.exp(-0.5 * ((lam - 2.35) / 0.08) ** 2)
        x[off:off+len(rows), 0] = g33 + (0.35 * g235 if band else 0)
        x[off:off+len(rows), 1] = g33 + (0.90 * g235 if band else 0)
        x[off:off+len(rows), 2+2*gi] = 1
        x[off:off+len(rows), 3+2*gi] = (lam-mid)/half
        r = rho ** np.abs(np.subtract.outer(np.arange(len(rows)), np.arange(len(rows))))
        sigma[off:off+len(rows), off:off+len(rows)] = np.outer(err, err) * r
        off += len(rows)

    for i, (va, ba, a, fa) in enumerate(groups):
        if fa:
            continue
        for j in range(i+1, len(groups)):
            vb, bb, b, fb = groups[j]
            if fb or va != vb or ba == bb:
                continue
            qa, qb = mode(len(a), rho), mode(len(b), rho)
            cross = 0.30 * np.outer(a[:, 1] * qa, b[:, 1] * qb)
            ai, bj = offsets[i], offsets[j]
            sigma[ai:ai+len(a), bj:bj+len(b)] = cross
            sigma[bj:bj+len(b), ai:ai+len(a)] = cross.T

    f = x.T @ np.linalg.solve(sigma, x)
    prior = np.array([[1, -prior_rho], [-prior_rho, 1]]) / (100**2 * (1-prior_rho**2))
    h = f.copy()
    h[:2, :2] += prior
    posterior = np.linalg.inv(h)
    return float(np.sqrt(posterior[0, 0]))


checked = []
for arm in ("repeat_3.15_3.55", "add_2.20_2.50"):
    expected = next(s["equal_visit_pooled"]["atmospheric_sd_ppm"] for s in result["scenarios"]
                    if s["within_band_rho"] == 0.4 and s["atmospheric_stellar_prior_correlation"] == 0.0
                    and s["followup_choice"] == arm)
    actual = pooled_sd(0.4, 0.0, arm)
    diff = abs(actual - expected)
    if diff > 1e-8:
        raise SystemExit(f"independent check failed: {arm}: {actual:.12f} vs {expected:.12f}, Δ={diff:.3g}")
    checked.append({"arm": arm, "csharp_sd_ppm": expected, "numpy_sd_ppm": actual, "absolute_difference_ppm": diff})
report={"protocol":"P-0030","evidence_type":"independent deterministic numerical check",
        "implementation":"NumPy dense covariance solve, independent from C# triangular factorization",
        "python_version":platform.python_version(),"numpy_version":np.__version__,
        "lf_normalized_source_sha256":hashlib.sha256(Path(__file__).read_bytes().replace(b"\r\n", b"\n")).hexdigest(),
        "rho":0.4,"prior_correlation":0.0,"checks":checked,"tolerance_ppm":1e-8}
with args.output.open("x", encoding="utf-8", newline="\n") as file:
    json.dump(report, file, indent=2)
    file.write("\n")
print(json.dumps(report,indent=2))
