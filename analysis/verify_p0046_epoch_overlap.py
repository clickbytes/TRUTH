"""Independent tracked-only P-0046 audit. Calendar midpoint arithmetic, not event timing."""
import copy
from decimal import Decimal
import hashlib
from itertools import combinations
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
P39 = "results/P-0039-readiness.json"
P42 = "results/P-0042-transit-clock.json"
EXPECTED = {
    P39: "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed",
    P42: "958e8e63983e508a789100e33e19d115eaf2c47e14679b4895b42fc2b8abe6d9",
}
RADIUS_DAYS = (30, 90, 180, 365, 730, None)
NUM_TOL = Decimal("3e-9")
# MJD origin → JD → declared BJD epoch, explicitly not a change of time standard.
MJD_TO_RELATIVE_BJD = Decimal("2400000.5") - Decimal(2450000)


def demand(ok, field):
    if not ok:
        raise ValueError(f"P-0046 verification failed: {field}")


def close(x, y, field):
    demand(abs(Decimal(x)-Decimal(y)) <= NUM_TOL, field)


def decode(raw):
    return json.loads(raw, parse_float=Decimal)


def read_inputs():
    payloads = {p: (ROOT/p).read_bytes() for p in EXPECTED}
    for path, data in payloads.items():
        demand(hashlib.sha256(data).hexdigest() == EXPECTED[path], path+" pinned SHA-256")
    return decode(payloads[P39]), decode(payloads[P42])


def identity(row):
    return row["programme"], row["jointObservation"], tuple(row["repeatObservations"])


def original_exposures(row):
    native = row["native_exposures"]
    demand(native and all(e["status"] == "admitted_native_clock" and len(e["clock_keyword_tuples"]) == 1
                          for e in native), "native physical exposure status")
    return [e["clock_keyword_tuples"][0] for e in native]


def set_packing(rows, refs):
    """Exact cardinality by dense bit masks over repeats, one iteration per joint lead."""
    ids = {e:i for i,e in enumerate(sorted(refs))}
    options = {}
    for programme, observation, pair in rows:
        mask = sum(1 << ids[i] for i in pair)
        options.setdefault((programme, observation), set()).add(mask)
    best = {0:0}
    for masks in options.values():
        previous = best.copy()
        for mask, count in previous.items():
            for new in masks:
                if new & mask == 0:
                    joint_mask = new | mask
                    best[joint_mask] = max(best.get(joint_mask,0), count+1)
    return max(best.values())


def rebuild(p39,p42):
    refs = {r["observation"]:r["visit"] for r in p39["reference_status"] if r["status"]=="Archived"}
    archived = {(r["programme"],r["observation"]):r["visit"] for r in p39["joint_status"]
                if r["status"]=="Archived"}
    expected = archived | {(1331,e):v for e,v in refs.items()}
    fits = {}
    d = p42["decision_rule"]
    demand(d["primary_padding_minutes"] == 60 and p42["science_products_retrieved"]==0 and
           not p42["lhs1140b_accessed"], "frozen timing arm / exposure boundary")
    for row in p42["visits"]:
        key = (row["programme"],row["observation"])
        demand(key in expected and key not in fits and row["visit"]==expected[key] and
               row["clock_mode"]=="native_barycentric_metadata", "archived visit roster")
        starts, ends = zip(*row["bjd_tdb_minus_2450000_span_union_days"])
        raw = original_exposures(row)
        start = min(e["bstrtime"] for e in raw)+MJD_TO_RELATIVE_BJD
        end = max(e["bendtime"] for e in raw)+MJD_TO_RELATIVE_BJD
        close(start,min(starts),"independent native envelope start")
        close(end,max(ends),"independent native envelope end")
        primary = row["sensitivity_by_padding_minutes"][str(d["primary_padding_minutes"])]
        passed = primary["status"]=="two_forecast_windows_supported"
        fits[key] = ((start+end)/2, primary["nominal_center_lag_hours"] if passed else None)
    demand(set(fits)==set(expected), "complete archived clock cohort")
    pairs = set(combinations(sorted(refs),2))
    frozen_pairs = {tuple(p["observations"]) for p in p39["cost"]["repeat_pairs"]}
    demand(len(pairs)==len(frozen_pairs)==6 and pairs==frozen_pairs,"fixed six repeat pairs")
    midpoints = {o:fits[1331,o][0] for o in refs}
    gaps = {}
    for r in p39["cost"]["all_charge_screen_rows"]:
        if not r["apt_charge_within_10pct"]:
            continue
        p,o = r["programme"], r["joint_observation"]
        e = tuple(r["repeat_observations"])
        demand(e in pairs and (p,o) in archived, "charge-screen row identity")
        m, lag = fits[p,o]
        if lag is None:
            continue
        key = p,o,e
        demand(key not in gaps, "duplicate cost and timing row")
        gaps[key] = tuple(m-midpoints[o] for o in e)
    return midpoints, pairs, fits, gaps


