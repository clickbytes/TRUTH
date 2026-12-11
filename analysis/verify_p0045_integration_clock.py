"""Verify the compact P-0045 receipts and derived scalars from tracked files.

No ignored response slices are opened. Exact data bytes, all INT_TIMES rows,
and the original integration union require a separate raw-capture replay.
"""

from datetime import datetime
from hashlib import sha256
import json
import math
from pathlib import Path
import re
from urllib.parse import parse_qs, urlparse


ROOT = Path(__file__).resolve().parents[1]
RESULT = "results/P-0045-integration-clock.json"
P42 = "results/P-0042-transit-clock.json"
P39 = "results/P-0039-readiness.json"
PLAN = ((1331, 1), (6456, 1), (9256, 9))
TIMES = ("integration_number", "int_start_mjd_utc", "int_mid_mjd_utc", "int_end_mjd_utc",
         "int_start_bjd_tdb", "int_mid_bjd_tdb", "int_end_bjd_tdb")
RECORD, ROW, SECONDS = 2880, 52, 86400


def check(condition, reason):
    if not condition:
        raise ValueError(reason)


def close(actual, expected, tolerance=1e-9):
    return math.isclose(actual, expected, rel_tol=0.0, abs_tol=tolerance)


def input_records(result):
    pins = result["input_sha256"]
    check(set(pins) == {P42, P39}, "incorrect pinned input set")
    protocol = (ROOT / "protocols/P-0045.md").read_text(encoding="utf-8")
    docs = {}
    for path, digest in pins.items():
        raw = (ROOT / path).read_bytes()
        check(digest in protocol and sha256(raw).hexdigest() == digest, f"invalid input digest: {path}")
        docs[path] = json.loads(raw)
    return docs


def capture_records(result):
    cap = result["capture"]
    receipts = cap["requests"]
    check(cap["protocol"] == "P-0045" and cap["request_cap"] == 56 and cap["wall_cap_seconds"] == 300 and
          cap["total_bytes_cap"] == 6 * 1024**2 and cap["single_timing_transfer_cap"] == int(1.6 * 1024**2),
          "changed capture budgets")
    check(len(receipts) <= cap["request_cap"] and 0 < cap["elapsed_seconds"] <= 300 and
          cap["captured_bytes"] == sum(x["bytes"] for x in receipts) <= cap["total_bytes_cap"],
          "capture accounting exceeds request, byte, or wall cap")
    check(sum(r["elapsed_seconds"] for r in receipts) <= cap["elapsed_seconds"] + 0.0003,
          "aggregate per-call time exceeds recorded wall time")
    ordered = []
    for i, r in enumerate(receipts, 1):
        check(re.fullmatch(r"[a-f\d]{64}", r["sha256"]) is not None, "malformed receipt hash")
        check(r["file"] == f"receipt_{i:02}.raw" and r["method"] == "GET" and r["failure"] is None and
              r["body_read"] is True and r["elapsed_seconds"] > 0, "capture request malformed or failed")
        date = datetime.fromisoformat(r["utc"])
        check(date.utcoffset().total_seconds() == 0, "receipt UTC scale")
        ordered.append(date)
    check(ordered == sorted(set(ordered)), "non-monotone receipt capture clocks")
    lookup = receipts[0]
    parts = urlparse(lookup["url"])
    args = parse_qs(parts.query)
    check(lookup["kind"] == "lookup" and lookup["range_inclusive"] is None and lookup["mast_uri"] is None and
          lookup["http"] == 200 and 0 < lookup["bytes"] <= 65536 and
          lookup["bytes"] == int(lookup["response_headers"]["Content-Length"]) and
          (parts.scheme, parts.netloc, parts.path) == ("https", "mast.stsci.edu", "/api/v0.1/path_lookup/"),
          "not a bounded public path lookup")
    check(set(args) == {"uri", "use_cloud_path"} and args["use_cloud_path"] == ["True"] and
          args["uri"] == [o["mast_uri"] for o in result["objects"]], "lookup does not contain exact frozen URIs")
    return receipts[1:]


