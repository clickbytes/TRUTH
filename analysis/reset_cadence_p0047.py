"""P-0047: approved INT_TIMES bodies only, no FITS science HDU or network access."""
from hashlib import sha256
import json
from math import fsum, isfinite
from pathlib import Path
from statistics import median
import struct
import sys

INPUT_SHA = "79a95f6af6b5a116124bf0e8f7b23c3ceea9ca0c751d6947e4597ef24ab8b72b"
MANIFEST_SHA = "5dee944a505fdb42f79751d1f20e946446dad9bb8caee5794763097a33433bca"
S_PER_DAY = 86400
ABS_TOL_SECONDS = .002
RATIO_TOL = .003
PASS_FRACTION = .99
COVERAGE_BASE_TOLERANCE = .002
FILE_IDS = {(1331,1), (6456,1), (9256,9)}
FIELDS = ("integration_number", "int_start_mjd_utc", "int_mid_mjd_utc", "int_end_mjd_utc",
          "int_start_bjd_tdb", "int_mid_bjd_tdb", "int_end_bjd_tdb")
FORMAT = struct.Struct(">i6d")


def require(ok, reason):
    if not ok:
        raise ValueError(f"P-0047: {reason}")


def digest(chunk):
    return sha256(chunk).hexdigest()


def read_pinned(path, pin):
    raw = path.read_bytes()
    require(digest(raw) == pin, f"pinned file differs: {path.name}")
    return json.loads(raw)


def rows_for(obj, receipts, capture_dir):
    require(obj["status"]=="timing_table_verified_only", "input object not a verified timing table")
    schema = obj["int_times_schema"]
    require(schema["formats"]==["J"]+["D"]*6 and tuple(schema["fields"])==FIELDS
            and schema["naxis1"]==FORMAT.size and schema["naxis2"]>=2, "wrong INT_TIMES layout")
    hdu, = [h for h in obj["hdu_map"] if h["extension_name"]=="INT_TIMES"]
    require(hdu["extension_type"]=="BINTABLE" and hdu["bitpix"]==8 and hdu["pcount"]==0 and
            hdu["gcount"]==1 and hdu["dimensions"]==[FORMAT.size, schema["naxis2"]],"wrong INT_TIMES HDU")
    receipt, = [r for r in receipts if r["kind"]=="int_times_data" and r["mast_uri"]==obj["mast_uri"]]
    require(receipt["http"]==206 and receipt["body_read"] and not receipt["failure"]
            and receipt["hdu"]==hdu["hdu"] and receipt["range_inclusive"]==
            [hdu["data_start"],hdu["data_start"]+hdu["data_bytes"]-1], "unauthorized timing slice")
    filename = receipt["file"]
    require(Path(filename).name==filename and filename.endswith(".raw"), "unsafe timing slice path")
    data = (capture_dir/filename).read_bytes()
    clock = obj["clock"]
    require(len(data)==hdu["data_bytes"]==receipt["bytes"]==schema["naxis2"]*FORMAT.size
            and digest(data)==receipt["sha256"]==clock["table_sha256"],"bad timing slice size/SHA-256")
    rows = list(FORMAT.iter_unpack(data))
    require(len(rows)==clock["table_rows"] and
            [list(rows[0]),list(rows[-1])]==clock["first_and_last_int_times_rows"], "timing decode mismatch")
    ids = [r[0] for r in rows]
    require(min(ids)>0 and all(a<b for a,b in zip(ids,ids[1:])), "non-increasing integration ids")
    require([ids[0],ids[-1]]==clock["integration_id_bounds"] and
            ids[-1]-ids[0]+1-len(ids)==clock["missing_integration_id_count_within_bounds"],
            "integration number bounds differ")
    return rows, receipt


def primary_model(primary):
    ints = ("NGROUPS","NFRAMES","GROUPGAP","NRESETS")
    subset = {k:primary.get(k) for k in ("READPATT","TFRAME",*ints)}
    if (subset["READPATT"]!="NRSRAPID" or
        not all(type(subset[k]) is int for k in ints) or
        any(subset[k]<=0 for k in ("NGROUPS", "NFRAMES","NRESETS")) or subset["GROUPGAP"]<0 or
        type(subset["TFRAME"]) not in (int,float) or
        not isfinite(subset["TFRAME"]) or subset["TFRAME"]<=0):
        return {"status":"unresolved_missing_or_unsupported_primary_timing_keywords",
                "primary_keywords":subset}
    frame = subset["TFRAME"]
    groups, frames, group_gap, resets = (subset[k] for k in ints)
    science_frames = groups*frames+(groups-1)*group_gap
    total_frames = science_frames+resets
    return {"status":"registered_NRSRAPID_frame_count_model", "primary_keywords":subset,
            "science_frames":science_frames, "reset_frames":resets,
            "predicted_width_seconds":frame*science_frames, "predicted_gap_seconds":frame*resets,
            "predicted_step_seconds":frame*total_frames,
            "predicted_science_fraction":science_frames/total_frames, "predicted_reset_fraction":resets/total_frames}


