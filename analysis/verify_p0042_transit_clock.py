"""Independent Decimal audit of a published P-0042 timing result (no raw captures)."""
from collections import Counter
import copy
from decimal import Decimal as D
import hashlib
import json
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[1]
RESULT = Path("results/P-0042-transit-clock.json")
PIN = "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed"
TOLERANCE = D("0.000002")
MIN_PER_DAY, S_PER_DAY = D(1440), D(86400)
MODELED, THRESHOLDS = "two_forecast_windows_supported", (30, 60, 90)
PREFIX = "https://content.cld.iop.org/journals/2515-5172/8/10/274/revision1/"


def demand(condition, where):
    if not condition:
        raise ValueError(f"P-0042 audit failed: {where}")


def close(recorded, independent, where):
    demand(abs(D(recorded) - independent) < TOLERANCE, where)


def read(path):
    return json.loads(path.read_bytes(), parse_float=D)


def audit_capture(result):
    c = result["capture"]
    receipts = c["requests"]
    demand(c["protocol"] == "P-0042" and c["retrieved_science_payloads"] == 0
           and len(receipts) == 4 and not c["skipped"] and c["elapsed_seconds"] < 120, "acquisition")
    publisher, *mast = sorted(receipts, key=lambda r: r["request"] is not None)
    demand(
        publisher["url"] == PREFIX + "rnaasad8b46f1.tar.gz" and publisher["bytes"] == 147557
        and publisher["headers"]["ETag"].strip('"') == "ce8d3a1229d75c5c60b527d304364850"
        and publisher["sha256"] == "fea83ea6e6ead90a449468978203fc8c87155c946d585bd8f68dec39b7f656d9",
        "publisher asset receipt",
    )
    columns = ("program observtn visit filename cal_ver expstart expend timesys nints effexptm duration "
               "detector subarray readpatt filter grating exp_type bartdelt bstrtime bmidtime bendtime")
    programs = set()
    for r in mast:
        q = r["request"]
        selector = q["params"]["filters"]
        demand(r["url"] == "https://mast.stsci.edu/api/v0/invoke" and
               q["service"] == "Mast.Jwst.Filtered.Nirspec" and
               len(selector) == 1 and selector[0]["paramName"] == "program" and
               q["params"]["columns"] == columns.replace(" ", ",") and r["api_status"] == "COMPLETE",
               "archive query")
        programs.update(selector[0]["values"])
    demand(programs == {"1331", "6456", "9256"}
           and all(0 < r["bytes"] < 350000 and r["http"] == 200 and r["failure"] is None
                   and re.fullmatch(r"[a-f0-9]{64}", r["sha256"]) for r in receipts)
           and sum(r["bytes"] for r in receipts) == c["captured_bytes"] <= 1.5 * 1024**2,
           "request and byte accounting")


def audit_clock(visit):
    p, o, v = (visit[k] for k in ("programme", "observation", "visit"))
    demand(visit["clock_mode"] == "native_barycentric_metadata"
           and len(visit["native_exposures"]) == 1, f"physical exposure count {p}:{o}")
    item = visit["native_exposures"][0]
    demand(item["status"] == "admitted_native_clock" and
           re.fullmatch(rf"jw{p:05d}{o:03d}{v:03d}_[a-z0-9]{{5}}_\d{{5}}", item["physical_exposure"])
           and item["product_rows"] == item["distinct_segments"]*len(item["stages"])
           and item["stages"] == ["calints","x1dints"] and
           len(item["clock_keyword_tuples"]) == 1 and
           visit["excluded_rows_by_reason"]["combined_product"] == 1,
           f"exposure deduplication {p}:{o}")
    k = item["clock_keyword_tuples"][0]
    utc0, utc1, bary0, barymid, bary1, delta = (
        D(k[s]) for s in ("expstart", "expend", "bstrtime", "bmidtime", "bendtime", "bartdelt")
    )
    start_difference = (bary0-utc0)*S_PER_DAY
    end_difference = (bary1-utc1)*S_PER_DAY
    demand(k["timesys"] == "UTC" and utc0 < utc1 and bary0 < barymid < bary1
           and abs(delta) <= 700 and abs(start_difference) <= 700 and abs(end_difference) <= 700
           and abs(start_difference-delta) <= 2, f"native clock coverage {p}:{o}")
    for key, value in {
        "start_correction_seconds": start_difference,
        "end_correction_seconds": end_difference,
        "start_minus_bartdelt_seconds": start_difference-delta,
        "span_offset_seconds": end_difference-start_difference,
        "utc_span_seconds": (utc1-utc0)*S_PER_DAY,
        "barycentric_span_seconds": (bary1-bary0)*S_PER_DAY,
    }.items():
        close(item["diagnostic"][key], value, f"clock checksum {p}:{o} {key}")
    start, end = [k + D("2400000.5") - D(2450000) for k in (bary0,bary1)]
    actual_spans = visit["bjd_tdb_minus_2450000_span_union_days"]
    demand(len(actual_spans) == 1, "single interval from single exposure")
    close(actual_spans[0][0], start, "BJD start")
    close(actual_spans[0][1], end, "BJD end")
    return start, end


