"""Replay P-0042 from verified receipts, native clock keywords and forecast-only columns."""
from collections import Counter, defaultdict
from bisect import bisect_left, bisect_right
import hashlib
from pathlib import Path
import math
import re
import json
import sys
import tarfile

from capture_p0042 import FORECAST_ETAG, FORECAST_SIZE, CAP, WALL, ROOT, request_plan

PIN = "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed"
SOURCE = "results/P-0039-readiness.json"
MJD_OFFSET = 49999.5
DAY_SECONDS = 86400
PAD_MINUTES = (30, 60, 90)
JOIN_SECONDS = .002
BARTDELTA_MAX_SECONDS = 700
START_RESIDUAL_MAX_SECONDS = 2
LAG_MAX_HOURS = 8
EXPECTED = {
    1331: {(n, 1) for n in (1, 2, 3, 104)},
    6456: {(n, 1) for n in (1, 2, 3, 4, 5, 15)},
    9256: {(n, 1) for n in range(6, 14)},
}
EXPOSURE = re.compile(
    r"(?P<base>jw(?P<program>\d{5})(?P<obs>\d{3})(?P<visit>\d{3})_"
    r"[0-9a-z]{5}_\d{5})(?P<segment>-seg\d+)?_nrs1_(?P<stage>calints|x1dints)\.fits"
)
COMBINED = re.compile(r"jw\d{5}-o\d{3}_[0-9a-z-]+(?:_[0-9a-z-]+)*_x1dints\.fits")
CLOCK_KEYS = ("expstart", "expend", "timesys", "bartdelt", "bstrtime", "bmidtime", "bendtime")
MODE = dict(exp_type="NRS_BRIGHTOBJ", detector="NRS1", filter="CLEAR", grating="PRISM",
            subarray="SUB512", readpatt="NRSRAPID")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(body):
    return hashlib.sha256(body).hexdigest()


def number(value):
    return type(value) in (float, int) and math.isfinite(value)


def digest_receipts(capture):
    report = json.loads((capture / "manifest.json").read_bytes())
    receipts = {r["name"]: r for r in report["requests"]}
    require(report["protocol"] == "P-0042" and report["retrieved_science_payloads"] == 0,
            "wrong capture protocol or science product read")
    require(len(receipts) == len(report["requests"]) <= 4 and report["elapsed_seconds"] < WALL and
            report["captured_bytes"] == sum(x.get("bytes", 0) for x in receipts.values()) <= 1.5 * 1024**2,
            "capture budget or accounting discrepancy")
    plan = {name: (url, request) for name, url, request in request_plan()}
    require(set(receipts) | {x["name"] for x in report["skipped"]} == set(plan),
            "receipt coverage mismatch")
    good = {}
    for name, r in receipts.items():
        require((r["url"], r["request"]) == plan[name], f"unregistered request: {name}")
        if r.get("bytes") is not None:
            data = (capture / (name + ".raw")).read_bytes()
            require(len(data) == r["bytes"] <= CAP and sha(data) == r["sha256"],
                    f"receipt content mismatch: {name}")
        else:
            data = None
        if not r["failure"]:
            require(data is not None and r["http"] == 200, f"success receipt invalid: {name}")
            good[name] = data
    return report, good, receipts


