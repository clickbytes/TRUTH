"""Continue P-0037 from the saved 6456 response without retrying its query."""
import hashlib
import json
import time
from pathlib import Path
from urllib.parse import quote

import requests

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "sources" / "P-0037"
API = "https://mast.stsci.edu/api/v0/invoke"
PRIOR_REQUESTS = 2  # one 6456 success, one 9256 read timeout
PRIOR_BYTES = 22264
MAX_REQUESTS, MAX_BYTES, MAX_SECONDS = 8, 1024 * 1024, 180
START = time.monotonic()
LOG = []
TOTAL_BYTES = PRIOR_BYTES


def query(name, request):
    global TOTAL_BYTES
    body = "request=" + quote(json.dumps(request, separators=(",", ":")))
    headers = {"Content-Type": "application/x-www-form-urlencoded", "Accept": "text/plain",
               "User-Agent": "TRUTH-P0037-metadata-only/1.0"}
    try:
        response = requests.post(API, data=body, headers=headers, timeout=(15, 55), stream=True)
    except requests.RequestException as exc:
        LOG.append({"name": name, "url": API, "request": request,
                    "status": None, "saved": False, "error": f"{type(exc).__name__}: {exc}"})
        return None
    length = response.headers.get("Content-Length")
    if length and TOTAL_BYTES + int(length) > MAX_BYTES:
        response.close()
        LOG.append({"name": name, "url": API, "request": request,
                    "status": response.status_code, "content_length": int(length),
                    "saved": False, "error": "remaining 1 MiB metadata budget would be exceeded"})
        return None
    chunks, size = [], 0
    try:
        for chunk in response.iter_content(chunk_size=8192):
            if not chunk:
                continue
            size += len(chunk)
            if TOTAL_BYTES + size > MAX_BYTES:
                response.close()
                LOG.append({"name": name, "url": API, "request": request,
                            "status": response.status_code, "bytes_read_before_stop": size,
                            "saved": False, "error": "stream reached 1 MiB metadata cap"})
                return None
            chunks.append(chunk)
    except requests.RequestException as exc:
        LOG.append({"name": name, "url": API, "request": request,
                    "status": response.status_code, "bytes_read_before_stop": size,
                    "saved": False, "error": f"{type(exc).__name__}: {exc}"})
        return None
    raw = b"".join(chunks)
    response.raise_for_status()
    TOTAL_BYTES += len(raw)
    (OUT / f"{name}.json").write_bytes(raw)
    LOG.append({"name": name, "url": API, "request": request, "status": response.status_code,
                "bytes": len(raw), "sha256": hashlib.sha256(raw).hexdigest(),
                "headers": {k: response.headers.get(k) for k in ("Date", "Content-Type", "ETag")},
                "file": f"sources/P-0037/{name}.json", "saved": True})
    return json.loads(raw)


def obs_query():
    fields = "obsid,obs_collection,proposal_id,proposal_pi,proposal_type,obs_id,obs_title,target_name,instrument_name,filters,dataproduct_type,calib_level,dataRights,t_exptime,t_min,t_max,t_obs_release,sequence_number,provenance_name,project,dataURL,s_region"
    return {"service": "Mast.Caom.Filtered", "format": "json", "pagesize": 2000, "page": 1,
            "removenullcolumns": False, "params": {"columns": fields,
            "filters": [{"paramName": "obs_collection", "values": ["JWST"]},
                        {"paramName": "proposal_id", "values": ["9256"]}]}}


def product_query(obsids):
    return {"service": "Mast.Caom.Products", "format": "json", "pagesize": 10000,
            "page": 1, "params": {"obsid": ",".join(obsids)}}


def main():
    obs9256 = query("observations_9256", obs_query())
    prior = json.loads((OUT / "observations_6456.json").read_text(encoding="utf-8"))
    obsids6456 = sorted({str(r["obsid"]) for r in prior.get("data", []) if r.get("obsid") is not None})
    products6456 = query("products_6456", product_query(obsids6456))
    products9256 = None
    obsids9256 = []
    if obs9256:
        obsids9256 = sorted({str(r["obsid"]) for r in obs9256.get("data", []) if r.get("obsid") is not None})
        if obsids9256:
            products9256 = query("products_9256", product_query(obsids9256))
    manifest = {
        "protocol": "P-0037", "protocol_commit": "ccb9ec2f4019a64489ce6de7dbaa3b71d89491d1",
        "evidence_type": "official MAST metadata only; no science-product bytes requested",
        "requests_prior_attempt": PRIOR_REQUESTS, "requests_this_continuation": len(LOG),
        "request_count_total": PRIOR_REQUESTS + len(LOG), "response_bytes_total": TOTAL_BYTES,
        "elapsed_seconds_this_continuation": round(time.monotonic() - START, 3),
        "budget": {"requests_max": MAX_REQUESTS, "bytes_max": MAX_BYTES, "total_seconds_max": MAX_SECONDS},
        "response_log": LOG,
        "observations_6456_rows": len(prior.get("data", [])),
        "observations_9256_rows": len(obs9256.get("data", [])) if obs9256 else None,
        "obsids_6456": obsids6456, "obsids_9256": obsids9256,
        "products_6456_rows": len(products6456.get("data", [])) if products6456 else None,
        "products_9256_rows": len(products9256.get("data", [])) if products9256 else None,
        "restrictions": {"depth_or_science_outcomes_read": False, "science_product_bytes_downloaded": False,
                         "lhs_1140_b_accessed": False},
    }
    (OUT / "continuation-manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({k: manifest[k] for k in ("request_count_total", "response_bytes_total",
                                                "elapsed_seconds_this_continuation", "observations_6456_rows",
                                                "observations_9256_rows", "products_6456_rows", "products_9256_rows")}, indent=2))


if __name__ == "__main__":
    main()