def extension_map(obj):
    total = obj["object_total"]
    check(type(total) is int and total > 0 and total % RECORD == 0, "invalid declared FITS object length")
    wanted = []
    start = 0
    for n, h in enumerate(obj["hdu_map"]):
        check(h["hdu"] == n and h["header_start"] == start and h["header_end_exclusive"] == h["data_start"] and
              h["data_start"] > start and h["data_start"] % RECORD == 0, "invalid HDU header offsets")
        dimensions = h["dimensions"]
        xtype = h["extension_type"]
        if n == 0:
            check(xtype == "PRIMARY" and not dimensions and h["pcount"] is None and h["gcount"] is None,
                  "unexpected primary data")
            length = 0
        elif xtype == "BINTABLE":
            check(len(dimensions) == 2 and h["bitpix"] == 8 and h["gcount"] == 1 and
                  type(h["pcount"]) is int and h["pcount"] >= 0, "binary table structure")
            length = math.prod(dimensions) + h["pcount"]
        elif xtype == "IMAGE":
            check(h["pcount"] == 0 and h["gcount"] == 1, "unexpected IMAGE structure")
            length = math.prod(dimensions) * abs(h["bitpix"]) // 8 if dimensions else 0
        else:
            raise ValueError("unapproved FITS HDU type")
        following = h["data_start"] + math.ceil(length / RECORD) * RECORD
        check(following <= total and h["data_bytes"] == length and h["next_header_start"] == following,
              "inconsistent FITS data extent or padding")
        wanted.extend(("header", n, a, a + RECORD - 1) for a in range(start, h["data_start"], RECORD))
        if h["extension_name"] == "INT_TIMES":
            schema = obj["int_times_schema"]
            check(n == len(obj["hdu_map"]) - 1 and xtype == "BINTABLE" and h["pcount"] == 0 and
                  dimensions == [ROW, schema["naxis2"]] and schema["naxis1"] == ROW and 0 < length <= int(1.6*1024**2) and
                  tuple(schema["fields"]) == TIMES and len(schema["units"]) == len(schema["formats"]) == 7 and
                  schema["formats"][0] in ("J", "1J") and all(t in ("D", "1D") for t in schema["formats"][1:]),
                  "unexpected timing table or walk continued after approved INT_TIMES")
            a = h["data_start"]
            wanted.append(("int_times_data", n, a, a + length - 1))
        start = following
    check(wanted and wanted[-1][0] == "int_times_data", "no INT_TIMES table at walk termination")
    return wanted


def ranges(obj, receipts):
    wanted = extension_map(obj)
    found = [r for r in receipts if r["mast_uri"] == obj["mast_uri"]]
    check([(r["kind"], r["hdu"], *r["range_inclusive"]) for r in found] == wanted,
          "receipt changed sparse plan, hit non-timing data, overlapped, or omitted bytes")
    parts = urlparse(obj["url"])
    path = parts.path.strip("/").split("/")
    check(parts.scheme == "https" and parts.netloc == "stpubdata.s3.amazonaws.com" and not parts.query and
          not parts.fragment and path[0] == "jwst" and path[-1] == obj["mast_uri"].rsplit("/", 1)[-1] and
          all(re.fullmatch(r"[A-Za-z0-9._-]+", x) and x not in {".", ".."} for x in path) and
          obj["route"] == "resolved_public_s3", "unsafe cloud object URL")
    total, etag = obj["object_total"], obj["etag"]
    check(re.fullmatch(r'"[^"\r\n]+"', etag) is not None, "weak or malformed object ETag")
    for i, r in enumerate(found):
        lo, hi = r["range_inclusive"]
        h = r["response_headers"]
        check(r["url"] == obj["url"] and r["http"] == 206 and 0 <= lo <= hi < total and
              int(h["Content-Length"]) == r["bytes"] == hi - lo + 1 and
              h["Content-Range"] == f"bytes {lo}-{hi}/{total}" and
              h.get("Content-Encoding","identity").lower() == "identity",
              "receipt violates exact 206/content-range boundary")
        check(r["etag"] == h["ETag"] == etag and r["object_total"] == total and
              (r["condition_if_match"], r["object_total_pinned"]) == ((etag, total) if i else (None, None)),
              "object changed or ETag was not used as a precondition")
    check(all(a["range_inclusive"][1] < b["range_inclusive"][0] for a, b in zip(found, found[1:])),
          "overlapping approved response ranges")
    expected_audit = {"accepted_header_ranges": len(found) - 1, "accepted_timing_data_ranges": 1,
                      "approved_nonoverlapping_bytes": sum(r["bytes"] for r in found),
                      "non_timing_data_range_count": 0}
    check(obj["range_audit"] == expected_audit and obj["clock"]["table_sha256"] == found[-1]["sha256"],
          "compact range audit or timing digest mismatch")
    return found