def parse_forecast(data, receipt):
    # This allowlist is from the frozen publisher asset's actual machine-readable schema.
    desc = {
        "schema_member": "dbf1.txt",
        "table_time_note": "Times are in BJD - 2,450,000.",
        "article_model_coordinate": "Input timing fit explicitly BJD_TDB-2,450,000 days; forecast integration in same time coordinate, linked to Figure 1.",
        "tdb_written_in_table_note": False,
        "forecast_uncertainty": "The article propagates model covariance and inflates forecast uncertainty by 3.14; e_tfore is used as the published forecast SD without second inflation.",
        "article_inflation_written_in_table_note": False,
        "selected_columns_one_based": {"planet": [1, 3], "epoch": [5, 10],
                                        "tfore_days": [12, 25], "e_tfore_days": [54, 63]},
        "article": "https://doi.org/10.3847/2515-5172/ad8b46",
        "ignored_columns": ["tlin", "ttv"],
        "queried_planets": ["b", "e"],
    }
    if data is None:
        return desc | {"status": "forecast_capture_unavailable"}, None
    require(len(data) == FORECAST_SIZE and receipt["headers"]["ETag"].strip('"') == FORECAST_ETAG,
            "forecast asset identity mismatch")
    require(sha(data) == "fea83ea6e6ead90a449468978203fc8c87155c946d585bd8f68dec39b7f656d9",
            "publisher bytes differ from captured P-0042 asset")
    from io import BytesIO
    with tarfile.open(fileobj=BytesIO(data), mode="r:gz") as archive:
        members = archive.getmembers()
        require(len(members) == 1 and members[0].isfile() and members[0].name == "dbf1.txt"
                and members[0].size == 491071, "unexpected forecast TAR layout")
        with archive.extractfile(members[0]) as stream:
            header = [stream.readline().decode("ascii").strip() for _ in range(28)]
            require(
                "Byte-by-byte Description of file: dbf1.txt" in header
                and any(re.fullmatch(r"1-\s+3\s+F3.1\s+---\s+number\s+Planet number \(1\)", h) for h in header)
                and any(re.fullmatch(r"5-\s*10\s+F6.1\s+---\s+epoch\s+Epoch of observation", h) for h in header)
                and any(re.fullmatch(r"12-\s*25\s+F14.8\s+d\s+tfore\s+Forecast transit time \(2\)", h) for h in header)
                and any(re.fullmatch(r"54-\s*63\s+F10.8\s+d\s+e_tfore\s+Uncertainty in tfore \(2\)", h) for h in header)
                and {"1.0 = b;", "4.0 = e;", "Note (2): Times are in BJD - 2,450,000."} <= set(header),
                "forecast fixed-width schema did not match"
            )
            selected = {"b": [], "e": []}
            for raw in stream:
                # Read only the planet identifier before filtering. Never interpret other fields
                # of non-target rows, nor the linear time/residual fields of target rows.
                if not raw.strip():
                    continue
                tag = raw[:3].strip()
                if tag not in (b"1.0", b"4.0"):
                    continue
                record = raw.rstrip(b" \r\n")
                require(len(record) == 63, "unexpected fixed-width target forecast row")
                planet = "b" if tag == b"1.0" else "e"
                epoch = float(record[4:10])
                mean, sd = float(record[11:25]), float(record[53:63])
                require(all(number(x) for x in (epoch, mean, sd)) and sd > 0,
                        "bad forecast center or uncertainty")
                selected[planet].append({"epoch": epoch, "center_bjd_tdb_minus_2450000_days": mean,
                                         "quoted_sd_days": sd})
    for planet, rows in selected.items():
        rows.sort(key=lambda x: x["center_bjd_tdb_minus_2450000_days"])
        require(rows and len({r["epoch"] for r in rows}) == len(rows), f"nonunique {planet} epochs")
        require(all(a["center_bjd_tdb_minus_2450000_days"] < b["center_bjd_tdb_minus_2450000_days"]
                    for a, b in zip(rows, rows[1:])), f"nonunique {planet} times")
    return desc | {"status": "admitted_article_and_table_timing_semantics",
                   "counts_by_planet": {p: len(r) for p, r in selected.items()},
                   "coverage_bjd_tdb_minus_2450000_days": {
                       p: [r[0]["center_bjd_tdb_minus_2450000_days"],
                           r[-1]["center_bjd_tdb_minus_2450000_days"]] for p, r in selected.items()
                   }}, selected