def audit_forecasts(visit, forecast, start, end):
    neighborhood = visit["forecast_neighborhood"]
    demand(set(neighborhood) == {"b","e"}, "target planet count")
    for p, q in neighborhood.items():
        low, high = forecast["coverage_bjd_tdb_minus_2450000_days"][p]
        demand(q["forecast_table_spans_near_search"] == (low <= start-1 and end+1 <= high)
               and q["forecast_table_spans_near_search"], "near-search extent")
    verify_status = {}
    for minutes in THRESHOLDS:
        key = str(minutes)
        full = {}
        totals = {}
        for planet, details in neighborhood.items():
            support = Counter()
            seen_epochs = set()
            for f in details["overlap_candidates"]:
                center, sd = (f[k] for k in ("center_bjd_tdb_minus_2450000_days", "quoted_sd_days"))
                demand(f["epoch"] not in seen_epochs and start-1 <= center <= end+1 and sd > 0,
                       "epoch uniqueness or neighborhood bounds")
                seen_epochs.add(f["epoch"])
                distance_inside_minutes = min(center-start,end-center)*MIN_PER_DAY
                radius_minutes = 3*sd*MIN_PER_DAY + minutes
                verdict = ("full" if distance_inside_minutes >= radius_minutes else
                           "partial" if distance_inside_minutes >= -radius_minutes else "none")
                stored = f["by_padding_minutes"][key]
                demand(verdict == stored["support"], "forecast containment")
                support[verdict] += 1
                if verdict == "full":
                    slack = distance_inside_minutes-radius_minutes
                    close(stored["min_edge_slack_minutes"], slack, "full event edge distance")
                    full.setdefault(planet, []).append((center, sd, f["epoch"], slack))
                else:
                    demand(stored["min_edge_slack_minutes"] is None, "partial event edge")
            n_full, n_part = support["full"], support["partial"]
            n_none = details["near_forecast_centers"]-n_full-n_part
            demand(n_none >= support["none"], "near-forecast accounting")
            totals[planet] = dict(full=n_full, partial=n_part, no_overlap=n_none)
        output = visit["sensitivity_by_padding_minutes"][key]
        demand(output["counts_by_planet"] == totals, "per-planet count")
        if any(len(x)>1 for x in full.values()):
            status = "unresolved_ambiguous_full_forecasts"
        elif not full.get("b") or not full.get("e"):
            status = "not_both_full_forecast_windows"
        else:
            order = sorted(full.keys(), key=lambda p: full[p][0][0])
            first, second = [full[p][0] for p in order]
            separation = second[0]-first[0]
            total_sigma = 3*(first[1]+second[1])
            upper_lag_hours = (separation+total_sigma)*24
            no_overlap = (separation-total_sigma)*MIN_PER_DAY >= 2*minutes
            status = MODELED if no_overlap and upper_lag_hours <= 8 else "both_full_but_lag_or_overlap_gate_failed"
            demand(output["forecast_order"] == "".join(order)
                   and output["nonoverlapping_padded_windows"] == no_overlap
                   and output["selected_epoch"] == {p: full[p][0][2] for p in order}, "pair identity or overlap")
            close(output["nominal_center_lag_hours"], separation*24, "nominal lag")
            close(output["upper_lag_hours"], upper_lag_hours, "upper lag")
            close(output["pair_min_edge_slack_minutes"], min(first[3],second[3]), "pair edge distance")
        demand(output["status"] == status, "per-visit gate")
        verify_status[key] = status
    return verify_status


