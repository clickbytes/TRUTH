"""Independent exact-fixture and Gaussian moment audit for P-0044."""
from collections import defaultdict
from itertools import product
import hashlib
import json
import math
from pathlib import Path
import sys

N = 2048
SIZES = (2, 6, 12, 24, 48, 96, 192, 384, 768)
IDS = ("gaussian_null", "mixture_null", "leaked_reference", "different_bias",
       "central", "ideal_validator", "shared_arm_errors", "larger_gain")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def moments(a, b, rho, r, mean_b=0., reference_corr_b=0.):
    # Let U=A-B and V=A+B-2R. From the covariance matrix the Isserlis
    # expansion of Var(UV) includes both non-zero-mean contributions.
    c_ab = rho*a*b
    c_ar, c_br = rho*a*r*reference_corr_b, b*r*reference_corr_b
    u, v = -mean_b, mean_b
    v_u = a*a + b*b - 2*c_ab
    v_v = a*a + b*b + 2*c_ab + 4*(r*r-c_ar-c_br)
    c_uv = a*a - b*b - 2*(c_ar-c_br)
    return (u*v+c_uv,
            v_u*v_v+c_uv*c_uv+u*u*v_v+v*v*v_u+2*u*v*c_uv)


def expected(name):
    if name == "mixture_null":
        return 0., .8*moments(75.,75.,.5,100.)[1] + .2*moments(200.,200.,.5,100.)[1]
    params = {
        "gaussian_null": (100.,100.,.5,100.),
        "leaked_reference": (100.,100.,.5,100.,0.,.5),
        "different_bias": (100.,80.,.5,100.,60.),
        "central": (100.,90.,.5,100.),
        "ideal_validator": (100.,90.,.5,0.),
        "shared_arm_errors": (100.,90.,.9,100.),
        "larger_gain": (100.,80.,.9,100.),
    }
    return moments(*params[name])


def exact_swaps(d):
    observed = math.fsum(d)
    tolerance = 1e-10*max(1., math.fsum(map(abs, d)))
    flags = (math.fsum(s*x for s,x in zip(mask,d)) >= observed-tolerance
             for mask in product((-1,1), repeat=len(d)))
    return sum(flags) / 2**len(d)


def wilson(success):
    a = success/N
    z = 1.959963984540054
    den = 1+z*z/N
    mid = (a+z*z/(2*N))/den
    rad = z*math.sqrt(a*(1-a)/N+z*z/(4*N*N))/den
    return [max(0.,mid-rad),min(1.,mid+rad)]


