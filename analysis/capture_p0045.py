"""P-0045 strict, sparse HTTP transport and integration-clock analysis."""

import argparse
import datetime as dt
import hashlib
import json
import math
import re
import statistics
import struct
import subprocess
import sys
import time
import urllib.error
from urllib.parse import quote, urlencode
import urllib.request
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
CAPTURE = ROOT / "runs/P-0045/capture"
RESULT = ROOT / "results/P-0045-integration-clock.json"
LOOKUP = "https://mast.stsci.edu/api/v0.1/path_lookup/"
DIRECT = "https://mast.stsci.edu/api/v0.1/Download/file?"
S3 = "https://stpubdata.s3.amazonaws.com/"
REQUEST_CAP, TOTAL_CAP, WALL_CAP = 56, 6 * 1024**2, 300
ONE_TABLE_CAP, ONE_LOOKUP_CAP = int(1.6 * 1024**2), 64 * 1024
BLOCK, CARD = 2880, 80
SHIFT = 49999.5
DAY = 86400
LAYOUT = ("integration_number", "int_start_mjd_utc", "int_mid_mjd_utc", "int_end_mjd_utc",
          "int_start_bjd_tdb", "int_mid_bjd_tdb", "int_end_bjd_tdb")
CLOCK = struct.Struct(">i6d")
PINS = {
    "results/P-0042-transit-clock.json": "958e8e63983e508a789100e33e19d115eaf2c47e14679b4895b42fc2b8abe6d9",
    "results/P-0039-readiness.json": "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed",
}
SELECTED = ((1331, 1), (6456, 1), (9256, 9))
URI = {(p, o): f"mast:JWST/product/jw{p:05}-o{o:03}_t001_nirspec_clear-prism-s1600a1-sub512_x1dints.fits"
       for p, o in SELECTED}


class Blocked(ValueError):
    """A bounded unsupported transport, FITS structure, or clock invariant."""


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def require(ok, reason):
    if not ok:
        raise Blocked(reason)


def sha(b):
    return hashlib.sha256(b).hexdigest()


def dump(path, doc):
    path.write_text(json.dumps(doc, indent=2, allow_nan=False) + "\n", encoding="utf-8", newline="\n")


def load_inputs():
    docs = []
    for path, digest in PINS.items():
        raw = (ROOT / path).read_bytes()
        require(sha(raw) == digest, f"source digest mismatch: {path}")
        docs.append(json.loads(raw))
    return docs


def lookup_url():
    return LOOKUP + "?" + urlencode({"uri": list(URI.values()), "use_cloud_path": "True"}, doseq=True)


def direct_url(uri):
    return DIRECT + urlencode({"uri": uri})


def strong(etag):
    return isinstance(etag, str) and re.fullmatch(r'"[^"\r\n]+"', etag) is not None


def cloud_path(row, uri):
    if not isinstance(row, dict) or not isinstance(row.get("path"), str):
        return None
    key = row["path"].lstrip("/")
    parts = key.split("/")
    if (len(parts) < 2 or parts[0] != "jwst" or parts[-1] != uri.rsplit("/", 1)[-1] or
            any(x in ("", ".", "..") or not re.fullmatch(r"[A-Za-z0-9._-]+", x) for x in parts)):
        return None
    return S3 + quote(key, safe="/")


