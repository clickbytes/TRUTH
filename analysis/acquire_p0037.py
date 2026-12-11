"""Bounded metadata-only MAST acquisition for P-0037; never downloads science files."""
from __future__ import annotations

import hashlib
import json
import time
from pathlib import Path
from urllib.parse import quote

import requests

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "sources" / "P-0037"
OUT.mkdir(parents=True, exist_ok=True)
API = "https://mast.stsci.edu/api/v0/invoke"
MAX_REQUESTS = 8
MAX_BYTES = 1024 * 1024
MAX_SECONDS = 180
START = time.monotonic()
REQUESTS = 0
BYTES = 0
LOG = []


def call(name: str, request: dict) -> dict:
    global REQUESTS, BYTES
    if REQUESTS >= MAX_REQUESTS:
        raise RuntimeError("P-0037 HTTP request cap reached")
    if time.monotonic() - START > MAX_SECONDS:
        raise RuntimeError("P-0037 elapsed-time cap reached")
    REQUESTS += 1
    body = "request=" + quote(json.dumps(request, separators=(",", ":")))
    headers = {
        "Content-Type": "application/x-www-form-urlencoded",
        "Accept": "text/plain",
        "User-Agent": "TRUTH-P0037-metadata-only/1.0",
    }
    response = requests.post(API, data=body, headers=headers, timeout=25, stream=True)
    length = response.headers.get("Content-Length")
    if length is not None and BYTES + int(length) > MAX_BYTES:
        response.close()
        LOG.append({"name": name, "url": API, "status": response.status_code,
                    "content_length": int(length), "saved": False,
                    "blocker": "response Content-Length exceeds remaining 1 MiB metadata budget"})
        raise RuntimeError("P-0037 metadata byte cap would be exceeded")
    chunks = []
    size = 0
    for chunk in response.iter_content(chunk_size=8192):
        if not chunk:
            continue
        size += len(chunk)
        if BYTES + size > MAX_BYTES:
            response.close()
            LOG.append({"name": name, "url": API, "status": response.status_code,
                        "bytes_read_before_stop": size, "saved": False,
                        "blocker": "stream exceeded remaining 1 MiB metadata budget"})
            raise RuntimeError("P-0037 metadata byte cap reached during response")
        chunks.append(chunk)
    raw = b"".join(chunks)
    BYTES += len(raw)
    response.raise_for_status()
    path = OUT / f"{name}.json"
    path.write_bytes(raw)
    entry = {
        "name": name, "url": API, "status": response.status_code,
        "request": request, "bytes": len(raw),
        "sha256": hashlib.sha256(raw).hexdigest(),
        "headers": {k: response.headers.get(k) for k in
                    ("Date", "Content-Type", "ETag", "Last-Modified", "X-RateLimit-Remaining")},
        "file": str(path.relative_to(ROOT)),
    }
    LOG.append(entry)
    parsed = json.loads(raw)
    if not isinstance(parsed, dict):
        raise RuntimeError(f"{name}: expected MAST JSON object")
    return parsed


def observation_query(proposal: str) -> dict:
    fields = "obsid,obs_collection,proposal_id,proposal_pi,proposal_type,obs_id,obs_title,target_name,instrument_name,filters,dataproduct_type,calib_level,dataRights,t_exptime,t_min,t_max,t_obs_release,sequence_number,provenance_name,project,dataURL,s_region"
    return {
        "service": "Mast.Caom.Filtered",
        "format": "json",
        "pagesize": 2000,
        "page": 1,
        "removenullcolumns": False,
        "params": {
            "columns": fields,
            "filters": [
                {"paramName": "obs_collection", "values": ["JWST"]},
                {"paramName": "proposal_id", "values": [proposal]},
            ],
        },
    }


def main() -> None:
    by_program = {}
    for proposal in ("6456", "9256"):
        by_program[proposal] = call(f"observations_{proposal}", observation_query(proposal))

    obsids = sorted({str(row["obsid"])
                     for result in by_program.values()
                     for row in result.get("data", [])
                     if row.get("obsid") is not None})
    products = None
    if obsids:
        product_request = {
            "service": "Mast.Caom.Products",
            "format": "json",
            "pagesize": 10000,
            "page": 1,
            "params": {"obsid": ",".join(obsids)},
        }
        products = call("products_for_observations", product_request)

    def report_rows(payload: dict) -> dict:
        rows = payload.get("data", [])
        return {"status": payload.get("status"), "statusMessage": payload.get("statusMessage"),
                "fields": [f.get("name") for f in payload.get("fields", [])],
                "row_count": len(rows), "rows": rows}

    summary = {
        "protocol": "P-0037", "protocol_commit": "ccb9ec2f4019a64489ce6de7dbaa3b71d89491d1",
        "evidence_type": "official MAST metadata only; no science-product bytes requested",
        "request_count": REQUESTS, "response_bytes": BYTES,
        "elapsed_seconds": round(time.monotonic() - START, 3),
        "budget": {"requests_max": MAX_REQUESTS, "bytes_max": MAX_BYTES, "seconds_max": MAX_SECONDS},
        "response_log": LOG,
        "observations_by_program": {p: report_rows(r) for p, r in by_program.items()},
        "queried_obsids": obsids,
        "products": report_rows(products) if products is not None else None,
        "restrictions": {"measured_depths_read": False, "spectra_or_images_downloaded": False,
                         "lhs_1140_b_accessed": False},
    }
    (OUT / "manifest.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"request_count": REQUESTS, "response_bytes": BYTES,
                      "elapsed_seconds": summary["elapsed_seconds"],
                      "observations": {p: len(r.get("data", [])) for p, r in by_program.items()},
                      "obsids": obsids,
                      "products": len(products.get("data", [])) if products else 0}, indent=2))


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        failure = {"protocol": "P-0037", "protocol_commit": "ccb9ec2f4019a64489ce6de7dbaa3b71d89491d1",
                   "status": "blocked", "request_count": REQUESTS, "response_bytes": BYTES,
                   "elapsed_seconds": round(time.monotonic() - START, 3), "response_log": LOG,
                   "error": f"{type(exc).__name__}: {exc}"}
        (OUT / "manifest.json").write_text(json.dumps(failure, indent=2) + "\n", encoding="utf-8")
        raise
