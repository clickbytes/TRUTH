#!/usr/bin/env python3
"""Build the P-0023 coverage registry offline from frozen inputs."""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
from collections import Counter
from pathlib import Path
from typing import Any


REQUIRED_COLUMNS = (
    "pl_name", "spec_type", "bibcode", "authors", "num_datapoints", "instrument",
    "facility", "minwavelng", "maxwavelng", "mintranmid", "maxtranmid", "note", "spec_path",
)
SOLAR_KIND = {"planet", "moon"}
FIELD_METADATA = {
    "pl_name": {"description": "planetary name most commonly used in literature"},
    "spec_type": {"description": "Transmission, Eclipse, or Direct Imaging spectrum"},
    "bibcode": {"description": "bibliographic code for the reference paper"},
    "authors": {"description": "reference authors/link"},
    "num_datapoints": {"description": "number of points in the spectrum", "unit": "count"},
    "instrument": {"description": "instrument name"},
    "facility": {"description": "facility or telescope name"},
    "minwavelng": {"description": "minimum wavelength in the spectrum file", "unit": "micron"},
    "maxwavelng": {"description": "maximum wavelength in the spectrum file", "unit": "micron"},
    "mintranmid": {"description": "minimum observation-date value; first epoch when combined", "unit": "BJD"},
    "maxtranmid": {"description": "maximum observation-date value; last epoch when combined", "unit": "BJD"},
    "note": {"description": "archive note about the spectrum"},
    "spec_path": {"description": "spectrum file name/path in the archive"},
}


def sha256_path(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def json_bytes(value: Any) -> bytes:
    return (json.dumps(value, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def read_csv(path: Path) -> tuple[list[dict[str, str]], list[dict[str, Any]]]:
    records: list[dict[str, str]] = []
    exclusions: list[dict[str, Any]] = []
    with path.open("r", encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream)
        if not set(REQUIRED_COLUMNS).issubset(reader.fieldnames or []):
            missing = sorted(set(REQUIRED_COLUMNS) - set(reader.fieldnames or []))
            raise ValueError(f"Snapshot missing required columns: {missing}")
        for line, row in enumerate(reader, start=2):
            name = row.get("pl_name") or ""
            if not name.strip():
                exclusions.append({"line": line, "reason": "missing pl_name"})
                continue
            records.append({column: (row.get(column) or "") for column in REQUIRED_COLUMNS})
    return records, exclusions


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--seed", type=Path, required=True)
    parser.add_argument("--seed-manifest", type=Path, required=True)
    parser.add_argument("--input", type=Path, required=True)
    parser.add_argument("--input-manifest", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--manifest", type=Path, required=True)
    args = parser.parse_args()
    if args.output.exists() or args.manifest.exists():
        raise SystemExit("Refusing to overwrite an existing registry or manifest; choose fresh output paths")

    input_manifest = json.loads(args.input_manifest.read_text(encoding="utf-8"))
    seed_manifest = json.loads(args.seed_manifest.read_text(encoding="utf-8"))
    input_hash = sha256_path(args.input)
    seed_hash = sha256_path(args.seed)
    if input_hash != input_manifest.get("sha256"):
        raise SystemExit("Frozen TAP snapshot checksum does not match input-manifest.json")
    if seed_hash != seed_manifest.get("outputSha256"):
        raise SystemExit("Seed checksum does not match seed-manifest.json")

    seed = json.loads(args.seed.read_text(encoding="utf-8"))
    if len(seed) != 100 or len({item["id"] for item in seed}) != 100:
        raise SystemExit("Expected exactly 100 unique seed IDs")
    spectra, exclusions = read_csv(args.input)
    by_name: dict[str, list[dict[str, str]]] = {}
    for row in spectra:
        by_name.setdefault(row["pl_name"], []).append(row)
    for rows in by_name.values():
        rows.sort(key=lambda row: tuple(row[column] for column in REQUIRED_COLUMNS))

    registry = []
    state_counts: Counter[str] = Counter()
    for target in seed:
        matches = by_name.get(target["name"], [])
        if target["kind"] in SOLAR_KIND and target["id"].startswith("solar-system:"):
            state = "control_out_of_domain"
        else:
            state = "metadata_present" if matches else "no_exact_name_match"
        state_counts[state] += 1
        bibcodes = {row["bibcode"] for row in matches if row["bibcode"]}
        spec_paths = {row["spec_path"] for row in matches if row["spec_path"]}
        registry.append({
            "id": target["id"],
            "name": target["name"],
            "kind": target["kind"],
            "host": target["host"],
            "coverageState": state,
            "matchRule": "exact pl_name Unicode string equality; no alias or fuzzy matching",
            "spectrumEntryCount": len(matches),
            "distinctBibcodeCount": len(bibcodes),
            "distinctSpecPathCount": len(spec_paths),
            "uniqueVisitCount": None,
            "uniqueVisitCountStatus": "not derivable; table fields may give a date range for combined epochs and contain no visit identifier",
            "pipelineCount": None,
            "pipelineCountStatus": "not derivable; no pipeline identifier is among the TAP-accessible spectra columns",
            "spectrumEntries": matches,
        })

    output = {
        "protocol": "P-0023",
        "sourceTable": "NASA Exoplanet Archive Atmospheric Spectroscopy / spectra",
        "fieldMetadata": FIELD_METADATA,
        "interpretationLimit": "metadata entries are not proof of downloaded files, unique visits, pipeline count, quality, methane, or scientific suitability",
        "seedSha256": seed_hash,
        "snapshotSha256": input_hash,
        "snapshotRetrievedUtc": input_manifest.get("retrievedUtc"),
        "snapshotRecordCount": len(spectra) + len(exclusions),
        "registryRecordCount": len(registry),
        "stateCounts": dict(sorted(state_counts.items())),
        "snapshotRowExclusions": exclusions,
        "worlds": registry,
    }
    output_content = json_bytes(output)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.manifest.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_bytes(output_content)
    manifest = {
        "protocol": "P-0023",
        "source": "NASA Exoplanet Archive TAP / spectra",
        "query": input_manifest.get("query"),
        "inputFileName": args.input.name,
        "inputSha256": input_hash,
        "inputRecordCount": len(spectra) + len(exclusions),
        "seedFileName": args.seed.name,
        "seedSha256": seed_hash,
        "outputFileName": args.output.name,
        "outputSha256": hashlib.sha256(output_content).hexdigest(),
        "outputRecordCount": len(registry),
        "stateCounts": dict(sorted(state_counts.items())),
        "snapshotRowExclusions": exclusions,
    }
    args.manifest.write_bytes(json_bytes(manifest))
    print(json.dumps({"snapshotRows": len(spectra) + len(exclusions), "worlds": len(registry), "states": dict(sorted(state_counts.items())), "outputSha256": manifest["outputSha256"]}, indent=2))


if __name__ == "__main__":
    main()
