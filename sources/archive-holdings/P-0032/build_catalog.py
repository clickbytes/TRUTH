#!/usr/bin/env python3
"""Build compact P-0032 holdings metadata from local MAST response captures."""
import hashlib
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[3]
SRC = ROOT / "sources/archive-holdings/P-0032"
OUT = ROOT / "results/archive-holdings/P-0032"

def load(name):
    return json.loads((SRC / name).read_text(encoding="utf-8"))

def rows(name):
    doc = load(name)
    return doc.get("data", []) if isinstance(doc, dict) else []

def project_observation(row):
    fields = ["target_name", "proposal_id", "obs_id", "obsid", "instrument_name", "filters", "sequence_number", "t_min", "t_max", "t_exptime", "em_min", "em_max", "obs_title", "provenance_name", "calib_level"]
    result = {f: row.get(f) for f in fields}
    result["elapsedSpanDaysFromMjdEndpoints"] = round(row["t_max"] - row["t_min"], 10) if isinstance(row.get("t_min"), (float, int)) and isinstance(row.get("t_max"), (float, int)) else None
    result["elapsedSpanBasis"] = "t_max - t_min; MJD days, derived from archive endpoints"
    result["t_exptimeUnit"] = "s (MAST CAOM field definition)"
    return result

def l3_uris(prefix):
    output = []
    for path in sorted(SRC.glob(prefix + "*.json")):
        if path.name.endswith(".meta.json") or path.name in ("normalized.json", "normalized_host-target.json"):
            continue
        try:
            doc = json.loads(path.read_text(encoding="utf-8"))
        except Exception:
            continue
        for r in doc.get("data", []) if isinstance(doc, dict) else []:
            if r.get("calib_level") == 3 and r.get("productType") == "SCIENCE" and r.get("productSubGroupDescription") == "X1DINTS":
                output.append({k: r.get(k) for k in ("productFilename", "dataURI", "prvversion", "parent_obsid", "calib_level", "filters", "size")})
    return output

def source_capture_manifest():
    captures = []
    for meta_path in sorted(SRC.glob("*.meta.json")):
        meta = json.loads(meta_path.read_text(encoding="utf-8"))
        body_path = meta_path.with_name(meta_path.name.replace(".meta.json", ".json"))
        if body_path.exists():
            raw_hash = hashlib.sha256(body_path.read_bytes()).hexdigest()
            raw_size = body_path.stat().st_size
        else:
            raw_hash, raw_size = None, None
        captures.append({"metadataFile": meta_path.name, "responseFile": body_path.name, "request": meta.get("request"), "requestUrl": meta.get("requestUrl"), "utc": meta.get("utc"), "httpStatus": meta.get("httpStatus"), "byteCount": meta.get("byteCount"), "responseSha256": raw_hash, "responseStatus": meta.get("status"), "responseFileBytes": raw_size})
    return captures

