#!/usr/bin/env python3
"""Build the P-0028 metadata-only product inventory from frozen P-0023 inputs."""
import csv
import hashlib
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
REGISTRY = ROOT / "results/world-catalogue-coverage/coverage-registry.json"
CSV = ROOT / "sources/world-catalogue-coverage/nasa-spectra.csv"
OUT = ROOT / "results/product-metadata/catalog.json"
MANIFEST = ROOT / "results/product-metadata/manifest.json"

TARGETS = {
    "TRAPPIST-1 e": {
        "canonicalId": "nasa-exoplanet-archive:TRAPPIST-1 e",
        "aliases": [{"value": "TRAPPIST-1e", "scope": "planet", "evidence": "NASA Exoplanet Archive overview / linked literature", "url": "https://exoplanetarchive.ipac.caltech.edu/overview/TRAPPIST-1%20e"}],
        "nominalCampaignVisits": {"value": 6, "basis": "P-0023 rows explicitly say transit 5, transit 7, and NIRSpec Visits 1–4; a nominal campaign visit is not a pipeline product count", "status": "reported_metadata"},
        "rowInterpretation": "Six P-0023 rows map to six listed reduced products: two HST/WFC3 G141 entries and four JWST/NIRSpec PRISM visit entries. P-0023 date bounds identify one date per row; do not infer visit duration or exposure count.",
        "resolution": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot does not report resolving power; no product payload or outcome inspected"},
        "uncertainty": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot has no uncertainty fields"},
        "observingCost": {"value": None, "unit": None, "status": "missing", "reason": "No comparable monetary cost or total allocation captured; exposure time/overhead not in P-0023"},
        "extraSources": ["https://ui.adsabs.harvard.edu/abs/2025ApJ...990L..52E/abstract", "https://ui.adsabs.harvard.edu/abs/2018AJ....156..178Z/abstract"]
    },
    "LHS 1140 b": {
        "canonicalId": "nasa-exoplanet-archive:LHS 1140 b",
        "holdout": "metadata_only",
        "aliases": [{"value": "GJ 3053 b", "scope": "planet", "evidence": "NASA Exoplanet Archive host overview", "url": "https://exoplanetarchive.ipac.caltech.edu/overview/LHS%201140"}],
        "nominalCampaignVisits": {"value": None, "basis": None, "status": "not_derived", "reason": "The P-0023 row set combines different programs and does not provide complete visit identifiers; holdout metadata only"},
        "rowInterpretation": "Five rows: HST/WFC3 G141, TESS single-band row, two JWST/NIRSpec grating products, and JWST/NIRISS product. Rows are archived spectrum records, not a counted observing-visit set. Strict metadata-only holdout.",
        "resolution": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot has no resolving power; no product payload or outcome inspected"},
        "uncertainty": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot has no uncertainty fields; no measured values inspected"},
        "observingCost": {"value": None, "unit": None, "status": "missing", "reason": "No comparable monetary cost or total allocation captured; exposure time/overhead not in P-0023"},
        "extraSources": ["https://ui.adsabs.harvard.edu/abs/2021AJ....161...44E/abstract", "https://ui.adsabs.harvard.edu/abs/2024ApJ...968L..22D/abstract", "https://ui.adsabs.harvard.edu/abs/2024ApJ...970L...2C/abstract", "https://archive.stsci.edu/" ]
    },
    "eps Ind A b": {
        "canonicalId": "nasa-exoplanet-archive:eps Ind A b",
        "aliases": [{"value": "ε Indi Ab", "scope": "planet", "evidence": "NASA Exoplanet Archive overview and linked literature", "url": "https://exoplanetarchive.ipac.caltech.edu/overview/eps%20Ind%20A"}, {"value": "HD 209100 b", "scope": "host catalog designation; identifier equivalence needs primary-source confirmation", "evidence": "unresolved", "url": None}],
        "nominalCampaignVisits": {"value": None, "basis": None, "status": "not_derived", "reason": "Rows describe combined 3 epochs or filter sets, not unique telescope visit identifiers"},
        "rowInterpretation": "Five rows across VLT/VISIR, JWST/MIRI, JWST/NIRCam and another JWST/MIRI product. The VISIR row explicitly says combined spectrum from three epochs; listed filter sets are not visits.",
        "resolution": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot does not report resolving power; filters and wavelength coverage are not a spectral resolution"},
        "uncertainty": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot has no uncertainty fields"},
        "observingCost": {"value": None, "unit": None, "status": "missing", "reason": "No comparable monetary cost or total allocation captured; exposure time/overhead not in P-0023"},
        "extraSources": ["https://ui.adsabs.harvard.edu/abs/2024Natur.633..789M/abstract", "https://ui.adsabs.harvard.edu/abs/2026AJ....172..115S/abstract", "https://ui.adsabs.harvard.edu/abs/2026ApJ..1002L...5M/abstract", "https://exoplanetarchive.ipac.caltech.edu/overview/eps%20Ind%20A"]
    },
    "LTT 1445 A b": {
        "canonicalId": "nasa-exoplanet-archive:LTT 1445 A b",
        "aliases": [{"value": "TOI-455 b", "scope": "planet", "evidence": "NASA Exoplanet Archive host overview", "url": "https://exoplanetarchive.ipac.caltech.edu/overview/LTT%201445A"}, {"value": "LTT-1445A b", "scope": "planet, typography variant", "evidence": "STScI visit-status record for proposal 16039", "url": "https://www.stsci.edu/hst-program-info/visits/?program=16039"}],
        "nominalCampaignVisits": {"value": 3, "basis": "P-0023 note reports G280 3-visit average; LDSS-3C combines four datasets; MIRI combined visits lacks count", "status": "partial_metadata", "reason": "These are distinct campaigns and one supplied visit count cannot be summed into unique visits"},
        "rowInterpretation": "Five rows: one ground-based LDSS-3C product combining four datasets; two HST/WFC3 products, one noting a three-visit G280 average; and two MIRI products labeled combined visits, each a different pipeline reduction. Product rows must not be counted as visits.",
        "resolution": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot does not report resolving power"},
        "uncertainty": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot has no uncertainty fields"},
        "observingCost": {"value": None, "unit": None, "status": "missing", "reason": "No comparable monetary cost or total allocation captured; exposure time/overhead not in P-0023"},
        "extraSources": ["https://ui.adsabs.harvard.edu/abs/2023AJ....165..169D/abstract", "https://ui.adsabs.harvard.edu/abs/2025AJ....169..111B/abstract", "https://ui.adsabs.harvard.edu/abs/2025AJ....169..311W/abstract", "https://archive.stsci.edu/hlsp/rocky-worlds"]
    },
    "GJ 486 b": {
        "canonicalId": "nasa-exoplanet-archive:GJ 486 b",
        "aliases": [{"value": "Gl 486 b", "scope": "planet", "evidence": "NASA Exoplanet Archive overview / linked literature", "url": "https://exoplanetarchive.ipac.caltech.edu/overview/gj%20486%20b"}],
        "nominalCampaignVisits": {"value": None, "basis": None, "status": "not_derived", "reason": "Several rows are alternative reductions of shared observations; P-0023 does not expose a visit ID"},
        "rowInterpretation": "Five rows: three alternative NIRSpec transmission reductions (Eureka!, Tiberius, FIREFLy) and two MIRI eclipse reductions (Eureka!, SPARTA). These five table rows are not five independent visits.",
        "resolution": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot does not report resolving power"},
        "uncertainty": {"value": None, "unit": None, "status": "missing", "reason": "P-0023 snapshot has no uncertainty fields"},
        "observingCost": {"value": None, "unit": None, "status": "missing", "reason": "No comparable monetary cost or total allocation captured; exposure time/overhead not in P-0023"},
        "extraSources": ["https://ui.adsabs.harvard.edu/abs/2023ApJ...948L..11M/abstract", "https://ui.adsabs.harvard.edu/abs/2024arXiv240815123W/abstract", "https://exoplanetarchive.ipac.caltech.edu/overview/gj%20486%20b"]
    }
}

