"""Reproduce the four P-0033 residuals with dense least squares and SciPy."""

import json
import sys
from pathlib import Path

import numpy as np
from scipy.stats import chi2


folder = Path(sys.argv[1])
with open(sys.argv[2], encoding="utf-8") as handle:
    report = json.load(handle)
samples = {visit: np.loadtxt(folder / f"visit{visit}.txt") for visit in range(1, 5)}
checks = []
for result in report["comparisons"]:
    a = samples[result["firstVisit"]]
    b = samples[result["secondVisit"]]
    lo, hi = result["lowerMicrometres"], result["upperMicrometres"]
    a = a[(a[:, 0] >= lo) & (a[:, 0] <= hi)]
    b = b[(b[:, 0] >= lo) & (b[:, 0] <= hi)]
    if not np.array_equal(a[:, :3], b[:, :3]):
        raise SystemExit("Visit grids differ.")
    sigma = np.hypot(a[:, 4], b[:, 4])
    model = np.column_stack((np.ones(len(a)), a[:, 0] - (lo + hi) / 2)) / sigma[:, None]
    data = (a[:, 3] - b[:, 3]) / sigma
    coefficients = np.linalg.lstsq(model, data, rcond=None)[0]
    statistic = np.linalg.norm(data - model @ coefficients) ** 2
    np.testing.assert_allclose(coefficients, [result["interceptPpm"], result["slopePpmPerMicrometre"]],
                               atol=1e-10, rtol=0)
    np.testing.assert_allclose(statistic, result["chiSquared"], atol=1e-10, rtol=0)
    checks.append(statistic)
reference = chi2.sf(sum(checks), report["totalDegreesOfFreedom"])
np.testing.assert_allclose(reference, report["referenceUpperTail"], atol=1e-12, rtol=0)
print(f"PASS: four independent residual calculations and reference tail {reference:.12f}.")