def main():
    t1_rows = [r for r in rows("trappist1_host_jwst_1331.json") if r.get("calib_level") == 3 and r.get("proposal_id") == "1331"]
    eps_rows = [project_observation(r) for r in rows("eps_ind_a_proposal_5037_only.json")]
    ltt_rows = [project_observation(r) for r in rows("ltt1445a_proposal_2708_only.json")]
    gj_rows = [project_observation(r) for r in rows("gj486_proposal_1743_only.json")]
    captures = source_capture_manifest()
    inputs = {
        "p0028CatalogSha256": ("results/product-metadata/catalog.json", "3dc753ee60519e07b0f20ad9596dac2516c6f32342608a03cb3a35d6b6c1c379"),
        "p0023SnapshotSha256": ("sources/world-catalogue-coverage/nasa-spectra.csv", "8d3e9b0fdef5a582055b8c6cac5f45170cb9bec2b090e880580cf796f930eff2"),
    }
    for source, expected in inputs.values():
        if hashlib.sha256((ROOT / source).read_bytes()).hexdigest() != expected:
            raise ValueError(f"Frozen input byte mismatch: {source}")
    if len(captures) != 52 or any(not row["responseSha256"] for row in captures):
        raise ValueError("Missing or incomplete P-0032 local capture set")
    result = {
        "protocol": "P-0032", "question": "Q-0032", "evidenceType": "archive metadata; no spectral payloads accessed",
        "p0028CatalogSha256": "3dc753ee60519e07b0f20ad9596dac2516c6f32342608a03cb3a35d6b6c1c379",
        "p0023SnapshotSha256": "8d3e9b0fdef5a582055b8c6cac5f45170cb9bec2b090e880580cf796f930eff2",
        "lhs1140bQueried": False,
        "targets": [
            {"id":"nasa-exoplanet-archive:TRAPPIST-1 e", "p0028Rows":6, "MastExactPlanetAndCollectionQueries":"HTTP 200 COMPLETE, zero rows", "MastSeedHostAndProposal":"TRAPPIST-1 / JWST proposal 1331; linked by STScI proposal record", "visitRows":[project_observation(r) for r in sorted(t1_rows, key=lambda x:x.get("obs_id", ""))], "mastLevel3ScienceProducts":l3_uris("products_trappist1_host_jwst_1331_"), "visitVsProductAssessment":"Four distinct JWST observation IDs o001, o002, o003 and o104. The eight calibration-level-2 NRS1/NRS2 segment rows are components of these visits, not eight additional visits. Product listings are CALJWST pipeline outputs; no alternative independent MAST reduction was identified.", "resolutionAndErrors":"No uncertainty vectors or spectral resolving-power value were read or present in CAOM fields captured.", "exposureSemantics":"t_min/t_max are MJD and t_exptime is seconds per the official CAOM field guide. Record the endpoint span separately; infer no overhead."},
            {"id":"nasa-exoplanet-archive:eps Ind A b", "p0028Rows":5, "MastExactPlanetAndSeedHostQueries":"HTTP 200 COMPLETE, zero rows", "MastProposal":"JWST proposal 5037; five MIRI/CORON records with proposal-linked target labels; F1140C/4QPM_1140 metadata does not match the P-0028 F1065C/F1550C product notes, so no direct product crosswalk is asserted.", "candidateRows":eps_rows, "mastLevel3ScienceProducts":l3_uris("products_eps_ind_a_proposal_5037_only_"), "visitVsProductAssessment":"Program/target relation is reported in the proposal title; product-level relation to the P-0028 files remains unresolved due to the passband mismatch.", "resolutionAndErrors":"No resolving power or uncertainty metadata captured."},
            {"id":"nasa-exoplanet-archive:LTT 1445 A b", "p0028Rows":5, "MastExactPlanetAndSeedHostQueries":"HTTP 200 COMPLETE, zero rows", "MastProposal":"JWST proposal 2708; host target LTT1445A; MIRI/SLITLESS P750L; title corresponds to the P-0028 MIRI/LRS paper/product group.", "visitRows":ltt_rows, "mastLevel3ScienceProducts":l3_uris("products_ltt1445a_proposal_2708_only_"), "visitVsProductAssessment":"Three distinct observation IDs o001-o003. P-0028 has two named reduction products Eureka! and SPARTA, each labeled Combined Visits; these are pipeline reductions of shared observations, not two independent visit sets.", "resolutionAndErrors":"No resolving power or uncertainty metadata captured."},
            {"id":"nasa-exoplanet-archive:GJ 486 b", "p0028Rows":5, "MastExactPlanetAndSeedHostQueries":"HTTP 200 COMPLETE, zero rows", "MastProposal":"JWST proposal 1743; host target GL486; MIRI/SLITLESS P750L; title corresponds to the P-0028 eclipse product group.", "visitRows":gj_rows, "mastLevel3ScienceProducts":l3_uris("products_gj486_proposal_1743_only_"), "visitVsProductAssessment":"Two distinct MIRI observation IDs o001 and o002. P-0028 Eureka! and SPARTA rows are different reductions of this shared two-observation campaign, not independent visits. A P-0028 NIRSpec proposal-1981 exact-name lookup returned zero rows; no MAST NIRSpec product path was independently linked in this run.", "resolutionAndErrors":"No resolving power or uncertainty metadata captured."}
        ],
        "interpretationLimit":"MAST CAOM records expose observation/product identifiers and metadata, not science payload validation. P-0028 paths are linked only where target, title, mode and passband agree. MAST proposal 5037 is retained as a related candidate, not an asserted match to the frozen F1065C/F1550C entry.",
        "checkedSource":"https://mast.stsci.edu/api/v0/invoke"
    }
    OUT.mkdir(parents=True, exist_ok=True)
    catalog_bytes=(json.dumps(result, indent=2, ensure_ascii=False)+"\n").encode("utf-8")
    (OUT/"catalog.json").write_bytes(catalog_bytes)
    manifest={"protocol":"P-0032","question":"Q-0032","buildUtc":"2026-12-11","reproductionCommand":"python sources/archive-holdings/P-0032/build_catalog.py","pythonVersion":sys.version.split()[0],"dependencies":"Python standard library only","rawMetadataResponsesRetainedLocally":True,"rawResponseFilesCommitted":False,"responseCount":len(captures),"catalogSha256":hashlib.sha256(catalog_bytes).hexdigest(),"catalog":"results/archive-holdings/P-0032/catalog.json","sourceCaptureHashes":captures,"observedEmptyQueries":["Exact planet-name MAST queries for the four allowed targets (six target/collection requests)","Exact seed-host MAST queries for eps Ind A, LTT 1445 A and GJ 486","MAST query for GJ 486 b / proposal 1981 with exact target, JWST collection and proposal filters"],"failedHttpRequests":[m["metadataFile"] for m in captures if m["httpStatus"] != 200],"accessBoundary":"No P-0028 spectral payloads or data arrays were downloaded or opened. No LHS 1140 b identifier or product was queried.","note":"Raw MAST JSON responses remain in the local ignored source directory. The compact catalog includes response hashes and selected metadata only."}
    (OUT/"manifest.json").write_text(json.dumps(manifest, indent=2, ensure_ascii=False)+"\n",encoding="utf-8")
    print(json.dumps({"captureCount":len(captures),"t1Visits":len(t1_rows),"lttRows":len(ltt_rows),"gjRows":len(gj_rows),"epsRows":len(eps_rows),"catalogSha256":hashlib.sha256(catalog_bytes).hexdigest()}))

if __name__ == "__main__":
    main()
