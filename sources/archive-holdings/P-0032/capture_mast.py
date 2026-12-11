#!/usr/bin/env python3
"""Capture target-restricted MAST observation/product metadata only for P-0032."""
import datetime as dt
import hashlib
import json
from pathlib import Path
import sys
import urllib.error
import urllib.parse
import urllib.request

ROOT = Path(__file__).resolve().parents[3]
OUT = ROOT / "sources/archive-holdings/P-0032"
API = "https://mast.stsci.edu/api/v0/invoke"
MAX_METADATA_REQUESTS = 80
MAX_METADATA_REQUESTS = 80

# This third pass queries only proposal IDs linked to allowed P-0028 targets.
# Host strings are retained for target-level filtering of the response. No LHS
# 1140 identifier, alias, host, coordinate, or product is in the query set.
OBS_QUERIES = [
    {"id": "eps_ind_a_proposal_5037_only", "planet": "eps Ind A b", "target": "eps Ind A", "collection": "JWST", "proposal_id": "5037"},
    {"id": "ltt1445a_proposal_2708_only", "planet": "LTT 1445 A b", "target": "LTT 1445 A", "collection": "JWST", "proposal_id": "2708"},
    {"id": "gj486_proposal_1743_only", "planet": "GJ 486 b", "target": "GJ 486", "collection": "JWST", "proposal_id": "1743"},
    {"id": "gj486_proposal_1981_only", "planet": "GJ 486 b", "target": "GJ 486", "collection": "JWST", "proposal_id": "1981"},
]

def mast_post(request_obj):
    body = urllib.parse.urlencode({"request": json.dumps(request_obj, separators=(",", ":"))}).encode("utf-8")
    req = urllib.request.Request(API, data=body, headers={"Content-Type": "application/x-www-form-urlencoded", "User-Agent": "TRUTH-P0032-metadata-audit/1.0"})
    stamp = dt.datetime.now(dt.timezone.utc).isoformat()
    try:
        with urllib.request.urlopen(req, timeout=180) as resp:
            data = resp.read(1_048_577)
            meta = {"utc": stamp, "httpStatus": resp.status, "headers": dict(resp.headers.items()), "byteCount": len(data), "truncatedOverLimit": len(data) > 1_048_576}
    except urllib.error.HTTPError as ex:
        data = ex.read(1_048_577)
        meta = {"utc": stamp, "httpStatus": ex.code, "headers": dict(ex.headers.items()), "byteCount": len(data), "truncatedOverLimit": len(data) > 1_048_576, "requestError": str(ex)}
    except Exception as ex:
        data = (str(ex) + "\n").encode("utf-8", errors="replace")
        meta = {"utc": stamp, "httpStatus": None, "headers": {}, "byteCount": len(data), "truncatedOverLimit": False, "requestError": repr(ex)}
    meta["sha256"] = hashlib.sha256(data).hexdigest()
    return data, meta

def capture(name, request_obj):
    stem = OUT / name
    if stem.with_suffix(".json").exists() or stem.with_suffix(".meta.json").exists():
        raise FileExistsError(f"refusing to overwrite immutable capture {name}")
    if len(list(OUT.glob("*.meta.json"))) >= MAX_METADATA_REQUESTS:
        raise RuntimeError(f"P-0032 request budget reached ({MAX_METADATA_REQUESTS})")
    if len(list(OUT.glob("*.meta.json"))) >= MAX_METADATA_REQUESTS:
        raise RuntimeError(f"P-0032 request budget reached ({MAX_METADATA_REQUESTS})")
    body, meta = mast_post(request_obj)
    if meta.get("truncatedOverLimit"):
        meta["status"] = "response_over_1MiB_truncated"
    else:
        meta["status"] = "captured" if meta.get("httpStatus") == 200 else "failed"
    stem.with_suffix(".json").write_bytes(body)
    meta["requestUrl"] = API
    meta["request"] = request_obj
    stem.with_suffix(".meta.json").write_text(json.dumps(meta, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return body, meta

def main():
    OUT.mkdir(parents=True, exist_ok=True)
    observations = []
    products = []
    captures = []
    seen_product_groups = set()
    for spec in OBS_QUERIES:
        filters = [{"paramName": "obs_collection", "values": [spec["collection"]]}]
        if "proposal_id" in spec:
            filters.append({"paramName": "proposal_id", "values": [spec["proposal_id"]]})
        request = {"service": "Mast.Caom.Filtered", "params": {"columns": "*", "filters": filters}, "format": "json", "pagesize": 1000, "page": 1, "timeout": 180}
        raw, meta = capture(spec["id"], request)
        captures.append({"id": spec["id"], **meta})
        if meta["status"] != "captured":
            continue
        try:
            parsed = json.loads(raw)
        except Exception as ex:
            observations.append({"queryId": spec["id"], "parseError": repr(ex)})
            continue
        rows = parsed.get("data", []) if isinstance(parsed, dict) else []
        if not isinstance(rows, list):
            rows = []
        for row in rows:
            row_out = {"queryId": spec["id"], "canonicalPlanet": spec["planet"], "queryTargetHostFromSeed": spec["target"], "collection": spec["collection"], "row": row}
            observations.append(row_out)
            obsid = row.get("obsid")
            if obsid is None:
                continue
            if str(obsid) in seen_product_groups:
                continue
            seen_product_groups.add(str(obsid))
            product_id = f"products_{spec['id']}_{obsid}"
            prod_req = {"service": "Mast.Caom.Products", "params": {"obsid": str(obsid)}, "format": "json", "pagesize": 1000, "page": 1, "timeout": 180}
            prod_raw, prod_meta = capture(product_id, prod_req)
            captures.append({"id": product_id, **prod_meta})
            if prod_meta["status"] != "captured":
                products.append({"queryId": spec["id"], "obsid": obsid, "status": prod_meta["status"], "metadata": prod_meta})
                continue
            try:
                prod_parsed = json.loads(prod_raw)
                prod_rows = prod_parsed.get("data", []) if isinstance(prod_parsed, dict) else []
                if not isinstance(prod_rows, list):
                    prod_rows = []
                for prow in prod_rows:
                    products.append({"queryId": spec["id"], "obsid": obsid, "row": prow})
            except Exception as ex:
                products.append({"queryId": spec["id"], "obsid": obsid, "parseError": repr(ex)})
    result = {"protocol": "P-0032", "captureUtc": dt.datetime.now(dt.timezone.utc).isoformat(), "api": API, "canonicalPlanetTargets": sorted(set(s["planet"] for s in OBS_QUERIES)), "queryHostNamesFromSeed": sorted(set(s["target"] for s in OBS_QUERIES)), "lHS1140bQueried": False, "observations": observations, "products": products, "captures": captures}
    (OUT / "normalized_host-target.json").write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(json.dumps({"captureCount": len(captures), "observationRows": len(observations), "productRows": len(products), "failed": [c["id"] for c in captures if c["status"] != "captured"], "targetsQueried": sorted(set(s["target"] for s in OBS_QUERIES))}, ensure_ascii=False))

if __name__ == "__main__":
    main()