def describe(values):
    med = median(values)
    return {"count":len(values),"min":min(values),"median":med,"max":max(values),"total":fsum(values),
            "median_absolute_deviation":median(abs(x-med) for x in values)}


def assess(values, predicted, tolerance):
    deviations = [abs(x-predicted) for x in values]
    hits = sum(x<=tolerance for x in deviations)
    return {"predicted":predicted,"tolerance":tolerance,"within_tolerance_count":hits,
            "outside_tolerance_count":len(values)-hits,"within_tolerance_fraction":hits/len(values),
            "passes_99pct":hits/len(values)>=PASS_FRACTION,
            "median_signed_observed_minus_predicted":median(values)-predicted,
            "observed_summary":describe(values),"absolute_deviation_summary":describe(deviations)}


def clock_cadence(rows, idx, model):
    starts, mids, ends = ([r[i] for r in rows] for i in range(idx,idx+3))
    require(all(isfinite(a) and isfinite(m) and isfinite(b) and a<m<b
                for a,m,b in zip(starts,mids,ends,strict=True)), "invalid timing coordinate bounds")
    widths = [(b-a)*S_PER_DAY for a,b in zip(starts,ends,strict=True)]
    gaps = [(b-a)*S_PER_DAY for a,b in zip(ends[:-1],starts[1:],strict=True)]
    steps = [(b-a)*S_PER_DAY for a,b in zip(starts[:-1],starts[1:],strict=True)]
    require(all(x>0 for x in steps), "non-monotonic timing starts")
    missing_and_gap = [(b[0]-a[0]-1,g) for a,b,g in zip(rows[:-1],rows[1:],gaps,strict=True)]
    no_model = model["status"]!="registered_NRSRAPID_frame_count_model"
    if no_model:
        absolute = shape = None
    else:
        absolute = {key:assess(vals, model["predicted_"+key+"_seconds"], ABS_TOL_SECONDS)
                    for key,vals in (("width",widths),("gap",gaps),("step",steps))}
        shape = {key:assess([a/b for a,b in zip(vals,steps,strict=True)],
                           model["predicted_"+key+"_fraction"], RATIO_TOL)
                 for key,vals in (("science", widths[:-1]),("reset",gaps))}
    return {"width_seconds":describe(widths),"adjacent_gap_seconds":describe(gaps),
            "adjacent_start_to_start_seconds":describe(steps),
            "absolute_model":absolute,
            "all_absolute_metrics_pass":None if no_model else all(r["passes_99pct"] for r in absolute.values()),
            "frame_ratio_model":shape,
            "both_frame_ratios_pass":None if no_model else all(r["passes_99pct"] for r in shape.values()),
            "maximum_missing_ids_between_rows":max(n for n,_ in missing_and_gap),
            "maximum_gap_seconds_at_missing_ids":max((g for n,g in missing_and_gap if n), default=None),
            "unexpected_long_gap_count":None if no_model else sum(x>2*model["predicted_gap_seconds"] for x in gaps),
            "negative_adjacent_gap_count":sum(x<0 for x in gaps)}


def windows_for(obj, model):
    inputs = obj["clock"]["forecast_windows"]
    outcomes = {}
    ready = model["status"]=="registered_NRSRAPID_frame_count_model"
    for planet, rec in sorted(inputs.items()):
        a,b = rec["window_bjd_tdb_minus_2450000_days"]
        seconds = (b-a)*S_PER_DAY
        reported = rec["coverage_fraction"]
        require(seconds>0 and isfinite(seconds) and 0<=reported<=1, "bad P-0045 window")
        expected = model["predicted_science_fraction"] if ready else None
        tolerance = COVERAGE_BASE_TOLERANCE+2*model["predicted_step_seconds"]/seconds if ready else None
        delta = reported-expected if ready else None
        outcomes[planet] = {"p0045_window_bjd_tdb_minus_2450000_days":[a,b],"window_seconds":seconds,
                            "p0045_reported_timestamp_union_fraction":reported,"expected_frame_fraction":expected,
                            "reported_minus_expected_fraction":delta,"absolute_tolerance":tolerance,
                            "passes_regular_cadence_fraction_check":abs(delta)<=tolerance if ready else None,
                            "p0045_original_95pct_and_30s_gate_pass":rec["pass_95pct_and_30s"]}
    return outcomes