def physical_groups(program, target, records):
    groups, excluded = defaultdict(list), Counter()
    for r in records:
        if (r["observtn"], r["visit"]) != target:
            continue
        if not all(r[k] == value for k, value in MODE.items()):
            excluded["not_registered_setup"] += 1
            continue
        name = r["filename"]
        exp = EXPOSURE.fullmatch(name)
        if exp is None:
            excluded["combined_product" if COMBINED.fullmatch(name) else "unresolved_filename"] += 1
            continue
        require((r["program"], *target) ==
                tuple(int(exp[k]) for k in ("program", "obs", "visit")), f"filename identity mismatch: {name}")
        groups[exp["base"]].append((exp, r))
    exposures = []
    for expid, group in sorted(groups.items()):
        clock_tuples = sorted({tuple(r[k] for k in CLOCK_KEYS) for _, r in group}, key=repr)
        tuple_rows = [dict(zip(CLOCK_KEYS, fields, strict=True)) for fields in clock_tuples]
        item = {"physical_exposure": expid, "product_rows": len(group),
                "stages": sorted({e["stage"] for e, _ in group}),
                "distinct_segments": len({e["segment"] for e, _ in group}),
                "calibration_versions": sorted({r["cal_ver"] for _, r in group if r["cal_ver"] is not None}),
                "native_nints_values": sorted({r["nints"] for _, r in group}, key=repr),
                "clock_keyword_tuples": tuple_rows}
        if len(clock_tuples) != 1:
            exposures.append(item | {"status": "inconsistent_native_clock_keywords"})
            continue
        u0, u1, utc, bart, b0, bm, b1 = clock_tuples[0]
        if utc != "UTC" or not all(number(v) for v in (u0, u1, bart, b0, bm, b1)):
            exposures.append(item | {"status": "missing_or_non_utc_native_clock_keywords"})
            continue
        delta0, delta1 = (b0-u0)*DAY_SECONDS, (b1-u1)*DAY_SECONDS
        delta_resid = delta0 - bart
        checks_pass = (u0 < u1 and b0 < bm < b1 and
                       abs(bart) <= BARTDELTA_MAX_SECONDS and
                       abs(delta0) <= BARTDELTA_MAX_SECONDS and abs(delta1) <= BARTDELTA_MAX_SECONDS and
                       abs(delta_resid) <= START_RESIDUAL_MAX_SECONDS)
        exposures.append(item | {
            "status": "admitted_native_clock" if checks_pass else "native_clock_diagnostic_failed",
            "diagnostic": {"start_correction_seconds": delta0, "end_correction_seconds": delta1,
                           "start_minus_bartdelt_seconds": delta_resid,
                           "span_offset_seconds": delta1-delta0,
                           "utc_span_seconds": (u1-u0)*DAY_SECONDS,
                           "barycentric_span_seconds": (b1-b0)*DAY_SECONDS},
        })
    return exposures, dict(sorted(excluded.items()))


def interval_union(intervals):
    spans = []
    for start, end in sorted(intervals):
        if not spans or (start - spans[-1][1]) * DAY_SECONDS > JOIN_SECONDS:
            spans.append([start, end])
        else:
            spans[-1][1] = max(spans[-1][1], end)
    return spans


def edges(mean, sd, padding):
    width = 3*sd + padding/1440
    return [mean-width, mean+width]


def score_event(event, spans, padding):
    mean, sd = event["center_bjd_tdb_minus_2450000_days"], event["quoted_sd_days"]
    a, b = edges(mean, sd, padding)
    containing = [min(a-left, right-b)*1440 for left, right in spans if left <= a and b <= right]
    if containing:
        return {"support": "full", "min_edge_slack_minutes": max(containing)}
    if any(max(a,left) <= min(b,right) for left,right in spans):
        return {"support": "partial", "min_edge_slack_minutes": None}
    return {"support": "none", "min_edge_slack_minutes": None}


