"""Verify the P-0036 scenarios by minimizing the variance from a covariance matrix."""

import csv
import json
import math
import sys
from pathlib import Path


prefix = Path(sys.argv[1])
with prefix.with_suffix(".json").open(encoding="utf-8") as file:
    report = json.load(file)
scale = report["readoutScalePpm"]


def pair(q, b, r, c, offset):
    a = 1 + q * q
    cross = c * q * q
    proxy = b * b + q * q
    repeat_var = (a + r * q * q) / 2
    w = cross / proxy
    conditional_var = a - 2 * w * cross + w * w * proxy
    return scale * math.sqrt(repeat_var), scale * math.sqrt(conditional_var + (w * offset) ** 2)


for threshold in report["zeroOffsetBreakEven"]:
    q, b, r = (threshold[key] for key in ("stellarToReadout", "proxyToReadout", "repeatCorrelation"))
    c = threshold["minimumProxyCorrelation"]
    repeated, corrected = pair(q, b, r, c, 0)
    if not math.isclose(repeated, corrected, rel_tol=0, abs_tol=1e-10):
        raise SystemExit("Break-even boundary does not yield equal RMS.")
    if threshold["improvementPossible"] != (c < 1):
        raise SystemExit("Break-even boundary has inconsistent feasibility.")

with prefix.with_suffix(".csv").open(encoding="utf-8", newline="") as file:
    rows = list(csv.DictReader(file))
if len(rows) != 288 or report["scenarioCount"] != len(rows):
    raise SystemExit("Missing registered scenarios.")

keys = ("stellar_to_readout", "proxy_to_readout", "repeat_correlation", "proxy_correlation", "offset_to_readout")
improvements = 0
for row in rows:
    repeated, corrected = pair(*(float(row[key]) for key in keys))
    for actual, field in ((repeated, "repeat_rms_ppm"), (corrected, "proxy_rms_ppm")):
        if not math.isclose(actual, float(row[field]), rel_tol=0, abs_tol=1e-10):
            raise SystemExit(f"Reported RMS differs for {field}.")
    improvements += corrected < repeated
if improvements != report["proxyImprovementCount"]:
    raise SystemExit("Improvement count differs.")
print("PASS: verified all 24 break-even boundaries and 288 equal-cost scenarios.")
