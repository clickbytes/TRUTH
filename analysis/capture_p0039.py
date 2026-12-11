"""P-0039 one-shot public metadata capture; never opens data URLs."""
import datetime as dt
import hashlib
import json
import re
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

API = "https://mast.stsci.edu/api/v0/invoke"
VISITS = "https://www.stsci.edu/jwst-program-info/visits/?download=&program=1331"
LIMIT = 340_000  # 6 * 340,000 < 2 MiB, including partial responses.
WALL = 120
ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "runs" / "P-0039" / "capture"


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def worker(url, request_json, filename):
    # No retries, redirects, cookies or authenticated request.
    opener = urllib.request.build_opener(NoRedirect())
    headers = {"User-Agent": "TRUTH-P0039-Metadata/1.0", "Accept-Encoding": "identity"}
    payload = (urllib.parse.urlencode({"request": request_json}).encode("ascii")
               if request_json != "-" else None)
    if payload is not None:
        headers["Content-Type"] = "application/x-www-form-urlencoded"
    request = urllib.request.Request(url, data=payload, headers=headers)
    try:
        try:
            response = opener.open(request, timeout=16)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            declared = response.headers.get("Content-Length")
            selected = {
                k: response.headers[k] for k in ("Date", "Content-Type", "ETag", "Last-Modified")
                if k in response.headers
            }
            if declared and int(declared) > LIMIT:
                status = {"http": response.code, "headers": selected, "failure": "declared_byte_cap"}
            else:
                body = response.read(LIMIT)
                Path(filename).write_bytes(body)
                status = {"http": response.code, "headers": selected, "bytes": len(body),
                          "sha256": hashlib.sha256(body).hexdigest(),
                          "failure": ("possible_truncation_at_byte_cap" if len(body) == LIMIT else
                                      None if response.code == 200 else "http_error")}
    except (OSError, ValueError, urllib.error.URLError) as ex:
        status = {"failure": type(ex).__name__, "detail": str(ex)}
    print(json.dumps(status))


def mast(service, columns, filters):
    return {"service": service, "format": "json", "pagesize": 1000, "page": 1,
            "removenullcolumns": False,
            "params": {"columns": columns, "filters": [
                {"paramName": field, "values": values} for field, values in filters]}}


def caom(program):
    columns = ("obsid,obs_collection,proposal_id,obs_id,target_name,instrument_name,filters,"
               "dataproduct_type,calib_level,dataRights,t_exptime,t_min,t_max,sequence_number,"
               "provenance_name,dataURL")
    return mast("Mast.Caom.Filtered", columns,
                [("obs_collection", ["JWST"]), ("proposal_id", [program])])


def nirspec(program):
    columns = ("program,observtn,visit,filename,cal_ver,expstart,expend,timesys,nints,"
               "effexptm,duration,detector,subarray,readpatt,filter,grating,exp_type")
    return mast("Mast.Jwst.Filtered.Nirspec", columns, [("program", [program])])


def pick_group(rows, program):
    prefix = f"jw{int(program):05d}-o"
    candidates = []
    for row in rows:
        obs = re.match(re.escape(prefix) + r"(\d{3})(?:_|$)", str(row.get("obs_id")))
        raw_group = str(row.get("obsid"))
        if (obs and raw_group.isdigit() and int(obs[1]) != 14
                and row.get("calib_level") == 3 and row.get("dataRights") == "PUBLIC"
                and "PRISM" in str(row.get("filters", "")).upper()):
            candidates.append((int(obs[1]), int(raw_group)))
    return min(candidates)[1] if candidates else None


def main():
    OUT.mkdir(parents=True, exist_ok=False)
    start = time.monotonic()
    report = {"protocol": "P-0039", "python": sys.version.split()[0], "requests": [],
              "max_seconds": WALL, "max_bytes_each": LIMIT}
    def capture(name, url, query=None, budget=20):
        if len(report["requests"]) >= 6:
            raise RuntimeError("request cap exceeded")
        remaining = WALL - (time.monotonic() - start) - 0.75
        if remaining <= 1:
            report.setdefault("skipped", []).append({"name": name, "reason": "overall deadline"})
            return []
        at = time.monotonic()
        entry = {"name": name, "url": url, "request": query,
                 "utc": dt.datetime.now(dt.timezone.utc).isoformat()}
        report["requests"].append(entry)
        f = OUT / (name + ".raw")
        try:
            proc = subprocess.run(
                [sys.executable, __file__, "--worker", url,
                 json.dumps(query, separators=(",", ":")) if query else "-", str(f)],
                check=True, capture_output=True, text=True, timeout=min(budget, remaining))
            entry.update(json.loads(proc.stdout))
        except subprocess.TimeoutExpired:
            entry["failure"] = "hard_request_deadline"
        except (subprocess.CalledProcessError, ValueError) as ex:
            entry["failure"] = type(ex).__name__
        entry["elapsed_seconds"] = round(time.monotonic() - at, 4)
        if f.is_file() and entry.get("bytes") is None:
            raw = f.read_bytes()
            entry.update(bytes=len(raw), sha256=hashlib.sha256(raw).hexdigest())
        if entry.get("failure") or query is None:
            return []
        try:
            data = json.loads(f.read_bytes())
            entry["api_status"] = data.get("status")
            entry["api_row_count"] = len(data.get("data") or [])
            return data.get("data") or []
        except (ValueError, AttributeError):
            entry["failure"] = "unexpected_metadata_response"
            return []
    a = capture("caom9256", API, caom("9256"))
    capture("instrument9256", API, nirspec("9256"), 25)
    capture("visits1331", VISITS, budget=15)
    c = capture("caom1331", API, caom("1331"))
    for number, rows in (("9256", a), ("1331", c)):
        group = pick_group(rows, number)
        if group is None:
            report.setdefault("skipped", []).append({"name": f"products{number}",
                                                     "reason": "no public PRISM L3 group"})
            continue
        capture(f"products{number}", API, {"service": "Mast.Caom.Products", "format": "json",
                                           "pagesize": 1000, "page": 1, "params": {"obsid": str(group)}})
    report["elapsed_seconds"] = round(time.monotonic() - start, 4)
    report["captured_bytes"] = sum(x.get("bytes", 0) for x in report["requests"])
    report["retrieved_science_payloads"] = 0
    (OUT / "manifest.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps(report))


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1] == "--worker":
        # Internal worker may only use the registered two endpoints.
        if sys.argv[2] not in {API, VISITS}:
            raise SystemExit("unregistered endpoint")
        worker(*sys.argv[2:])
    else:
        main()