def score_windows(forecasts, spans):
    by_planet = {}
    for p, rows in forecasts.items():
        coords = [r["center_bjd_tdb_minus_2450000_days"] for r in rows]
        lo, hi = spans[0][0]-1, spans[-1][-1]+1
        table_supports_near_search = (coords[0] <= lo and coords[-1] >= hi)
        near = rows[bisect_left(coords, lo):bisect_right(coords, hi)]
        scored = [q | {"by_padding_minutes": {str(n): score_event(q, spans, n) for n in PAD_MINUTES}}
                  for q in near]
        by_planet[p] = {"forecast_table_spans_near_search": table_supports_near_search,
                        "near_forecast_centers": len(near),
                        "overlap_candidates": [x for x in scored if any(
                            r["support"] != "none" for r in x["by_padding_minutes"].values())]}
    sensitivity = {}
    for padding in PAD_MINUTES:
        key = str(padding)
        selected = {
            p: [r for r in row["overlap_candidates"] if r["by_padding_minutes"][key]["support"] == "full"]
            for p, row in by_planet.items()
        }
        counts = {p: {"full": len(selected[p]), "partial": sum(
            r["by_padding_minutes"][key]["support"] == "partial" for r in row["overlap_candidates"]),
            "no_overlap": row["near_forecast_centers"]}
            for p,row in by_planet.items()}
        for count in counts.values():
            count["no_overlap"] -= count["full"] + count["partial"]
        base = {"counts_by_planet": counts}
        if not all(row["forecast_table_spans_near_search"] for row in by_planet.values()):
            sensitivity[key] = base | {"status": "unresolved_forecast_table_coverage"}
        elif not all(len(planet) == 1 for planet in selected.values()):
            status = ("unresolved_ambiguous_full_forecasts" if any(len(x)>1 for x in selected.values())
                      else "not_both_full_forecast_windows")
            sensitivity[key] = base | {"status": status}
        else:
            a,b = sorted(((r[0]["center_bjd_tdb_minus_2450000_days"], r[0]["quoted_sd_days"], p)
                          for p,r in selected.items()))
            lag = (b[0]-a[0])*24
            worst = lag + 3*(a[1]+b[1])*24
            separate = edges(a[0], a[1], padding)[1] <= edges(b[0], b[1], padding)[0]
            status = ("two_forecast_windows_supported" if separate and worst <= LAG_MAX_HOURS
                      else "both_full_but_lag_or_overlap_gate_failed")
            sensitivity[key] = base | {"status": status, "forecast_order": a[2]+b[2],
                                       "nominal_center_lag_hours": lag, "upper_lag_hours": worst,
                                       "nonoverlapping_padded_windows": separate,
                                       "selected_epoch": {p: r[0]["epoch"] for p,r in selected.items()},
                                       "pair_min_edge_slack_minutes": min(
                                           row[0]["by_padding_minutes"][key]["min_edge_slack_minutes"]
                                           for row in selected.values())}
    return by_planet, sensitivity


