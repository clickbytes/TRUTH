"""Independent exact paired-sign planning verification for P-0040."""
from collections import defaultdict
from functools import lru_cache
import hashlib
from itertools import product
import json
from math import asin, comb, fsum, pi, sqrt
from pathlib import Path
import sys

LEVEL = .05
GOAL = .8
SIZES = (2, 6, 12, 24, 48, 96, 192, 384, 768)
GAINS = (0., .05, .1, .2)
RHOS = (0., .5, .9)
SIGMAS = (0., 100.)
HET = (False, True)
N = 4096
PIN = "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed"


def need(condition, reason):
    if not condition:
        raise ValueError(reason)


@lru_cache(maxsize=None)
def exact_cutoff(n):
    denominator = 2 ** n
    cumulative = 0
    last = n + 1
    for positive in range(n, -1, -1):
        next_sum = cumulative + comb(n, positive)
        if next_sum * 20 > denominator:
            break
        last, cumulative = positive, next_sum
    return last, cumulative / denominator


def block(g, rho, r, h):
    # Direct covariance transform of the two arm errors and common validator.
    a, b = 100. * h, 100. * h * (1. - g)
    covariance_ab = rho * a * b
    u_var = a*a + b*b - 2*covariance_ab
    v_var = a*a + b*b + 2*covariance_ab + 4*r*r
    uv_cov = a*a - b*b
    return .5 + asin(uv_cov / sqrt(u_var*v_var)) / pi, uv_cov, u_var*v_var + uv_cov**2


def model(g, rho, r, hetero):
    # Polynomial multiplication yields a Poisson-binomial count distribution.
    count = [1.]
    m1 = v1 = 0.
    out = {}
    low = block(g, rho, r, .75 if hetero else 1.)
    high = block(g, rho, r, 1.25 if hetero else 1.)
    for n in range(1, SIZES[-1] + 1):
        p, mean, var = low if n % 2 else high
        next_count = [0.] * (n + 1)
        for k, weight in enumerate(count):
            next_count[k] += weight * (1 - p)
            next_count[k + 1] += weight * p
        count = next_count
        m1 += mean
        v1 += var
        if n in SIZES:
            need(abs(fsum(count)-1.) <= 1e-12, "probability recursion did not preserve mass")
            cutoff, alpha = exact_cutoff(n)
            power = fsum(count[cutoff:])
            if g == 0:
                need(abs(power-alpha) <= 1e-12 and alpha <= LEVEL, "null calibration")
            out[n] = (cutoff, alpha, power, m1/n, v1/n**2)
    return out


def wilson(success, n):
    z = 1.959963984540054
    p = success / n
    factor = 1 + z*z/n
    center = (p + z*z/(2*n))/factor
    radius = z*sqrt((p*(1-p)+z*z/(4*n))/n)/factor
    return max(0., center-radius), min(1., center+radius)


def score(pilot, input_path):
    source = input_path.read_bytes()
    need(hashlib.sha256(source).hexdigest() == PIN, "P-0039 input bytes changed")
    cap = json.loads(source)["design"]["optimistic_disjoint_block_ceiling"]
    need(cap == 2, "wrong planning ceiling")
    need(pilot["protocol"] == "P-0040" and pilot["replicates"] == N
         and pilot["scenarioSeedBase"] == 202612110140 and pilot["readinessSha256"] == PIN
         and pilot["realCohortCeiling"] == cap, "wrong simulation run metadata")
    raw = {}
    for row in pilot["rows"]:
        key = tuple(row[k] for k in ("gain", "rho", "referenceSdPpm", "heterogeneous", "blocks"))
        need(key not in raw, f"duplicate row {key}")
        raw[key] = row
    shape = list(product(GAINS,RHOS,SIGMAS,HET))
    need(set(raw) == {s+(n,) for s in shape for n in SIZES}, "wrong registered grid")
    all_rows = []
    min_n = []
    discrepancies = defaultdict(float)
    for s in shape:
        g, rho, r, h = s
        settings = {"gain": g, "rho": rho, "referenceSdPpm": r, "heterogeneous": h}
        adequate = None
        for n, (cutoff, alpha, power, d_mean, d_var) in model(*s).items():
            o = raw[s+(n,)]
            reject = o["rejections"]
            need(type(reject) is int and 0 <= reject <= N and o["experimentCount"] == N and
                 o["ties"] == 0, f"unexpected replicate count or tie under continuous model {s,n}")
            need(o["noTieThreshold"] == cutoff, f"critical count mismatch {s,n}")
            se_power = sqrt(power*(1-power)/N)
            se_mean = sqrt(d_var/N)
            reject_diff = abs(reject/N-power)
            d_diff = abs(o["meanD"]-d_mean)
            discrepancies["maxPowerErrorFractionOfAllowed"] = max(
                discrepancies["maxPowerErrorFractionOfAllowed"], reject_diff/(5*se_power + 1/N))
            discrepancies["maxMeanErrorFractionOfAllowed"] = max(
                discrepancies["maxMeanErrorFractionOfAllowed"], d_diff/(5*se_mean + 1e-8))
            need(reject_diff <= 5*se_power + 1/N, f"power tolerance failed {s,n}")
            need(d_diff <= 5*se_mean + 1e-8, f"mean tolerance failed {s,n}")
            low, high = wilson(reject, N)
            passes = power >= GOAL and low >= GOAL
            if adequate is None and passes:
                adequate = n
            all_rows.append(settings | {"blocks": n, "criticalPositiveCount": cutoff,
                             "exactNullRejection": alpha, "analyticPower": power,
                             "rejections": reject, "experimentCount": N,
                             "mc95WilsonInterval": [low, high], "analyticMeanDPpm2": d_mean,
                             "simulatedMeanDPpm2": o["meanD"], "gated": passes})
        min_n.append(settings | {"firstAdequateGridBlocks": adequate})
    return {"protocol": "P-0040", "readinessInputSha256": PIN, "referenceVisitBlockCeiling": cap,
            "sizeGrid": SIZES, "test": "one-sided exact independent paired sign test", "alpha": LEVEL,
            "targetPower": GOAL, "rowsVerified": len(all_rows), "discrepancies": dict(discrepancies),
            "view": "synthetic planning only; not measured astronomical power or time request",
            "firstAdequateBlocks": min_n, "rows": all_rows}


if __name__ == "__main__":
    if len(sys.argv) != 4:
        raise SystemExit("usage: python analysis/verify_p0040_power.py SIMULATION_JSON READINESS_JSON OUTPUT_JSON")
    raw_path, source, output = map(Path, sys.argv[1:])
    result = score(json.loads(raw_path.read_bytes()), source)
    output.write_text(json.dumps(result, indent=2, allow_nan=False) + "\n", encoding="utf-8", newline="\n")
    print(f"PASS: {result['rowsVerified']} synthetic scenarios matched analytic power and moments")