def worker(receipt, filename):
    url, kind = receipt["url"], receipt["kind"]
    allowed_direct = {direct_url(uri) for uri in URI.values()}
    require((kind == "lookup" and url == lookup_url()) or
            (kind != "lookup" and (url in allowed_direct or
             cloud_path({"path": url.removeprefix(S3)}, receipt["mast_uri"]) == url)), "unregistered URL")
    require(Path(filename).resolve().parent == CAPTURE.resolve(), "unregistered output path")
    headers = {"Accept-Encoding": "identity", "User-Agent": "TRUTH-P0045-sparse-public-clock/1.0"}
    if kind != "lookup":
        lo, hi = receipt["range_inclusive"]
        require(0 <= lo <= hi and hi - lo + 1 <= ONE_TABLE_CAP, "invalid registered range")
        require(kind in ("header", "int_times_data"), "unexpected range purpose")
        if kind == "header":
            require(lo % BLOCK == 0 and hi - lo + 1 == BLOCK, "not a whole header block")
        else:
            require(lo % BLOCK == 0 and (hi - lo + 1) % CLOCK.size == 0 and
                    strong(receipt.get("condition_if_match")), "timing data request is not pinned")
        headers["Range"] = f"bytes={lo}-{hi}"
        if receipt["condition_if_match"] is not None:
            headers["If-Match"] = receipt["condition_if_match"]
    opener = urllib.request.build_opener(NoRedirect())
    state = {"http": None, "bytes": 0, "body_read": False, "failure": None}
    try:
        try:
            res = opener.open(urllib.request.Request(url, headers=headers), timeout=12)
        except urllib.error.HTTPError as error:
            res = error
        with res:
            state["http"] = res.code
            state["response_headers"] = {name: res.headers[name] for name in (
                "Date", "Content-Type", "Content-Length", "Content-Range", "Content-Encoding",
                "ETag", "Last-Modified", "Accept-Ranges",
            ) if name in res.headers}
            status_required = 200 if kind == "lookup" else 206
            require(res.code == status_required, f"HTTP_{res.code}_required_{status_required}")
            require(res.headers.get("Content-Encoding", "identity").lower() == "identity",
                    "unexpected_content_encoding")
            length = res.headers.get("Content-Length")
            if kind == "lookup":
                require(length is None or (length.isdecimal() and 0 < int(length) <= ONE_LOOKUP_CAP),
                        "lookup_content_length_outside_cap")
                n = int(length) if length is not None else ONE_LOOKUP_CAP
            else:
                etag = res.headers.get("ETag")
                require(strong(etag), "missing_or_weak_etag")
                pinned_etag = receipt["condition_if_match"]
                require(pinned_etag is None or etag == pinned_etag, "etag_changed")
                cr = re.fullmatch(r"bytes (\d+)-(\d+)/(\d+)", res.headers.get("Content-Range", ""))
                require(cr is not None, "missing_or_invalid_content_range")
                a, b, total = map(int, cr.groups())
                require((a, b) == (lo, hi) and total > hi and total % BLOCK == 0,
                        "content_range_does_not_match_exact_request_or_invalid_total")
                require(receipt["object_total_pinned"] in (None, total), "object_size_changed")
                n = hi - lo + 1
                require(length is not None and length.isdecimal() and int(length) == n,
                        "response_length_does_not_equal_exact_range")
                state.update(etag=etag, object_total=total)
            # Only execute a body read after all status/header conditions have passed.
            state["body_read"] = True
            buf = res.read(n)
            state.update(bytes=len(buf), sha256=sha(buf))
            Path(filename).write_bytes(buf)
            if kind == "lookup":
                require(len(buf) > 0 and (length is not None and len(buf) == n or
                        length is None and len(buf) < n), "incomplete_or_capped_lookup_response")
            else:
                require(len(buf) == n, "short_206_body")
    except (OSError, ValueError, urllib.error.URLError, EOFError) as exc:
        state["failure"] = str(exc) if isinstance(exc, Blocked) else type(exc).__name__
    print(json.dumps(state))


