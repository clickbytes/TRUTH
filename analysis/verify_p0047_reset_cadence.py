"""Independent compact check; optional raw INT_TIMES-only aggregate replay."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import struct

ROOT=Path(__file__).resolve().parents[1]
PIN="79a95f6af6b5a116124bf0e8f7b23c3ceea9ca0c751d6947e4597ef24ab8b72b"


def close(a,b,tol=1e-8):
    return math.isclose(a,b,abs_tol=tol,rel_tol=0.)


def verify(result, upstream, raw_dir=None):
    assert result["inputs_sha256"]["p0045_compact_result"]==PIN
    assert result["protocol"]=="P-0047" and result["exploratory_follow_on"]
    assert result["thresholds"]==dict(absolute_tolerance_seconds=.002,shape_tolerance=.003,
        fraction_required_per_metric=.99,coverage_fraction_base_tolerance=.002,
        window_partial_periods_allowance=2,long_gap_reset_multiple=2)
    src={(x["programme"],x["observation"]):x for x in upstream["objects"]}
    out={(x["programme"],x["observation"]):x for x in result["objects"]}
    assert src.keys()==out.keys() and len(src)==len(out)==len(result["objects"])==3
    receipts={x["mast_uri"]:x for x in upstream["capture"]["requests"] if x["kind"]=="int_times_data"}
    rows=windows=0
    for key,o in out.items():
        p=src[key]
        h=p["primary"]
        f=h["TFRAME"]
        sci=h["NGROUPS"]*h["NFRAMES"]+(h["NGROUPS"]-1)*h["GROUPGAP"]
        rst=h["NRESETS"]
        duty=sci/(sci+rst)
        expected=[sci*f,rst*f,(sci+rst)*f]
        assert h["READPATT"]=="NRSRAPID" and sci==5 and rst==1
        z=o["primary_frame_model"]
        assert all(close(z[f"predicted_{k}_seconds"],v) for k,v in zip(("width","gap","step"),expected))
        assert close(z["predicted_science_fraction"],duty)
        n=p["clock"]["table_rows"]; rows+=n
        x=receipts[o["mast_uri"]]
        assert o["int_times_receipt"]["sha256"]==x["sha256"]
        assert o["int_times_receipt"]["range_inclusive"]==x["range_inclusive"]
        assert n==o["integrations"] and 52*n==x["bytes"]
        raw_rows=None
        if raw_dir:
            name=Path(x["file"])
            assert not name.is_absolute() and name.name==str(name)
            buf=(raw_dir/name).read_bytes()
            assert len(buf)==52*n and hashlib.sha256(buf).hexdigest()==x["sha256"]
            raw_rows=list(struct.iter_unpack(">i6d",buf))
            assert [r[0] for r in raw_rows]==list(range(1,n+1))
        assert set(o["clock_metrics"])=={"utc_mjd","barycentric_mjd"}
        for k,m in o["clock_metrics"].items():
            for typ,want,count in zip(("width","gap","step"),expected,(n,n-1,n-1)):
                rec=m["absolute_model"][typ]; s=rec["observed_summary"]
                assert close(want,rec["predicted"]) and s["count"]==count
                assert s["min"]>want+.002 and rec["within_tolerance_count"]==0 and not rec["passes_99pct"]
            assert not m["all_absolute_metrics_pass"] and m["both_frame_ratios_pass"]
            for typ,want in (("science",duty),("reset",1-duty)):
                rec=m["frame_ratio_model"][typ]; s=rec["observed_summary"]
                assert close(rec["predicted"],want) and s["count"]==n-1
                assert abs(s["min"]-want)<=.003 and abs(s["max"]-want)<=.003
                assert rec["within_tolerance_count"]==n-1 and rec["passes_99pct"]
            assert m["unexpected_long_gap_count"]==m["maximum_missing_ids_between_rows"]==0
            if raw_rows:
                i,j=(1,3) if k=="utc_mjd" else (4,6)
                widths=[86400*(r[j]-r[i]) for r in raw_rows]
                steps=[86400*(raw_rows[t+1][i]-raw_rows[t][i]) for t in range(n-1)]
                gaps=[86400*(raw_rows[t+1][i]-raw_rows[t][j]) for t in range(n-1)]
                for typ,vals in (("width",widths),("gap",gaps),("step",steps)):
                    s=m["absolute_model"][typ]["observed_summary"]
                    assert close(min(vals),s["min"]) and close(max(vals),s["max"])
                assert all(abs(w/t-duty)<=.003 and abs(g/t-(1-duty))<=.003
                           for w,g,t in zip(widths,gaps,steps))
        original=p["clock"]["forecast_windows"]
        assert set(original)==set(o["forecast_windows"])
        for event,w in o["forecast_windows"].items():
            q=original[event]; windows+=1
            L=86400*(q["window_bjd_tdb_minus_2450000_days"][1]-q["window_bjd_tdb_minus_2450000_days"][0])
            assert close(w["window_seconds"],L) and close(w["absolute_tolerance"],.002+2*expected[2]/L)
            assert close(w["p0045_reported_timestamp_union_fraction"],q["coverage_fraction"])
            assert abs(q["coverage_fraction"]-duty)<=w["absolute_tolerance"]
            assert w["passes_regular_cadence_fraction_check"] and not w["p0045_original_95pct_and_30s_gate_pass"]
    assert rows==54897 and windows==5
    assert result["summary"]==dict(objects=3,physical_integration_rows=rows,object_clock_cases=6,
        absolute_cases_passing=0,ratio_cases_passing=6,forecast_windows=windows,
        model_fraction_windows_passing=5,p0045_original_windows_passing=0)
    s=result["scope"]
    assert s["network_requests"]==s["science_hdu_bodies_opened"]==0
    assert not any(s[f] for f in ("lhs1140b_accessed","empirical_detector_duty_cycle_verified",
        "actual_contacts_or_dq_coverage_verified","physical_reset_cause_verified","p0045_original_coverage_gate_changed"))


if __name__=="__main__":
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--approved-capture",type=Path)
    opt=cli.parse_args()
    prior=(ROOT/"results/P-0045-integration-clock.json").read_bytes()
    assert hashlib.sha256(prior).hexdigest()==PIN
    verify(json.loads((ROOT/"results/P-0047-reset-cadence.json").read_bytes()),
           json.loads(prior), opt.approved_capture)
    print("PASS P-0047: all six ratio checks passed, no absolute clock case passed, P-0045 gate unchanged."
          + (" Independently recomputed all approved raw timing rows." if opt.approved_capture else " Raw bytes not read."))