def audit(root, result, baseline):
    demand(root == "P-0042" and result["status"] == "timing_only_preflight" and
           result["science_products_retrieved"] == 0 and not result["lhs1140b_accessed"], "evidence boundary")
    demand(result["p0039_source"] == "results/P-0039-readiness.json" and result["p0039_sha256"] == PIN,
           "pinned readiness manifest")
    conversion = result["clock_conversion"]
    demand(conversion["subtract_days_from_barycentric_mjd"] == D("49999.5") and
           conversion["allowed_start_residual_seconds"] == 2 and
           not conversion["uses_apt_scheduled_times"] and
           not conversion["uses_utc_missing_barycentric_sensitivity"], "clock scaling")
    decision = result["decision_rule"]
    demand(decision["quoted_sd_multiple"] == 3 and decision["nominal_sensitivity_padding_minutes"] == list(THRESHOLDS)
           and decision["primary_padding_minutes"] == 60 and decision["maximum_upper_lag_hours"] == 8,
           "frozen rule")
    audit_capture(result)
    forecast = result["forecast_source"]
    demand(forecast["status"] == "admitted_article_and_table_timing_semantics" and
           forecast["selected_columns_one_based"] == {
               "planet":[1,3], "epoch":[5,10], "tfore_days":[12,25], "e_tfore_days":[54,63]
           } and not forecast["tdb_written_in_table_note"], "forecast provenance and schema")
    expected = {(r.get("programme",1331),r["observation"],r["visit"])
                for r in baseline["reference_status"] + baseline["joint_status"] if r["status"]=="Archived"}
    seen = set()
    counts = {}
    verdicts = {}
    for visit in result["visits"]:
        key = tuple(visit[k] for k in ("programme", "observation", "visit"))
        demand(key in expected and key not in seen, "cohort uniqueness")
        seen.add(key)
        statuses = audit_forecasts(visit,forecast,*audit_clock(visit))
        verdicts[key[:2]] = statuses["60"]
        bins = counts.setdefault(str(key[0]), {str(n): Counter() for n in THRESHOLDS})
        for case, status in statuses.items():
            bins[case][status] += 1
    demand(seen == expected and counts == result["status_counts_by_program_and_padding"], "cohort accounting")
    cost_only_ids = {(r["programme"],r["joint_observation"]) for r in baseline["cost"]["all_charge_screen_rows"]
                     if r["apt_charge_within_10pct"]}
    both = sum(verdicts[key]==MODELED for key in cost_only_ids)
    return counts, len(cost_only_ids), both


def run(path):
    baseline_file = ROOT / "results/P-0039-readiness.json"
    demand(hashlib.sha256(baseline_file.read_bytes()).hexdigest() == PIN, "source file bytes")
    baseline, result = read(baseline_file), read(path)
    counts, matched, passed = audit(result["protocol"], result, baseline)
    wrong = copy.deepcopy(result)
    wrong["clock_conversion"]["subtract_days_from_barycentric_mjd"] = D("50000")
    fake = copy.deepcopy(result)
    fake["visits"][0]["sensitivity_by_padding_minutes"]["60"]["status"] = MODELED
    for mutation in (wrong, fake):
        try:
            audit(mutation["protocol"], mutation, baseline)
        except ValueError:
            pass
        else:
            raise ValueError("P-0042 verifier accepted a known-invalid mutation")
    qualified = [counts[str(p)]["60"][MODELED] for p in (1331,6456,9256)]
    print(f"PASS: independent Decimal reconstruction and negative tests; 18 native exposures; "
          f"primary counts 1331/6456/9256 = {qualified}; P-0039 cost-only intersection {passed}/{matched}. "
          "Receipt metadata checked; raw captures not read.")


if __name__ == "__main__":
    if len(sys.argv) > 2:
        raise SystemExit("usage: python -B analysis/verify_p0042_transit_clock.py [RESULT_JSON]")
    run(Path(sys.argv[1]) if len(sys.argv) == 2 else ROOT / RESULT)