def analyze(capture_dir, compact_path):
    p45 = read_pinned(compact_path,INPUT_SHA)
    manifest = read_pinned(capture_dir/"manifest.json",MANIFEST_SHA)
    require(manifest==p45["capture"] and p45["protocol"]=="P-0045" and
            p45["verified_timing_tables"]==3 and p45["science_hdu_bodies_requested"]==0 and
            not p45["lhs_1140_b_accessed"], "pinned source scope/provenance")
    receipts = [r for r in manifest["requests"] if r["kind"]=="int_times_data"]
    require(len(receipts)==len({r["mast_uri"] for r in receipts})==3,"approved timing receipt count")
    objs = p45["objects"]
    require(len(objs)==3 and {(o["programme"],o["observation"]) for o in objs}==FILE_IDS,"frozen object identities")
    objects = []
    for obj in objs:
        rows, receipt = rows_for(obj,receipts,capture_dir)
        model = primary_model(obj["primary"])
        objects.append({"programme":obj["programme"],"observation":obj["observation"],
                        "mast_uri":obj["mast_uri"],"int_times_receipt":{"file":receipt["file"],
                        "sha256":receipt["sha256"],"bytes":receipt["bytes"],"hdu":receipt["hdu"],
                        "range_inclusive":receipt["range_inclusive"]},
                        "integrations":len(rows),"primary_frame_model":model,
                        "clock_metrics":{"utc_mjd":clock_cadence(rows,1,model),
                                         "barycentric_mjd":clock_cadence(rows,4,model)},
                        "forecast_windows":windows_for(obj,model),
                        "p0045_all_required_forecast_windows_pass":obj["clock"]["all_required_forecast_windows_pass"]})
    clocks = [x for obj in objects for x in obj["clock_metrics"].values()]
    windows = [v for obj in objects for v in obj["forecast_windows"].values()]
    require(len(windows)==5,"P-0045 five-window count")
    absolute_pass = sum(r["all_absolute_metrics_pass"] is True for r in clocks)
    ratio_pass = sum(r["both_frame_ratios_pass"] is True for r in clocks)
    window_pass = sum(r["passes_regular_cadence_fraction_check"] is True for r in windows)
    original_pass = sum(r["p0045_original_95pct_and_30s_gate_pass"] is True for r in windows)
    require(original_pass==0,"pinned P-0045 gate changed")
    summary = {"objects":len(objects),"physical_integration_rows":sum(o["integrations"] for o in objects),
               "object_clock_cases":len(clocks),"absolute_cases_passing":absolute_pass,
               "ratio_cases_passing":ratio_pass,"forecast_windows":len(windows),
               "model_fraction_windows_passing":window_pass,"p0045_original_windows_passing":original_pass}
    if ratio_pass==len(clocks) and window_pass==len(windows) and absolute_pass<len(clocks):
        status = "frame_fraction_matches_absolute_scale_unexplained"
    elif absolute_pass==ratio_pass==len(clocks) and window_pass==len(windows):
        status = "registered_absolute_and_fraction_model_supported"
    else:
        status = "not_all_registered_diagnostics_pass"
    return {"protocol":"P-0047","protocol_freeze_git":"177bc32","status":status,"exploratory_follow_on":True,
            "inputs_sha256":{"p0045_compact_result":INPUT_SHA,"p0045_original_capture_manifest":MANIFEST_SHA},
            "runtime":{"python":sys.version.split()[0],"clock_duration_units":"SI seconds from MJD differences",
                       "time_body_row_layout":FORMAT.format,"bytes_per_row":FORMAT.size},
            "thresholds":{"absolute_tolerance_seconds":ABS_TOL_SECONDS,"shape_tolerance":RATIO_TOL,
                          "fraction_required_per_metric":PASS_FRACTION,
                          "coverage_fraction_base_tolerance":COVERAGE_BASE_TOLERANCE,
                          "window_partial_periods_allowance":2,"long_gap_reset_multiple":2},
            "summary":summary,"objects":objects,
            "scope":{"same_data_as_p0045":True,"network_requests":0,"science_hdu_bodies_opened":0,
                     "fits_headers_opened":0,"lhs1140b_accessed":False,"used_observed_cadence_to_repair_timing":False,
                     "empirical_detector_duty_cycle_verified":False,"physical_reset_cause_verified":False,
                     "actual_contacts_or_dq_coverage_verified":False,
                     "physical_scale_offset_explanation":"unresolved; no assignment to timescale correction or hardware drift",
                     "p0045_original_coverage_gate_changed":False}}


if __name__=="__main__":
    if len(sys.argv)!=4:
        raise SystemExit("usage: python -B analysis/reset_cadence_p0047.py CAPTURE_DIR P0045_JSON OUTPUT_JSON")
    result = analyze(*map(Path,sys.argv[1:3]))
    Path(sys.argv[3]).write_text(json.dumps(result,indent=2,allow_nan=False)+"\n",encoding="utf-8",newline="\n")
    print(json.dumps(result["summary"]))