def window_checks(visit, obj, first, last):
    program = obj["programme"]
    result = obj["clock"]
    found = result["forecast_windows"]
    required = {"e"} if program == 1331 else {"b", "e"}
    check(set(found) == required, "incorrect fixed event set")
    if program == 1331:
        check(not visit["forecast_neighborhood"]["b"]["overlap_candidates"], "reference b event unexpectedly in scope")
    basis = visit["sensitivity_by_padding_minutes"]["60"]
    bounds = first[4] - 49999.5, last[6] - 49999.5
    passes = []
    for planet, window in found.items():
        candidates = [ev for ev in visit["forecast_neighborhood"][planet]["overlap_candidates"]
                      if ev["by_padding_minutes"]["60"]["support"] == "full"]
        if program != 1331:
            check(basis["status"] == "two_forecast_windows_supported", "invalid joint selection")
            candidates = [ev for ev in candidates if ev["epoch"] == basis["selected_epoch"][planet]]
        check(len(candidates) == 1, "ambiguous protocol event")
        ev = candidates[0]
        center = ev["center_bjd_tdb_minus_2450000_days"]
        pad = ev["quoted_sd_days"] * 3 + 1/24
        lo, hi = window["window_bjd_tdb_minus_2450000_days"]
        check(window["epoch"] == ev["epoch"] and window["padding_minutes"] == 60 and
              window["quoted_sd_days"] == ev["quoted_sd_days"] and
              window["center_bjd_tdb_minus_2450000_days"] == center and
              close(lo, center-pad) and close(hi, center+pad), "forecast event coordinates/units/padding")
        ratio, duration = window["coverage_fraction"], window["covered_seconds"]
        span = (hi - lo) * SECONDS
        maximum = max(0, min(hi, bounds[1]) - max(lo, bounds[0])) * SECONDS
        check(0 <= ratio <= 1 and 0 <= duration <= maximum + 1e-6 and close(ratio, duration/span, 1e-12),
              "coverage scalar cannot follow from reported supported duration")
        edge = window["edge_no_support_seconds"]
        gap = window["largest_interior_gap_seconds"]
        check(len(edge) == 2 and all(x >= 0 for x in edge) and 0 <= gap <= result["largest_inter_integration_gap_seconds"] + 1e-6 and
              1 <= window["support_runs"] <= result["integrations_union_runs"] and
              duration + gap + sum(edge) <= span + 1e-6, "window support/gap accounting")
        gate = ratio >= 0.95 and gap <= 30
        check(window["pass_95pct_and_30s"] is gate, "incorrect registered forecast gate")
        passes.append(gate)
    check(result["all_required_forecast_windows_pass"] is all(passes), "inconsistent object-window gate")
    return passes


def clock_checks(visit, obj):
    c, h, s = obj["clock"], obj["primary"], obj["int_times_schema"]
    n = c["table_rows"]
    check(obj["status"] == "timing_table_verified_only" and obj["failure"] is None and
          h["TELESCOP"] == "JWST" and h["INSTRUME"] == "NIRSPEC" and int(h["PROGRAM"]) == obj["programme"] and
          int(h["OBSERVTN"]) == obj["observation"] and h["CAL_VER"] == "3.0.0",
          "object timing status or primary identity")
    check(s["naxis2"] == h["NINTS"] == c["primary_nints"] == n and c["nints_equals_table_rows"] is True and
          c["integration_id_bounds"] == [1, n] and c["missing_integration_id_count_within_bounds"] == 0 and
          c["missing_integration_id_ranges_within_bounds"] == [] and
          n in {v for exp in visit["native_exposures"] for v in exp["native_nints_values"]},
          "inconsistent complete integration row accounting")
    first, last = c["first_and_last_int_times_rows"]
    dmin, dmax = c["barycentric_minus_utc_seconds_bounds"]
    check(first[0] == 1 and last[0] == n and len(first) == len(last) == 7 and -700 <= dmin <= dmax <= 700 and
          all(math.isfinite(x) for x in first + last) and
          first[1] < first[2] < first[3] < last[1] < last[2] < last[3] and
          first[4] < first[5] < first[6] < last[4] < last[5] < last[6] and
          c["barycentric_mjd_minus_days_for_forecast_scale"] == 49999.5,
          "wrong endpoint clocks/units or reported table bounds")
    check(all(dmin - 1e-8 <= (row[i+3] - row[i])*SECONDS <= dmax + 1e-8
              for row in (first,last) for i in (1,2,3)), "endpoint barycentric corrections outside recorded range")
    outer_span = (last[6] - first[4]) * SECONDS
    support = c["integrations_union_support_seconds"]
    check(close(c["integrations_outer_span_seconds"], outer_span, 1e-6) and
          0 < support <= outer_span + 1e-6 and 1 <= c["integrations_union_runs"] <= n and
          0 <= c["largest_inter_integration_gap_seconds"] <= outer_span - support + 1e-6,
          "clock outer span or total support/gap inconsistency")
    diag = c["descriptive_barycentric_cadence_seconds"]
    check(0 < diag["median_timestamp_interval"] < diag["median_midpoint_step"] and
          0 < diag["median_signed_end_to_next_start"] <= c["largest_inter_integration_gap_seconds"] and
          (h["READPATT"], h["NGROUPS"], h["NFRAMES"], h["NRESETS"]) == ("NRSRAPID", 5, 1, 1),
          "descriptive cadence or readout metadata")
    p42_b = visit["bjd_tdb_minus_2450000_span_union_days"]
    p42_u = [k for ex in visit["native_exposures"] for k in ex["clock_keyword_tuples"]]
    ex = {
        "p0042_first_last_barycentric_differences_seconds": (
            (first[4]-49999.5-p42_b[0][0])*SECONDS, (last[6]-49999.5-p42_b[-1][1])*SECONDS),
        "p0042_first_last_utc_differences_seconds": (
            (first[1]-min(k["expstart"] for k in p42_u))*SECONDS, (last[3]-max(k["expend"] for k in p42_u))*SECONDS),
    }
    check(all(len(c[k]) == 2 and all(close(a, b, 1e-8) for a,b in zip(w, c[k])) for k,w in ex.items()) and
          c["p0042_metadata_bound_discrepancy_above_60s"] is any(abs(x)>60 for w in ex.values() for x in w),
          "inconsistent pinned catalogue-bound discrepancy")
    return window_checks(visit, obj, first, last)