def main():
    registry = json.loads(REGISTRY.read_text(encoding="utf-8"))
    exact_rows = {}
    with CSV.open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            if row["pl_name"] in TARGETS:
                exact_rows.setdefault(row["pl_name"], []).append(row)
    worlds = {w["name"]: w for w in registry["worlds"] if w["name"] in TARGETS}
    result = {
        "protocol": "P-0028",
        "question": "Q-0028",
        "sourceInput": "sources/world-catalogue-coverage/nasa-spectra.csv",
        "sourceInputSha256": "8d3e9b0fdef5a582055b8c6cac5f45170cb9bec2b090e880580cf796f930eff2",
        "seedSha256": "42da5d3129ad4771519b40d71c302811963dabd24112872126434bb22823d6cf",
        "metadataOnly": True,
        "payloadsDownloadedOrRead": False,
        "worlds": []
    }
    for name in TARGETS:
        meta = TARGETS[name]
        result["worlds"].append({
            "id": meta["canonicalId"], "name": name,
            "holdout": meta.get("holdout"), "aliases": meta["aliases"],
            "exactNameSnapshotRows": exact_rows.get(name, []),
            "p0023ArchiveSpectrumEntryCount": worlds[name]["spectrumEntryCount"],
            "p0023DistinctSpecPathCount": worlds[name]["distinctSpecPathCount"],
            "nominalCampaignVisits": meta["nominalCampaignVisits"],
            "rowInterpretation": meta["rowInterpretation"],
            "resolution": meta["resolution"], "uncertainty": meta["uncertainty"],
            "observingCost": meta["observingCost"],
            "extraSources": meta["extraSources"],
            "interpretationLimit": "Rows are archive metadata records, not unique visits, reduction-independent observations, verified downloads or scientific outcomes."
        })
    OUT.parent.mkdir(parents=True, exist_ok=True)
    out_bytes = (json.dumps(result, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    OUT.write_bytes(out_bytes)
    manifest = {
        "protocol": "P-0028", "question": "Q-0028",
        "createdUtc": "2026-12-11",
        "reproductionCommand": "python sources/product-metadata/generate_catalog.py",
        "runtime": {"python": sys.version.split()[0], "dependencies": "Python standard library only"},
        "frozenInput": "sources/world-catalogue-coverage/nasa-spectra.csv",
        "frozenInputSha256": hashlib.sha256(CSV.read_bytes()).hexdigest(),
        "seedSha256": "42da5d3129ad4771519b40d71c302811963dabd24112872126434bb22823d6cf",
        "output": "results/product-metadata/catalog.json",
        "outputSha256": hashlib.sha256(out_bytes).hexdigest(),
        "targetCount": len(TARGETS),
        "p0023ExactMatchRowCount": sum(len(v) for v in exact_rows.values()),
        "p0023ExactMatchRowsByTarget": {name: len(exact_rows[name]) for name in TARGETS},
        "spectralPayloadsDownloadedOrRead": False,
        "lhs1140b": "metadata-only holdout; a search preview displayed outcome-bearing text, which was not transcribed or opened; only frozen P-0023 rows and identifiers retained",
        "missingFields": ["complete campaign-to-visit map", "native archive visit/exposure IDs", "reduction software versions", "spectral resolving power", "per-bin uncertainty definitions", "total exposure and overhead", "monetary observing cost"],
        "interpretationLimit": "Archive rows and reported campaign metadata are not proof of payload retrieval, unique visits, independent reductions, or scientific suitability."
    }
    MANIFEST.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

if __name__ == "__main__":
    main()