def analyze(raw, p40):
    require(raw["protocol"] == "P-0044" and raw["replicates"] == N
            and raw["scenarioSeedBase"] == 202612110144
            and raw["monteCarloPermutationCount"] == 255 and raw["realCohortCeiling"] == 2,
            "simulator metadata")
    require(p40["protocol"] == "P-0040" and p40["referenceVisitBlockCeiling"] == 2, "pinned prior structure")
    fixtures = raw["fixtures"]
    require(len(fixtures) >= 3, "missing exact fixtures")
    for f in fixtures:
        d = f["differences"]
        require(0 < len(d) <= 12, "invalid exact size")
        require(abs(exact_swaps(d)-f["p"]) < 1e-14, "exact swap mismatch")
    require(any(all(v > 0 for v in x["differences"]) for x in fixtures)
            and any(not any(x["differences"]) for x in fixtures), "missing tails/zeros")
    p40_analytical = {(r["gain"],r["rho"],r["referenceSdPpm"],r["blocks"]):r["analyticPower"]
                     for r in p40["rows"] if not r["heterogeneous"]}
    gaussian_models = {"gaussian_null":(0.,.5,100.),"central":(.1,.5,100.),
                       "ideal_validator":(.1,.5,0.),"shared_arm_errors":(.1,.9,100.),
                       "larger_gain":(.2,.9,100.)}
    grid = {}
    out = []
    first = {s: {"sign":None,"continuous":None} for s in IDS}
    max_upper = {s: {"sign":0.,"continuous":0.} for s in ("gaussian_null","mixture_null")}
    measured_means = defaultdict(float)
    expected_ids = set(product(IDS,SIZES))
    for row in sorted(raw["rows"], key=lambda r: (IDS.index(r["id"]),r["blocks"])):
        name,n = row["id"],row["blocks"]
        key = (name,n)
        require(key in expected_ids and key not in grid, f"unexpected/repeated row {key}")
        grid[key] = row
        sign, con = row["signRejections"],row["continuousRejections"]
        require(type(sign) is type(con) is int and 0 <= sign <= N and 0 <= con <= N, "counts")
        require(row["bothRejections"]+row["signOnlyRejections"] == sign and
                row["bothRejections"]+row["continuousOnlyRejections"] == con and
                sign+con-row["bothRejections"] <= N, f"paired discordance {key}")
        if n == 2:
            require(sign == con == 0, "discrete floor of two violated")
        theory, var = expected(name)
        err = abs(row["meanD"]-theory)
        require(err <= 5*math.sqrt(var/(n*N))+1e-8, f"analytic mean mismatch {key}")
        measured_means[name] = max(measured_means[name], err)
        if name in gaussian_models:
            exact = p40_analytical[gaussian_models[name]+(n,)]
            tol = 5*math.sqrt(exact*(1-exact)/N)+1/N
            require(abs(sign/N-exact) <= tol, f"sign method differs from P-0040 {key}")
        a,b = wilson(sign),wilson(con)
        if name in max_upper:
            max_upper[name]["sign"] = max(max_upper[name]["sign"],a[1])
            max_upper[name]["continuous"] = max(max_upper[name]["continuous"],b[1])
        for method,bounds in (("sign",a),("continuous",b)):
            if first[name][method] is None and bounds[0] >= .8:
                first[name][method] = n
        out.append({"id":name,"blocks":n,"repetitions":N,
                    "meanDPpm2":row["meanD"],"analyticMeanDPpm2":theory,
                    "signRejections":sign,"continuousRejections":con,
                    "pairedBothRejections":row["bothRejections"],
                    "pairedSignOnlyRejections":row["signOnlyRejections"],
                    "pairedContinuousOnlyRejections":row["continuousOnlyRejections"],
                    "signWilson95":a,"continuousWilson95":b})
    require(set(grid) == expected_ids, "incomplete registered grid")
    return {"protocol":"P-0044","evidence":"synthetic paired-loss planning only",
            "sourceCeilingIndependentBlocks":p40["referenceVisitBlockCeiling"],
            "registeredSizes":SIZES,"bootstrapped":False,
            "verifiedExactFixtures":len(fixtures),"verifiedRows":len(out),
            "exchangeableNullMaximumWilsonUpper":max_upper,
            "exchangeableNullCalibrationPassed":{
                s:{k:v<=.075 for k,v in m.items()} for s,m in max_upper.items()},
            "firstGridSizeAtWilsonLower80Percent":first,
            "largestMeanAbsoluteDifferencePpm2":dict(measured_means),
            "rows":out}


if __name__ == "__main__":
    if len(sys.argv) != 4:
        raise SystemExit("usage: verify_p0044_robustness.py SIMULATION_JSON P0040_JSON OUTPUT_JSON")
    raw, prior, dest = map(Path,sys.argv[1:])
    simulation, p40_bytes = json.loads(raw.read_bytes()), prior.read_bytes()
    require(hashlib.sha256(p40_bytes).hexdigest() == simulation["planningSha256"] ==
            "9dc645d295898f9abaae12794a033d15a027186de88ac00f63b817b388a52434",
            "wrong P-0040 bytes")
    require(simulation["readinessSha256"] == "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed",
            "wrong source lineage")
    report = analyze(simulation,json.loads(p40_bytes))
    dest.write_text(json.dumps(report,indent=2,allow_nan=False)+"\n",encoding="utf-8",newline="\n")
    print("PASS:", report["verifiedRows"], "registered rows;", report["verifiedExactFixtures"],
          "exact sign-swap fixtures; independent Gaussian moment and sign-power checks")