def padded(n):
    return ((n + BLOCK - 1) // BLOCK) * BLOCK


def scalar(card):
    value = card[10:]
    if value.startswith("'"):
        quoted = re.match(r"'((?:[^']|'')*)'", value)
        require(quoted is not None, "unterminated quoted FITS header keyword")
        return quoted[1].replace("''", "'").strip()
    value = value.split("/", 1)[0].strip()
    if re.fullmatch(r"[+-]?\d+", value):
        return int(value)
    if re.fullmatch(r"[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[ED][+-]?\d+)?", value, re.I):
        x = float(value.upper().replace("D", "E"))
        require(math.isfinite(x), "nonfinite numeric FITS header keyword")
        return x
    if value in ("T", "F"):
        return value == "T"
    return value


def header_at(get, start, hdunum):
    offset, cards = start, {}
    while True:
        require(offset - start < 64 * BLOCK, "FITS header block safety limit")
        data = get("header", offset, BLOCK, hdunum)
        require(len(data) == BLOCK, "short FITS header block")
        try:
            text = data.decode("ascii")
        except UnicodeDecodeError as exc:
            raise Blocked("non-ASCII FITS header block") from exc
        if offset == start:
            require(text[:8].strip() == ("SIMPLE" if hdunum == 0 else "XTENSION"), "expected FITS header start")
        for i in range(0, BLOCK, CARD):
            part = text[i:i + CARD]
            key = part[:8].strip()
            if key == "END":
                require(not text[i + CARD:].strip(), "nonblank padding after FITS END")
                return cards, offset + BLOCK
            if key and part[8:10] == "= ":
                if key in cards and (key in {"BITPIX", "NAXIS", "PCOUNT", "GCOUNT", "XTENSION", "EXTNAME",
                                             "TFIELDS", "GROUPS", "SIMPLE"} or
                                     re.fullmatch(r"(?:NAXIS|TTYPE|TFORM)\d+", key)):
                    raise Blocked(f"duplicate structural FITS card {key}")
                cards[key] = scalar(part)
        offset += BLOCK


def nat(h, field):
    value = h.get(field)
    require(type(value) is int and value >= 0, f"unusable FITS integer {field}")
    return value


def hdu_layout(h, data_start, hdunum):
    require(not h.get("GROUPS") and not h.get("ZIMAGE") and not h.get("ZTABLE"), "random_group_or_compressed_hdu")
    axes = nat(h, "NAXIS")
    require(axes <= 8, "unexpected FITS dimensionality")
    require(h.get("BITPIX") in (8, 16, 32, 64, -32, -64), "unrecognized FITS BITPIX")
    dimensions = [nat(h, f"NAXIS{i}") for i in range(1, axes + 1)]
    if hdunum == 0:
        require(h.get("SIMPLE") is True and axes == 0, "unexpected nonempty primary or invalid SIMPLE")
        size = 0
    else:
        ext, count, groups = h.get("XTENSION"), nat(h, "PCOUNT"), nat(h, "GCOUNT")
        require(groups == 1, "unexpected FITS group count")
        if ext == "BINTABLE":
            require(axes == 2 and h["BITPIX"] == 8, "unexpected binary table dimensions")
            size = dimensions[0] * dimensions[1] + count
        elif ext == "IMAGE":
            require(count == 0, "unexpected IMAGE PCOUNT")
            size = abs(h["BITPIX"]) // 8 * math.prod(dimensions) if axes else 0
        else:
            raise Blocked("unexpected extension type; no guessed offset")
    return {"extension_name": h.get("EXTNAME"), "extension_type": h.get("XTENSION", "PRIMARY"),
            "bitpix": h["BITPIX"], "dimensions": dimensions, "pcount": h.get("PCOUNT"),
            "gcount": h.get("GCOUNT"), "data_start": data_start, "data_bytes": size,
            "next_header_start": data_start + padded(size)}


def primary_fields(h, p, o):
    require(h.get("TELESCOP") == "JWST" and h.get("INSTRUME") == "NIRSPEC", "primary telescope or instrument mismatch")
    require(str(h.get("PROGRAM", "")).isdigit() and int(h["PROGRAM"]) == p, "primary programme mismatch")
    if "OBSERVTN" in h:
        require(str(h["OBSERVTN"]).isdigit() and int(h["OBSERVTN"]) == o, "primary observation mismatch")
    expect = {"FILTER": "CLEAR", "GRATING": "PRISM", "SUBARRAY": "SUB512", "EXP_TYPE": "NRS_BRIGHTOBJ"}
    for field, value in expect.items():
        if field in h:
            require(h[field] == value, f"primary {field} mismatch")
    fields = ("TELESCOP", "INSTRUME", "PROGRAM", "OBSERVTN", "VISIT", "OBS_ID",
              "CAL_VER", "CRDS_CTX", "DATAMODL", "DETECTOR", "NINTS", "INTSTART", "INTEND",
              "READPATT", "NFRAMES", "NGROUPS", "GROUPGAP", "NRESETS", "TFRAME", "TGROUP", "EFFINTTM")
    return {k: h[k] for k in (*fields, *expect) if k in h}


def clock_schema(h):
    require(h.get("EXTNAME") == "INT_TIMES" and h.get("XTENSION") == "BINTABLE" and h["BITPIX"] == 8 and
            h.get("NAXIS") == 2 and h.get("NAXIS1") == CLOCK.size and h.get("PCOUNT") == 0 and h.get("GCOUNT") == 1,
            "unexpected INT_TIMES binary table layout")
    require(h.get("TFIELDS") == len(LAYOUT), "unexpected INT_TIMES field count")
    names = [str(h.get(f"TTYPE{i}", "")).casefold() for i in range(1, len(LAYOUT) + 1)]
    tforms = [str(h.get(f"TFORM{i}", "")).upper() for i in range(1, len(LAYOUT) + 1)]
    require(tuple(names) == LAYOUT, "unexpected INT_TIMES column names or order")
    require(tforms[0] in ("J", "1J") and all(t in ("D", "1D") for t in tforms[1:]),
            "unexpected INT_TIMES scalar FITS column type")
    require(not any(re.fullmatch(r"(?:TSCAL|TZERO|TNULL|TDIM)\d+", k) for k in h),
            "INT_TIMES unexpected scaling, null sentinel, or array column")
    rows = nat(h, "NAXIS2")
    require(0 < rows * CLOCK.size <= ONE_TABLE_CAP, "timing table outside single-transfer size cap")
    return {"naxis1": CLOCK.size, "naxis2": rows, "fields": names, "formats": tforms,
            "units": [h.get(f"TUNIT{i}") for i in range(1, len(LAYOUT) + 1)]}


def walk(get, get_total, programme, obs, partial):
    start = 0
    for hdunum in range(40):
        h, data_start = header_at(get, start, hdunum)
        extent = hdu_layout(h, data_start, hdunum)
        require(extent["next_header_start"] <= get_total(), "HDU extent beyond validated FITS object size")
        extent.update(hdu=hdunum, header_start=start, header_end_exclusive=data_start)
        partial["hdu_map"].append(extent)
        if hdunum == 0:
            partial["primary"] = primary_fields(h, programme, obs)
        if h.get("EXTNAME") == "INT_TIMES":
            schema = clock_schema(h)
            partial["int_times_schema"] = schema
            data = get("int_times_data", data_start, extent["data_bytes"], hdunum)
            return data
        start = extent["next_header_start"]
        if start == get_total():
            raise Blocked("no_INT_TIMES_extension_in_safe_HDU_walk")
    raise Blocked("HDU count safety limit")


def merge(intervals):
    union = []
    for lo, hi in intervals:
        if union and lo <= union[-1][1]:
            union[-1][1] = max(union[-1][1], hi)
        else:
            union.append([lo, hi])
    return union


def coverage(union, lo, hi):
    support = [[max(lo, a), min(hi, b)] for a, b in union if a < hi and b > lo]
    covered = math.fsum(b - a for a, b in support)
    inner_gap = max((b[0] - a[1] for a, b in zip(support, support[1:])), default=0.0) * DAY
    edges = [max(0.0, support[0][0] - lo) * DAY, max(0.0, hi - support[-1][1]) * DAY] if support else None
    ratio = covered / (hi - lo)
    return {"window_bjd_tdb_minus_2450000_days": [lo, hi], "coverage_fraction": ratio,
            "covered_seconds": covered * DAY, "support_runs": len(support),
            "largest_interior_gap_seconds": inner_gap if support else None,
            "edge_no_support_seconds": edges, "pass_95pct_and_30s": bool(support and ratio >= 0.95 and inner_gap <= 30)}


def selected_events(visit):
    require(visit["clock_mode"] == "native_barycentric_metadata", "P-0042 source clock unadmitted")
    rules = visit["sensitivity_by_padding_minutes"]["60"]
    if visit["programme"] == 1331:
        pools = visit["forecast_neighborhood"]
        check = [i for i in pools["e"]["overlap_candidates"] if i["by_padding_minutes"]["60"]["support"] == "full"]
        require(len(check) == 1 and not pools["b"]["overlap_candidates"], "reference event definition differs from P-0045")
        return {"e": check[0]}
    require(rules["status"] == "two_forecast_windows_supported", "selected joint visit did not pass P-0042")
    return {p: next(x for x in visit["forecast_neighborhood"][p]["overlap_candidates"] if x["epoch"] == epoch)
            for p, epoch in rules["selected_epoch"].items()}


def analyze(data, visit, schema, primary):
    rows = list(CLOCK.iter_unpack(data))
    require(rows and len(rows) == schema["naxis2"], "inconsistent INT_TIMES row count")
    prev, missing, corrections = None, [], []
    for row in rows:
        k, a, m, b, aa, mm, bb = row
        require(k > 0 and all(math.isfinite(x) for x in row[1:]) and 50_000 < a < m < b < 80_000 and
                50_000 < aa < mm < bb < 80_000, "invalid or wrongly scaled integration clock row")
        if prev is not None:
            require(k > prev[0] and all(x > y for x, y in zip(row[1:], prev[1:])),
                    "nonmonotone/duplicate integration ID or clocks")
            if k > prev[0] + 1:
                missing.append([prev[0] + 1, k - 1])
        corrections.extend((x - y) * DAY for x, y in ((aa, a), (mm, m), (bb, b)))
        prev = row
    require(max(map(abs, corrections)) <= 700, "unsupported barycentric-MJD correction")
    intervals = [(r[4] - SHIFT, r[6] - SHIFT) for r in rows]
    union = merge(intervals)
    windows = {}
    for planet, event in selected_events(visit).items():
        center = event["center_bjd_tdb_minus_2450000_days"]
        radius = 3 * event["quoted_sd_days"] + 60 / 1440
        windows[planet] = dict(epoch=event["epoch"], center_bjd_tdb_minus_2450000_days=center,
                               quoted_sd_days=event["quoted_sd_days"], padding_minutes=60,
                               **coverage(union, center - radius, center + radius))
    ref = visit["bjd_tdb_minus_2450000_span_union_days"]
    ref_utc = [t for e in visit["native_exposures"] for t in e["clock_keyword_tuples"]]
    bary_err = [(union[0][0] - ref[0][0]) * DAY, (union[-1][1] - ref[-1][1]) * DAY]
    utc_err = [(rows[0][1] - min(t["expstart"] for t in ref_utc)) * DAY,
               (rows[-1][3] - max(t["expend"] for t in ref_utc)) * DAY]
    return {"table_rows": len(rows), "table_sha256": sha(data), "integration_id_bounds": [rows[0][0], rows[-1][0]],
            "missing_integration_id_ranges_within_bounds": missing,
            "missing_integration_id_count_within_bounds": sum(b - a + 1 for a, b in missing),
            "primary_nints": primary.get("NINTS"), "nints_equals_table_rows": primary.get("NINTS") == len(rows) if "NINTS" in primary else None,
            "first_and_last_int_times_rows": [rows[0], rows[-1]],
            "barycentric_minus_utc_seconds_bounds": [min(corrections), max(corrections)],
            "barycentric_mjd_minus_days_for_forecast_scale": SHIFT,
            "descriptive_barycentric_cadence_seconds": {
                "median_timestamp_interval": statistics.median((b-a)*DAY for a, b in intervals),
                "median_midpoint_step": statistics.median((b[5]-a[5])*DAY for a, b in zip(rows, rows[1:]))
                if len(rows) > 1 else None,
                "median_signed_end_to_next_start": statistics.median((b[0]-a[1])*DAY for a,b in zip(intervals, intervals[1:]))
                if len(intervals) > 1 else None,
            },
            "integrations_union_runs": len(union), "integrations_union_support_seconds": math.fsum(b-a for a,b in union)*DAY,
            "integrations_outer_span_seconds": (union[-1][1] - union[0][0]) * DAY,
            "largest_inter_integration_gap_seconds": max((b[0] - a[1] for a,b in zip(union,union[1:])), default=0)*DAY,
            "p0042_first_last_barycentric_differences_seconds": bary_err,
            "p0042_first_last_utc_differences_seconds": utc_err,
            "p0042_metadata_bound_discrepancy_above_60s": any(abs(x) > 60 for x in bary_err + utc_err),
            "forecast_windows": windows, "all_required_forecast_windows_pass": all(w["pass_95pct_and_30s"] for w in windows.values())}


def verify_receipt(r, raw):
    require(r["failure"] is None and r["body_read"] is True, "receipt did not accept response body")
    require(len(raw) == r["bytes"] and sha(raw) == r["sha256"], "raw response digest/length mismatch")
    if r["kind"] == "lookup":
        require(r["http"] == 200 and 0 < len(raw) <= ONE_LOOKUP_CAP, "invalid lookup receipt")
        return
    lo, hi = r["range_inclusive"]
    h = r["response_headers"]
    require(r["http"] == 206 and h["Content-Range"] == f"bytes {lo}-{hi}/{r['object_total']}" and
            len(raw) == int(h["Content-Length"]) == hi - lo + 1 and
            strong(h["ETag"]) and h["ETag"] == r["etag"] and
            h.get("Content-Encoding", "identity").lower() == "identity", "invalid range receipt")
    require(r["condition_if_match"] in (None, r["etag"]) and
            r["object_total_pinned"] in (None, r["object_total"]), "range receipt object drift")


class Capture:
    def __init__(self, replay=None):
        self.started = time.monotonic()
        self.replay = replay is not None
        self.entries = [] if replay is None else replay["requests"]
        self.index = 0
        self.original = replay

    def get(self, kind, url, uri=None, hdunum=None, lo=None, size=None, etag=None, total=None):
        frozen = {"kind": kind, "url": url, "mast_uri": uri, "hdu": hdunum,
                  "range_inclusive": [lo, lo + size - 1] if lo is not None else None,
                  "condition_if_match": etag, "object_total_pinned": total}
        if self.replay:
            require(self.index < len(self.entries) and
                    all(self.entries[self.index].get(k) == v for k, v in frozen.items()),
                    "replay requests do not match frozen sparse walk")
            r = self.entries[self.index]
            self.index += 1
        else:
            remaining = WALL_CAP - (time.monotonic() - self.started) - 0.8
            need = size if size is not None else ONE_LOOKUP_CAP
            spent = sum(r["bytes"] for r in self.entries)
            require(remaining > 1 and len(self.entries) < REQUEST_CAP and spent + need <= TOTAL_CAP,
                    "frozen sparse request, byte, or aggregate wall budget")
            before = time.monotonic()
            name = f"receipt_{len(self.entries)+1:02}.raw"
            r = {**frozen, "method": "GET", "utc": dt.datetime.now(dt.timezone.utc).isoformat(),
                 "file": name, "http": None, "bytes": 0, "body_read": False, "failure": None}
            try:
                proc = subprocess.run([sys.executable, __file__, "--worker", json.dumps(frozen),
                                       str(CAPTURE / name)], check=True, text=True, capture_output=True,
                                      timeout=min(remaining, 20))
                r.update(json.loads(proc.stdout))
            except subprocess.TimeoutExpired:
                r["failure"] = "hard_request_deadline"
            except (subprocess.CalledProcessError, ValueError) as exc:
                r["failure"] = type(exc).__name__
            r["elapsed_seconds"] = round(time.monotonic() - before, 5)
            if (CAPTURE / name).is_file() and not r["bytes"]:
                raw = (CAPTURE / name).read_bytes()
                r.update(bytes=len(raw), sha256=sha(raw), body_read=bool(raw))
            self.entries.append(r)
            print(f"P-0045 #{len(self.entries)} {kind} {uri or 'registry'}: "
                  f"{r['http']} {r['bytes']} B {r['failure'] or 'accepted'}", file=sys.stderr, flush=True)
            dump(CAPTURE / "manifest.json", self.manifest())
        require(r["failure"] is None, r["failure"])
        raw = (CAPTURE / r["file"]).read_bytes()
        verify_receipt(r, raw)
        return raw, r

    def manifest(self):
        if self.replay:
            return self.original
        return {"protocol": "P-0045", "python": sys.version.split()[0], "requests": self.entries,
                "request_cap": REQUEST_CAP, "total_bytes_cap": TOTAL_CAP, "wall_cap_seconds": WALL_CAP,
                "single_timing_transfer_cap": ONE_TABLE_CAP,
                "captured_bytes": sum(r["bytes"] for r in self.entries),
                "elapsed_seconds": round(time.monotonic() - self.started, 5)}


class SingularFile:
    def __init__(self, capture, url, uri):
        self.capture, self.url, self.uri = capture, url, uri
        self.etag = self.total = None

    def get(self, kind, offset, n, hdunum):
        if self.total is not None:
            require(offset + n <= self.total, "requested range exceeds validated object length")
        body, receipt = self.capture.get(kind, self.url, self.uri, hdunum, offset, n, self.etag, self.total)
        self.etag = receipt["etag"]
        self.total = receipt["object_total"]
        return body


def validate_ranges(file_result, entries):
    """Interval audit independent of the order in which the source body arrived."""
    completed = {h["hdu"]: h for h in file_result["hdu_map"]}
    events = [r for r in entries if r["mast_uri"] == file_result["mast_uri"] and
              r["failure"] is None and r["range_inclusive"]]
    intervals = sorted((r["range_inclusive"][0], r["range_inclusive"][1], r["hdu"], r["kind"], r) for r in events)
    require(all(a[1] < b[0] for a, b in zip(intervals, intervals[1:])), "overlapping accepted FITS ranges")
    for lo, hi, hdu, kind, receipt in intervals:
        require(receipt["object_total"] == file_result.get("object_total") and
                receipt["etag"] == file_result.get("etag"), "receipt object identity differs")
        if kind == "int_times_data":
            h = completed[hdu]
            require(h["extension_name"] == "INT_TIMES" and
                    file_result.get("int_times_schema") is not None and
                    (lo, hi + 1) == (h["data_start"], h["data_start"] + h["data_bytes"]), "unapproved data range")
        elif hdu in completed:
            h = completed[hdu]
            require(h["header_start"] <= lo and hi < h["header_end_exclusive"], "approved header outside walked header extent")
        else:
            # A terminating malformed or incomplete header is admissible only at the
            # exact next block boundary inferred from the last successful HDU.
            following = max((x["next_header_start"] for x in completed.values()), default=0)
            require(lo >= following and hi - lo + 1 == BLOCK, "uncompleted header begins before expected boundary")
        for h in completed.values():
            end = h["data_start"] + h["data_bytes"]
            if h["extension_name"] != "INT_TIMES":
                require(hi < h["data_start"] or lo >= end or h["data_bytes"] == 0,
                        "accepted response intersects registered non-timing data")
    return {"accepted_header_ranges": sum(kind == "header" for _, _, _, kind, _ in intervals),
            "accepted_timing_data_ranges": sum(kind == "int_times_data" for _, _, _, kind, _ in intervals),
            "approved_nonoverlapping_bytes": sum(hi - lo + 1 for lo, hi, _, _, _ in intervals),
            "non_timing_data_range_count": 0}


def hd(header, extra_cards=0):
    payload = []
    for k, v in header:
        text = f"'{v}'" if isinstance(v, str) else ("T" if v else "F") if isinstance(v, bool) else str(v)
        payload.append(f"{k:<8}= {text}".ljust(CARD))
    payload += ["COMMENT null-control header filler".ljust(CARD)] * extra_cards
    block = ("".join(payload) + "END".ljust(CARD)).encode("ascii")
    return block.ljust(padded(len(block)), b" ")


def selftest():
    hdr = hd([("SIMPLE", True), ("BITPIX", 8), ("NAXIS", 0), ("TELESCOP", "JWST"),
              ("INSTRUME", "NIRSPEC"), ("PROGRAM", "01331"), ("OBSERVTN", "001")], 36)
    ext = [("XTENSION", "BINTABLE"), ("BITPIX", 8), ("NAXIS", 2)]
    science = hd(ext + [("NAXIS1", 2000), ("NAXIS2", 3), ("PCOUNT", 100), ("GCOUNT", 1),
                        ("EXTNAME", "EXTRACT1D")])
    times = hd(ext + [("NAXIS1", 52), ("NAXIS2", 3), ("PCOUNT", 0), ("GCOUNT", 1),
                      ("EXTNAME", "INT_TIMES"), ("TFIELDS", 7)] +
               [item for k, name in enumerate(LAYOUT, 1)
                for item in ((f"TTYPE{k}", name), (f"TFORM{k}", "1J" if k == 1 else "1D"))])
    ut = 60874.0
    bary = ut + 300 / DAY
    coords = [(0, 40), (30, 70), (74, 100)]
    raw = b"".join(CLOCK.pack(k, ut + a / DAY, ut + (a + b) / 2 / DAY, ut + b / DAY,
                              bary + a / DAY, bary + (a + b) / 2 / DAY, bary + b / DAY)
                   for k, (a, b) in enumerate(coords, 1))
    fixture = hdr + science + b"!" * 8640 + times + raw.ljust(BLOCK, b"\0")
    reads = []
    def get(kind, offset, n, number):
        require(offset + n <= 8640 or offset >= 17280, "fixture read accessed EXTRACT1D bytes")
        reads.append((kind, offset, n, number))
        return fixture[offset:offset + n]
    details = {"hdu_map": []}
    actual = walk(get, lambda: len(fixture), 1331, 1, details)
    expected = [("header", 0, 2880, 0), ("header", 2880, 2880, 0), ("header", 5760, 2880, 1),
                ("header", 17280, 2880, 2), ("int_times_data", 20160, 156, 2)]
    require(reads == expected and actual == raw, "fixture sparse offsets/bytes did not match analytic expectation")
    intervals = [(r[4] - SHIFT, r[6] - SHIFT) for r in CLOCK.iter_unpack(actual)]
    lo = bary - SHIFT
    result = coverage(merge(intervals), lo, lo + 100 / 86400)
    require(abs(result["coverage_fraction"] - 0.96) < 1e-8 and
            abs(result["largest_interior_gap_seconds"] - 4.0) < 1e-5 and
            abs(intervals[0][0] - 10874.50347222222) < 1e-8 and
            result["pass_95pct_and_30s"], "fixture analytic union/conversion mismatch")
    return {"passed": True, "known_coverage_fraction": 0.96, "known_largest_interior_gap_seconds": 4.0,
            "expected_approved_reads": expected, "non_timing_bytes_intentionally_unread": 6100}


def run(replay=False):
    fixture = selftest()
    p42, p39 = load_inputs()
    if not replay:
        CAPTURE.mkdir(parents=True, exist_ok=False)
    transport = Capture(json.loads((CAPTURE / "manifest.json").read_bytes()) if replay else None)
    lookup_error = None
    try:
        raw, _ = transport.get("lookup", lookup_url())
        lookup = json.loads(raw)
        require(isinstance(lookup, dict), "unexpected path lookup schema")
    except (Blocked, ValueError) as exc:
        lookup, lookup_error = {}, str(exc)
    visits = {(r["programme"], r["observation"]): r for r in p42["visits"]}
    objects = []
    for p, o in SELECTED:
        uri = URI[p, o]
        cloud = cloud_path(lookup.get(uri), uri)
        url = cloud if cloud else direct_url(uri)
        source = SingularFile(transport, url, uri)
        details = {"programme": p, "observation": o, "mast_uri": uri, "url": url,
                   "route": "resolved_public_s3" if cloud else "direct_MAST_if_exact_206",
                   "hdu_map": [], "status": "sparse_transport_or_schema_blocked", "failure": None}
        try:
            data = walk(source.get, lambda: source.total, p, o, details)
            details["clock"] = analyze(data, visits[p, o], details["int_times_schema"], details["primary"])
            details["status"] = "timing_table_verified_only"
        except (Blocked, KeyError, ValueError, struct.error) as error:
            details["failure"] = str(error)
        details.update(object_total=source.total, etag=source.etag)
        details["range_audit"] = validate_ranges(details, transport.entries)
        expected_metadata = p39["products_verified_metadata_only"].get(str(p))
        if expected_metadata and expected_metadata["dataURI"] == uri:
            details["p0039_source_record"] = {"catalogue_filename_receipt_size": expected_metadata["size"],
                                               "catalogue_cal_ver": expected_metadata["prvversion"],
                                               "object_size_matches": source.total == expected_metadata["size"] if source.total else None,
                                               "cal_ver_matches": details.get("primary", {}).get("CAL_VER") == expected_metadata["prvversion"]
                                               if "CAL_VER" in details.get("primary", {}) else None}
        objects.append(details)
    manifest = transport.manifest()
    if replay:
        require(transport.index == len(transport.entries), "unused replay capture receipts")
    require(len(manifest["requests"]) <= REQUEST_CAP and manifest["captured_bytes"] <= TOTAL_CAP and
            manifest["elapsed_seconds"] <= WALL_CAP, "capture exceeded a registered cap")
    if not replay:
        dump(CAPTURE / "manifest.json", manifest)
    output = {"protocol": "P-0045", "protocol_freeze_git": "d512196", "input_sha256": PINS,
              "synthetic_sparse_and_union_fixture": fixture, "lookup_failure": lookup_error,
              "capture": manifest, "objects": objects,
              "verified_timing_tables": sum(o["status"] == "timing_table_verified_only" for o in objects),
              "science_hdu_bodies_requested": 0, "lhs_1140_b_accessed": False, "empirical_superiority": "not tested",
              "status_scope": "Timestamp support only, not detector integration live-time, DQ, observed contacts or photon evidence."}
    dump(RESULT, output)
    print(json.dumps({"requests": len(manifest["requests"]), "bytes": manifest["captured_bytes"],
                      "elapsed_seconds": manifest["elapsed_seconds"],
                      "results": [(o["programme"], o["observation"], o["status"], o["failure"]) for o in objects]}))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--replay", action="store_true")
    p.add_argument("--self-test", action="store_true")
    p.add_argument("--worker", nargs=2)
    args = p.parse_args()
    if args.worker:
        receipt, file = args.worker
        worker(json.loads(receipt), file)
    elif args.self_test:
        print(json.dumps(selftest()))
    else:
        run(args.replay)


if __name__ == "__main__":
    main()