def verify(result, docs):
    check(result["protocol"] == "P-0045" and result["protocol_freeze_git"] == "d512196" and
          result["verified_timing_tables"] == 3 and result["lookup_failure"] is None and
          result["science_hdu_bodies_requested"] == 0 and result["lhs_1140_b_accessed"] is False and
          result["empirical_superiority"] == "not tested", "scope/outcome was promoted or changed")
    objs = result["objects"]
    check([(o["programme"],o["observation"]) for o in objs] == list(PLAN), "fixed object subset changed")
    receipts = capture_records(result)
    check(result["synthetic_sparse_and_union_fixture"]["passed"] is True and
          result["synthetic_sparse_and_union_fixture"]["known_coverage_fraction"] == 0.96 and
          result["synthetic_sparse_and_union_fixture"]["known_largest_interior_gap_seconds"] == 4.0,
          "missing analytic synthetic fixture result")
    read_order, reasons = [], []
    for obj in objs:
        program, observation = obj["programme"], obj["observation"]
        check(obj["mast_uri"] ==
              f"mast:JWST/product/jw{program:05}-o{observation:03}_t001_nirspec_clear-prism-s1600a1-sub512_x1dints.fits",
              "MAST URI differs from preregistered product")
        read_order.extend(ranges(obj, receipts))
        visits = [v for v in docs[P42]["visits"] if (v["programme"],v["observation"]) == (program,observation)]
        check(len(visits) == 1 and visits[0]["clock_mode"] == "native_barycentric_metadata", "missing pinned P-0042 visit")
        reasons += clock_checks(visits[0], obj)
        r = docs[P39]["products_verified_metadata_only"].get(str(program), {})
        exact_p39 = r.get("dataURI") == obj["mast_uri"]
        check(("p0039_source_record" in obj) is exact_p39, "missing or extraneous pinned product cross-reference")
        if exact_p39:
            link = obj["p0039_source_record"]
            check(r["dataURI"] == obj["mast_uri"] and
                  link["catalogue_filename_receipt_size"] == r["size"] and link["catalogue_cal_ver"] == r["prvversion"] and
                  link["object_size_matches"] is (obj["object_total"] == r["size"]) and
                  link["cal_ver_matches"] is (obj["primary"]["CAL_VER"] == r["prvversion"]),
                  "catalogue-vs-read object/version discrepancy not faithfully reported")
    check(read_order == receipts and len(receipts) == 30, "unexpected or unordered receipt")
    check(len(reasons) == 5 and not any(reasons), "not all five frozen windows failed")


def main():
    result = json.loads((ROOT / RESULT).read_bytes())
    verify(result, input_records(result))
    print("PASS compact P-0045: three pinned sparse tables, no spectral ranges, five failed window gates. "
          "No raw response bytes were read by this check.")


if __name__ == "__main__":
    main()
