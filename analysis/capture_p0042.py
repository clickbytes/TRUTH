"""P-0042 bounded, one-shot public metadata capture. Never follows a product URI."""
import datetime as dt
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

API = "https://mast.stsci.edu/api/v0/invoke"
FORECAST = ("https://content.cld.iop.org/journals/2515-5172/8/10/274/"
            "revision1/rnaasad8b46f1.tar.gz")
FORECAST_ETAG = "ce8d3a1229d75c5c60b527d304364850"
FORECAST_SIZE = 147557
PROGRAMS = ("9256", "6456", "1331")
COLUMNS = ("program,observtn,visit,filename,cal_ver,expstart,expend,timesys,nints,"
           "effexptm,duration,detector,subarray,readpatt,filter,grating,exp_type,"
           "bartdelt,bstrtime,bmidtime,bendtime")
CAP = 350_000
WALL = 120
ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "runs" / "P-0042" / "capture"


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def request_plan():
    plan = []
    for program in PROGRAMS:
        plan.append(("nirspec" + program, API, {
            "service": "Mast.Jwst.Filtered.Nirspec", "format": "json",
            "pagesize": 1000, "page": 1, "removenullcolumns": False,
            "params": {"columns": COLUMNS,
                       "filters": [{"paramName": "program", "values": [program]}]},
        }))
    return plan + [("publisher_figure1", FORECAST, None)]


def fetch(name, destination):
    _, url, payload = next(p for p in request_plan() if p[0] == name)
    headers = {"Accept-Encoding": "identity", "User-Agent": "TRUTH-P0042-Metadata/1.0"}
    body = None
    if payload is not None:
        headers["Content-Type"] = "application/x-www-form-urlencoded"
        body = urllib.parse.urlencode({"request": json.dumps(payload, separators=(",", ":"))}).encode("ascii")
    request = urllib.request.Request(url, data=body, headers=headers)
    opener = urllib.request.build_opener(NoRedirect())
    try:
        try:
            response = opener.open(request, timeout=16)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            declared = response.headers.get("Content-Length")
            selected = {
                k: response.headers[k] for k in (
                    "Date", "Content-Type", "Content-Length", "ETag", "Last-Modified"
                ) if k in response.headers
            }
            status = {"http": response.code, "headers": selected}
            if declared and int(declared) > CAP:
                return status | {"failure": "declared_byte_cap"}
            data = response.read(CAP)
            destination.write_bytes(data)
            status |= {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest(),
                       "failure": ("possible_truncation_at_byte_cap" if len(data) == CAP
                                   else None if response.code == 200 else "http_error")}
        if name == "publisher_figure1" and status["failure"] is None:
            etag = selected.get("ETag", "").strip('"')
            if len(data) != FORECAST_SIZE or etag != FORECAST_ETAG:
                status["failure"] = "publisher_size_or_etag_mismatch"
        if payload and status["failure"] is None:
            try:
                parsed = json.loads(data)
                status["api_status"] = parsed.get("status")
                status["api_row_count"] = len(parsed.get("data") or [])
                if status["api_status"] != "COMPLETE" or status["api_row_count"] >= payload["pagesize"]:
                    status["failure"] = "archive_response_incomplete_or_page_full"
            except (ValueError, AttributeError, TypeError):
                status["failure"] = "unexpected_metadata_response"
        return status
    except (OSError, ValueError, urllib.error.URLError) as ex:
        return {"failure": type(ex).__name__, "detail": str(ex)}


def main():
    OUT.mkdir(parents=True, exist_ok=False)
    start = time.monotonic()
    report = {"protocol": "P-0042", "python": sys.version.split()[0],
              "requests": [], "skipped": [], "max_seconds": WALL, "max_bytes_each": CAP}
    for name, url, request in request_plan():
        budget = min(27, WALL - (time.monotonic() - start) - .75)
        if budget <= 1:
            report["skipped"].append({"name": name, "reason": "overall deadline"})
            continue
        entry = {"name": name, "url": url, "request": request,
                 "utc": dt.datetime.now(dt.timezone.utc).isoformat()}
        report["requests"].append(entry)
        at = time.monotonic()
        destination = OUT / (name + ".raw")
        try:
            proc = subprocess.run(
                [sys.executable, __file__, "--worker", name, str(destination)],
                check=True, capture_output=True, timeout=budget,
            )
            entry.update(json.loads(proc.stdout))
        except subprocess.TimeoutExpired:
            entry["failure"] = "hard_request_deadline"
        except (subprocess.CalledProcessError, ValueError) as ex:
            entry["failure"] = type(ex).__name__
        entry["elapsed_seconds"] = round(time.monotonic() - at, 4)
        if destination.is_file() and entry.get("bytes") is None:
            data = destination.read_bytes()
            entry.update(bytes=len(data), sha256=hashlib.sha256(data).hexdigest())
    report["elapsed_seconds"] = round(time.monotonic() - start, 4)
    report["captured_bytes"] = sum(x.get("bytes", 0) for x in report["requests"])
    report["retrieved_science_payloads"] = 0
    (OUT / "manifest.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps(report))


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1] == "--worker":
        print(json.dumps(fetch(sys.argv[2], Path(sys.argv[3]))))
    elif len(sys.argv) == 1:
        main()
    else:
        raise SystemExit("usage: python analysis/capture_p0042.py")
