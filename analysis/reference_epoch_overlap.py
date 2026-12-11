"""Deterministic calendar overlap screen for frozen transit cohorts (P-0046)."""
import hashlib
from itertools import combinations
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
PINS = {
    "results/P-0039-readiness.json": "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed",
    "results/P-0042-transit-clock.json": "958e8e63983e508a789100e33e19d115eaf2c47e14679b4895b42fc2b8abe6d9",
}
RADIUS_DAYS = (30, 90, 180, 365, 730, None)


def read(path, tag):
    raw = (ROOT / path).read_bytes()
    if hashlib.sha256(raw).hexdigest() != PINS[path]:
        raise ValueError(f"{tag} sha256 mismatch")
    x = json.loads(raw)
    if x["protocol"] != tag:
        raise ValueError(f"{tag} protocol mismatch")
    return x


def stamp(v):
    spans = v["bjd_tdb_minus_2450000_span_union_days"]
    if v["clock_mode"] != "native_barycentric_metadata" or not spans:
        raise ValueError("non-native span clock")
    return (spans[0][0]+spans[-1][1])/2.


def exact_disjoint(rows, cap):
    for k in range(min(cap,len(rows)),0,-1):
        for chosen in combinations(rows,k):
            joints = {(r["programme"],r["jointObservation"]) for r in chosen}
            repeat = {id for r in chosen for id in r["repeatObservations"]}
            if len(joints)==k and len(repeat)==2*k:
                return k,[{"programme":r["programme"],"jointObservation":r["jointObservation"],
                           "repeatObservations":r["repeatObservations"]} for r in chosen]
    return 0,[]


def analyze():
    a,b = [read(path,tag) for path,tag in zip(PINS,("P-0039","P-0042"))]
    lookup={(v["programme"],v["observation"]):v for v in b["visits"]}
    if len(lookup)!=len(b["visits"]):
        raise ValueError("repeated visit identity")
    repeat_ids=sorted(v["observation"] for v in a["reference_status"] if v["status"]=="Archived")
    repeat={i:stamp(lookup[1331,i]) for i in repeat_ids}
    if set(repeat)!=set(n for p,n in lookup if p==1331):
        raise ValueError("reference mismatch")
    pairs=[{"repeatObservations":[x,y],"spanMidpointsBjdTdbMinus2450000Days":[repeat[x],repeat[y]],
            "calendarLagDays":abs(repeat[x]-repeat[y])} for x,y in combinations(repeat_ids,2)]
    rows=[]
    source_rows=[r for r in a["cost"]["all_charge_screen_rows"] if r["apt_charge_within_10pct"]]
    for r in sorted(source_rows,key=lambda q:(q["programme"],q["joint_observation"],q["repeat_observations"])):
        p,n=r["programme"],r["joint_observation"]
        visit=lookup[p,n]
        status=visit["sensitivity_by_padding_minutes"]["60"]
        if status["status"]!="two_forecast_windows_supported":
            continue
        mid=stamp(visit)
        gaps=[mid-repeat[x] for x in r["repeat_observations"]]
        rows.append({"programme":p,"jointObservation":n,"repeatObservations":r["repeat_observations"],
                     "jointSpanMidpointBjdTdbMinus2450000Days":mid,
                     "jointForecastLagHours":status["nominal_center_lag_hours"],
                     "signedDaysAfterReferenceSpanMidpoints":gaps,
                     "farthestReferenceAbsoluteDays":max(map(abs,gaps))})
    screening=[]
    for d in RADIUS_DAYS:
        ok=[r for r in rows if d is None or r["farthestReferenceAbsoluteDays"]<=d]
        cap,witness=exact_disjoint(ok,len(repeat)//2)
        screening.append({"epochRadiusDays":d,"eligibleRows":len(ok),
                          "distinctJointLeads":len({(r["programme"],r["jointObservation"]) for r in ok}),
                          "optimalDisjointBlockCount":cap,"oneWitness":witness})
    return {"protocol":"P-0046","inputSha256":PINS,
            "units":"days between native exposure span midpoints; b/e lag is forecast hours",
            "earliestJointOffsetToAnyReferenceDays":min(abs(g) for r in rows for g in r["signedDaysAfterReferenceSpanMidpoints"]),
            "earliestJointOffsetToNearestRepeatPairDays":min(r["farthestReferenceAbsoluteDays"] for r in rows),
            "referencePairs":pairs,"costAndTimingRows":rows,"radiusSensitivity":screening,
            "observationalSuperiorityTested":False,"lhs1140bAccessed":False}


if __name__=="__main__":
    if len(sys.argv)!=2:
        raise SystemExit("usage: reference_epoch_overlap.py OUTPUT_JSON")
    r=analyze()
    destination = Path(sys.argv[1])
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_text(json.dumps(r,indent=2,allow_nan=False)+"\n",encoding="utf-8",newline="\n")
    print(json.dumps(r["radiusSensitivity"]))