def analyze(capture):
    pinned = (ROOT / SOURCE).read_bytes()
    require(sha(pinned) == PIN, "P-0039 SHA-256 mismatch")
    prior = json.loads(pinned)
    archived = defaultdict(set)
    for r in prior["reference_status"] + prior["joint_status"]:
        if r["status"] == "Archived":
            archived[r.get("programme", 1331)].add((r["observation"], r["visit"]))
    require(archived == EXPECTED, "unexpected archived visit roster")
    manifest, good, receipts = digest_receipts(capture)
    forecast_desc, forecasts = parse_forecast(
        good.get("publisher_figure1"), receipts.get("publisher_figure1", {}))
    output = []
    status_counts_by_program = {}
    structure = {}
    for program, allowed in sorted(archived.items()):
        name = "nirspec"+str(program)
        if name in good:
            archive = json.loads(good[name])
            data = archive["data"]
            require(archive["status"] == "COMPLETE" and len(data) == receipts[name]["api_row_count"]
                    and all(r["program"] == program for r in data), "programme receipt result mismatch")
        else:
            data = []
        structure[str(program)] = {"archive_rows": len(data), "registered_archived_visits": len(allowed),
                                   "archive_status": "captured" if name in good else "unavailable"}
        counts = {str(n): Counter() for n in PAD_MINUTES}
        for target in sorted(allowed):
            exposure, excluded = physical_groups(program, target, data)
            entry = {"programme": program, "observation": target[0], "visit": target[1],
                     "native_exposures": exposure, "excluded_rows_by_reason": excluded}
            can_score = bool(exposure) and not excluded.get("unresolved_filename") and all(
                r["status"] == "admitted_native_clock" for r in exposure)
            if can_score:
                intervals = [[r["clock_keyword_tuples"][0][k] - MJD_OFFSET for k in ("bstrtime", "bendtime")]
                             for r in exposure]
                spans = interval_union(intervals)
                entry |= {"clock_mode": "native_barycentric_metadata",
                          "bjd_tdb_minus_2450000_span_union_days": spans}
            else:
                entry["clock_mode"] = "unresolved_native_clock"
            if can_score and forecasts:
                entry["forecast_neighborhood"], entry["sensitivity_by_padding_minutes"] = score_windows(forecasts, spans)
            else:
                cause = "unresolved_forecast" if can_score else "unresolved_native_clock"
                entry["sensitivity_by_padding_minutes"] = {str(n): {"status": cause} for n in PAD_MINUTES}
            for n in PAD_MINUTES:
                case = str(n)
                counts[case][entry["sensitivity_by_padding_minutes"][case]["status"]] += 1
            output.append(entry)
        status_counts_by_program[program] = {case: dict(sorted(c.items())) for case,c in counts.items()}
    return {"protocol": "P-0042", "protocol_freeze_git": "336450f", "status": "timing_only_preflight",
            "p0039_source": SOURCE, "p0039_sha256": PIN, "capture": manifest,
            "native_cohort_by_program": structure, "forecast_source": forecast_desc,
            "clock_conversion": {"description": "BSTRTIME/BENDTIME are native barycentric corrected MJD per STScI.",
                                 "subtract_days_from_barycentric_mjd": MJD_OFFSET,
                                 "time_keyword_definition": "https://mast.stsci.edu/api/v0/_jwst_inst_keywd.html",
                                 "clock_time_system_definition": "https://jwst-docs.stsci.edu/jwst-observatory-characteristics/jwst-time-keeping-accuracy-and-precision",
                                 "allowed_start_residual_seconds": START_RESIDUAL_MAX_SECONDS,
                                 "allowed_abs_barycentric_correction_seconds": BARTDELTA_MAX_SECONDS,
                                 "maximum_union_gap_seconds": JOIN_SECONDS,
                                 "uses_apt_scheduled_times": False,
                                 "uses_utc_missing_barycentric_sensitivity": False},
            "decision_rule": {"quoted_sd_multiple": 3, "nominal_sensitivity_padding_minutes": PAD_MINUTES,
                              "primary_padding_minutes": 60, "maximum_upper_lag_hours": LAG_MAX_HOURS,
                              "near_search_days_on_either_side": 1},
            "status_counts_by_program_and_padding": status_counts_by_program,
            "visits": output,
            "remaining_unverified": ["measured event identity and actual transit contact times",
                                     "per-integration barycentric data quality, finite sampling and live coverage masks",
                                     "cost/sensitivity equivalence or advantage of stellar proxy"],
            "science_products_retrieved": 0, "lhs1140b_accessed": False}


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("usage: python -B analysis/transit_clock_p0042.py CAPTURE_DIR OUTPUT_JSON")
    result = analyze(Path(sys.argv[1]))
    Path(sys.argv[2]).write_text(json.dumps(result, indent=2, allow_nan=False) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps(result["status_counts_by_program_and_padding"]))