def verify(result,p39,p42):
    demand(result["protocol"]=="P-0046" and result["inputSha256"]==EXPECTED and
           not result["observationalSuperiorityTested"] and not result["lhs1140bAccessed"],
           "scope or provenance")
    midpoint, pairs, fits, gaps = rebuild(p39,p42)
    reported_pairs = set()
    for r in result["referencePairs"]:
        e = tuple(r["repeatObservations"])
        demand(e in pairs and e not in reported_pairs, "repeat pair identity")
        reported_pairs.add(e)
        demand(len(r["spanMidpointsBjdTdbMinus2450000Days"])==2,"two reference midpoints")
        for actual, o in zip(r["spanMidpointsBjdTdbMinus2450000Days"],e,strict=True):
            close(actual,midpoint[o],"reference midpoint")
        close(r["calendarLagDays"],abs(midpoint[e[0]]-midpoint[e[1]]),"repeat calendar lag")
    demand(reported_pairs==pairs,"all reference pairs")
    reported_rows = set()
    for r in result["costAndTimingRows"]:
        key = identity(r)
        demand(key in gaps and key not in reported_rows, "unique cost- and timing-eligible row")
        reported_rows.add(key)
        m, lag = fits[key[:2]]
        close(r["jointSpanMidpointBjdTdbMinus2450000Days"],m,"joint midpoint")
        close(r["jointForecastLagHours"],lag,"fixed primary-pass forecast lag")
        for value, expected in zip(r["signedDaysAfterReferenceSpanMidpoints"],gaps[key],strict=True):
            close(value,expected,"signed epoch gap")
        close(r["farthestReferenceAbsoluteDays"],max(map(abs,gaps[key])),"maximum absolute epoch gap")
    demand(reported_rows==set(gaps),"all cost+clock rows")
    close(result["earliestJointOffsetToAnyReferenceDays"],
          min(abs(g) for row in gaps.values() for g in row),"nearest single reference")
    close(result["earliestJointOffsetToNearestRepeatPairDays"],
          min(max(map(abs,row)) for row in gaps.values()),"nearest fully covered repeat pair")
    summary = result["radiusSensitivity"]
    demand(tuple(r["epochRadiusDays"] for r in summary)==RADIUS_DAYS, "frozen epoch radii")
    for r in summary:
        radius = r["epochRadiusDays"]
        admitted = {key for key, row in gaps.items() if radius is None or all(abs(g)<=radius for g in row)}
        optimum = set_packing(admitted,midpoint)
        demand(r["eligibleRows"]==len(admitted) and r["distinctJointLeads"]==len({u[:2] for u in admitted})
               and r["optimalDisjointBlockCount"]==optimum, f"exact capacities at radius {radius}")
        w = [identity(x) for x in r["oneWitness"]]
        demand(len(w)==optimum and set(w)<=admitted and len({u[:2] for u in w})==len(w)
               and len({o for u in w for o in u[2]})==2*len(w), f"witness reuse/eligibility at radius {radius}")
    return len(gaps), tuple(r["optimalDisjointBlockCount"] for r in summary)


def negative_tests(result,p39,p42):
    wrong_gap = copy.deepcopy(result)
    wrong_gap["costAndTimingRows"][0]["signedDaysAfterReferenceSpanMidpoints"][0] += 1
    reused_e = copy.deepcopy(result)
    witness = reused_e["radiusSensitivity"][-1]["oneWitness"]
    # All repeat pairs are valid for these distinct joint leads at unbounded radius.
    # This mutation deliberately makes both rows reuse the same e exposures.
    witness[1]["repeatObservations"] = witness[0]["repeatObservations"].copy()
    for changed in (wrong_gap,reused_e):
        try:
            verify(changed,p39,p42)
        except ValueError:
            continue
        raise ValueError("P-0046 verifier accepted a known-invalid mutation")


if __name__=="__main__":
    if len(sys.argv)>2:
        raise SystemExit("usage: python -B analysis/verify_p0046_epoch_overlap.py [RESULT_JSON]")
    path = Path(sys.argv[1]) if len(sys.argv)==2 else ROOT/"results/P-0046-epoch-overlap.json"
    baseline, clock = read_inputs()
    outcome = decode(path.read_bytes())
    rows, capacity = verify(outcome,baseline,clock)
    negative_tests(outcome,baseline,clock)
    print(f"PASS: independent Decimal clock/gap audit, {rows} eligible rows; exact disjoint capacities "
          f"{capacity} for 30/90/180/365/730/unbounded days; gap and witness mutations rejected.")
