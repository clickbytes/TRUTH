#!/usr/bin/env python3
"""Rebuild the registered 100-object seed from the frozen TAP CSV."""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
from decimal import Decimal, InvalidOperation
from pathlib import Path
from urllib.parse import quote


SPECIAL = ("TRAPPIST-1 e", "LHS 1140 b")
SOLAR = (
    ("solar-system:earth", "Earth", "planet", "Sun", "reference world", "https://science.nasa.gov/earth/"),
    ("solar-system:venus", "Venus", "planet", "Sun", "terrestrial comparison world", "https://science.nasa.gov/venus/"),
    ("solar-system:mars", "Mars", "planet", "Sun", "terrestrial comparison world", "https://science.nasa.gov/mars/"),
    ("solar-system:titan", "Titan", "moon", "Saturn", "methane interpretation target", "https://science.nasa.gov/saturn/moons/titan/"),
    ("solar-system:europa", "Europa", "moon", "Jupiter", "icy-moon comparison target", "https://science.nasa.gov/jupiter/jupiter-moons/europa/"),
    ("solar-system:enceladus", "Enceladus", "moon", "Saturn", "plume measurement target", "https://science.nasa.gov/saturn/moons/enceladus/"),
)


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def load_rows(path: Path) -> tuple[list[dict[str, str]], list[dict[str, str]]]:
    rows: list[dict[str, str]] = []
    exclusions: list[dict[str, str]] = []
    seen: set[str] = set()
    with path.open("r", encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream)
        required = {"pl_name", "hostname", "sy_dist"}
        if not required.issubset(reader.fieldnames or []):
            raise ValueError(f"Snapshot is missing required columns: {sorted(required - set(reader.fieldnames or []))}")
        for line, row in enumerate(reader, start=2):
            name, host, distance = (row.get(key, "").strip() for key in ("pl_name", "hostname", "sy_dist"))
            if not name or not host:
                exclusions.append({"line": str(line), "name": name, "reason": "missing planet name or host"})
                continue
            if name in seen:
                exclusions.append({"line": str(line), "name": name, "reason": "duplicate planet name"})
                continue
            seen.add(name)
            try:
                value = Decimal(distance)
            except InvalidOperation:
                exclusions.append({"line": str(line), "name": name, "reason": "invalid or missing system distance"})
                continue
            if not value.is_finite() or value <= 0:
                exclusions.append({"line": str(line), "name": name, "reason": "non-positive or non-finite system distance"})
                continue
            rows.append({"name": name, "host": host, "distance": str(value)})
    return rows, exclusions


def archive_url(name: str) -> str:
    return "https://exoplanetarchive.ipac.caltech.edu/overview/" + quote(name, safe="")


def canonical_bytes(value: object) -> bytes:
    return (json.dumps(value, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--manifest", type=Path, required=True)
    args = parser.parse_args()
    if args.output.exists() or args.manifest.exists():
        raise SystemExit("Refusing to overwrite an existing seed or manifest; choose fresh output and manifest paths")
    rows, exclusions = load_rows(args.input)
    by_name = {row["name"]: row for row in rows}

    selected: list[dict[str, object]] = []
    for ident, name, kind, host, role, source in SOLAR:
        selected.append({"id": ident, "name": name, "kind": kind, "host": host, "distancePc": None, "sourceUrl": source, "role": role})

    missing_special = []
    for name in SPECIAL:
        row = by_name.get(name)
        if row is None:
            missing_special.append(name)
            continue
        selected.append({
            "id": "nasa-exoplanet-archive:" + name,
            "name": name,
            "kind": "exoplanet",
            "host": row["host"],
            "distancePc": float(Decimal(row["distance"])),
            "sourceUrl": archive_url(name),
            "role": "preselected spectroscopy target",
        })

    ranked = sorted((row for row in rows if row["name"] not in SPECIAL), key=lambda row: (Decimal(row["distance"]), row["name"]))
    nearest = ranked[:92]
    for rank, row in enumerate(nearest, start=1):
        name = row["name"]
        selected.append({
            "id": "nasa-exoplanet-archive:" + name,
            "name": name,
            "kind": "exoplanet",
            "host": row["host"],
            "distancePc": float(Decimal(row["distance"])),
            "sourceUrl": archive_url(name),
            "role": f"nearest confirmed exoplanet by system distance (rank {rank})",
        })

    ids = [record["id"] for record in selected]
    if len(selected) != 100 or len(set(ids)) != 100:
        raise SystemExit(f"Seed cardinality/identity check failed: {len(selected)} records, {len(set(ids))} unique IDs")

    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.manifest.parent.mkdir(parents=True, exist_ok=True)
    output_bytes = canonical_bytes(selected)
    args.output.write_bytes(output_bytes)
    manifest = {
        "protocol": "P-0022",
        "inputPath": args.input.as_posix(),
        "inputSha256": sha256(args.input),
        "inputRows": len(rows) + len(exclusions),
        "eligibleRows": len(rows),
        "outputFileName": args.output.name,
        "outputSha256": hashlib.sha256(output_bytes).hexdigest(),
        "outputRecords": len(selected),
        "rankedExoplanetPoolSize": len(ranked),
        "ranking": "numeric sy_dist ascending; exact pl_name ascending for ties; two preselected targets excluded",
        "nearest92": [{"rank": index, "name": row["name"], "host": row["host"], "distancePc": float(Decimal(row["distance"]))} for index, row in enumerate(nearest, start=1)],
        "preselectedTargets": list(SPECIAL),
        "missingPreselectedTargets": missing_special,
        "excludedRows": exclusions,
        "explicitlyExcludedFromRankPool": [{"name": name, "reason": "preselected spectroscopy target"} for name in SPECIAL if name in by_name],
        "unselectedEligibleCandidateCount": len(ranked) - len(nearest),
        "sourceUrlTemplate": "https://exoplanetarchive.ipac.caltech.edu/overview/{URL-encoded pl_name}",
        "generator": "sources/world-catalogue/generate_seed.py",
    }
    args.manifest.write_bytes(canonical_bytes(manifest))
    print(json.dumps({"records": len(selected), "candidateRows": len(rows), "sha256": manifest["outputSha256"], "nearest": [row["name"] for row in nearest[:10]]}, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
