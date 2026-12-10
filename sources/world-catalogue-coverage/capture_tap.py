#!/usr/bin/env python3
"""Capture the registered NASA Exoplanet Archive spectra TAP response."""

from __future__ import annotations

import argparse
import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request, urlopen


BASE_URL = "https://exoplanetarchive.ipac.caltech.edu/TAP/sync"
COLUMNS = (
    "pl_name,spec_type,bibcode,authors,num_datapoints,instrument,facility,"
    "minwavelng,maxwavelng,mintranmid,maxtranmid,note,spec_path"
)
QUERY = (
    f"SELECT {COLUMNS} FROM spectra "
    "ORDER BY pl_name,spec_type,bibcode,spec_path"
)


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--manifest", type=Path, required=True)
    args = parser.parse_args()
    if args.input.exists() or args.manifest.exists():
        raise SystemExit("Refusing to overwrite an existing frozen response or manifest")

    url = f"{BASE_URL}?{urlencode({'query': QUERY, 'format': 'csv'})}"
    request = Request(url, headers={"User-Agent": "TRUTH-world-coverage/1.0"})
    with urlopen(request, timeout=180) as response:
        body = response.read()
        status = response.status
        headers = {key.lower(): value for key, value in response.headers.items()}
    if status != 200 or not body:
        raise SystemExit(f"TAP returned HTTP {status} and {len(body)} bytes")

    args.input.parent.mkdir(parents=True, exist_ok=True)
    args.manifest.parent.mkdir(parents=True, exist_ok=True)
    args.input.write_bytes(body)
    manifest = {
        "source": "NASA Exoplanet Archive TAP / Atmospheric Spectroscopy",
        "retrievedUtc": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
        "requestUrl": url,
        "query": QUERY,
        "format": "csv",
        "httpStatus": status,
        "responseHeaders": headers,
        "byteCount": len(body),
        "sha256": sha256(body),
        "inputFileName": args.input.name,
        "selectionRun": False,
    }
    args.manifest.write_text(
        json.dumps(manifest, ensure_ascii=False, indent=2, sort_keys=True) + "\n",
        encoding="utf-8",
        newline="\n",
    )
    print(json.dumps({key: manifest[key] for key in ("httpStatus", "byteCount", "sha256", "retrievedUtc")}, indent=2))


if __name__ == "__main__":
    main()
