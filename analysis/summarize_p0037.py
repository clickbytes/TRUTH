"""Offline P-0037 normalizer. Reads only saved public metadata, never science products."""
import hashlib
import json
import re
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "sources" / "P-0037"
OUT = ROOT / "results" / "P-0037-mast-metadata.json"


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


obs_path = SRC / "observations_6456.json"
obs_raw = obs_path.read_bytes()
payload = json.loads(obs_raw)
rows = payload.get("data", [])
groups = defaultdict(list)
for row in rows:
    # L3 MAST observation IDs use -oNNN; L2 IDs encode the same observation as NNN.
    match = re.search(r"jw06456(?:-o|)(\d{3})", row.get("obs_id", ""))
    if match:
        groups[int(match.group(1))].append(row)


def visit_report(program):
    path = SRC / f"visits_{program}.xml"
    root = ET.parse(path).getroot()
    visits = []
    for v in root.findall("visit"):
        visits.append({
            "observation_number": int(v.attrib["observation"]),
            "visit_number": int(v.attrib["visit"]),
            "status": v.findtext("status"),
            "target": v.findtext("target"),
            "configuration": v.findtext("configuration"),
            "reported_hours": float(v.findtext("hours")) if v.findtext("hours") else None,
            "start": v.findtext("startTime"),
            "end": v.findtext("endTime"),
        })
    archived = [v for v in visits if v["status"] == "Archived"]
    return {
        "source_file": str(path.relative_to(ROOT)),
        "sha256": sha256(path), "bytes": path.stat().st_size,
        "report_time": root.findtext("reportTime"),
        "visit_count": len(visits), "archived_count": len(archived),
        "archived_reported_hours_sum": round(sum(v["reported_hours"] or 0 for v in archived), 2),
        "visits": visits,
    }


published_obs = []
for n in (1, 3, 15):
    match = next((r for r in groups[n] if r.get("calib_level") == 3), None)
    if match is None:
        raise SystemExit(f"No level-3 MAST row for registered observation {n}")
    published_obs.append({
        "published_observation_number": n,
        "mast_obs_id": match.get("obs_id"),
        "mast_obsid_product_group_id": match.get("obsid"),
        "proposal_id": match.get("proposal_id"),
        "target_name": match.get("target_name"),
        "instrument_name": match.get("instrument_name"),
        "filters": match.get("filters"),
        "calib_level": match.get("calib_level"),
        "data_rights": match.get("dataRights"),
        "dataproduct_type": match.get("dataproduct_type"),
        "data_uri": match.get("dataURL"),
        "t_exptime_seconds_CAOM": match.get("t_exptime"),
        "t_min_MJD": match.get("t_min"),
        "t_max_MJD": match.get("t_max"),
        "sequence_number": match.get("sequence_number"),
        "group_row_count_all_levels": len(groups[n]),
        "group_level_counts": dict(Counter(str(r.get("calib_level")) for r in groups[n])),
    })

allocations = {
    "6456": {"cycle": 3, "program_status": "Completed", "external_allocation_hours": 52.2},
    "9256": {"cycle": 4, "program_status": "Completed", "external_allocation_hours": 82.4},
}
visit6456 = visit_report("6456")
visit9256 = visit_report("9256")
for p, report in (("6456", visit6456), ("9256", visit9256)):
    report["program_allocation_hours_reported_by_STScI"] = allocations[p]["external_allocation_hours"]
    report["allocation_minus_archived_visit_hours"] = round(
        allocations[p]["external_allocation_hours"] - report["archived_reported_hours_sum"], 2)

result = {
    "protocol": "P-0037",
    "protocol_commit": "ccb9ec2f4019a64489ce6de7dbaa3b71d89491d1",
    "decision_status": "identity_only_cost_missing",
    "evidence_type": "archival and programme metadata only; no spectra or science outcomes",
    "target_system": "TRAPPIST-1; planets b/e are design labels from the published programme, MAST target_name is the host star",
    "published_lead": {
        "doi": "10.3847/1538-3881/ae28cb",
        "programme_6456_observations": [1, 3, 15],
        "published_dates": ["2024-07-05", "2024-07-11", "2024-12-10"],
        "identity_match": "MAST level-3 observation IDs and x1dints dataURI filenames match the three published observation numbers",
    },
    "requests": {
        "total_count_including_two_official_visit_xml_fetches": 7,
        "mast_api_request_count": 5,
        "successful_mast_responses": 1,
        "failed_mast_requests": 4,
        "mast_bytes_returned": 22264,
        "official_visit_xml_bytes_returned": 5170,
        "total_bytes_returned": 27434,
        "limits": {"requests": 8, "bytes": 1048576, "elapsed_seconds": 180},
        "cumulative_mast_elapsed_seconds_approx": 200.724,
        "time_budget_exceeded_by_seconds_approx": 20.724,
        "budget_status": "DEVIATION: the metadata deadline exceeded 180 seconds; request and byte caps stayed within limits; no further archive requests were made",
    },
    "raw_metadata": {
        "mast_search_6456": {"file": str(obs_path.relative_to(ROOT)), "rows": len(rows),
                              "bytes": len(obs_raw), "sha256": hashlib.sha256(obs_raw).hexdigest(),
                              "status": payload.get("status")},
        "mast_search_9256": "two read timeouts (25 s and 55 s); no response body",
        "mast_products_6456": "two read timeouts (55 s each), first for all 26 group IDs and second for the three lead level-3 group IDs; no response body",
        "visit_status_6456": visit6456["source_file"],
        "visit_status_9256": visit9256["source_file"],
    },
    "mast_6456_caom_row_count": len(rows),
    "mast_6456_calibration_level_row_counts": dict(Counter(str(r.get("calib_level")) for r in rows)),
    "selected_6456_products_at_level_3": published_obs,
    "6456_visit_status": visit6456,
    "9256_visit_status": visit9256,
    "cost_interpretation": {
        "visit_xml_hours": "reported visit-status hours for archived visits; sum is an executed-visit accounting field, not total on-source integration time",
        "mast_t_exptime": "CAOM field documented in seconds; values attached to level-3 x1dints groups exceed the corresponding visit-status hours, so do not sum across calibration levels or equate to telescope wall-clock/charged time",
        "programme_allocation": "external allocation is proposal-level planned/awarded time, not observed exposure time",
        "missing": ["MAST Products-file metadata for 9256", "9256 product-level exposure/integration records", "a validated mapping of MAST t_exptime aggregation to visit-level charged time", "file-level subgroup details because the Products API timed out"],
    },
    "planned_vs_executed": {
        "6456_phase_ii_plan": "six planned observations 1-5 and 15; current visit XML reports all six Archived",
        "9256_phase_ii_plan": "nine planned observations 6-14; current visit XML reports 6,7,8,9,10,11,12,13 Archived and 14 Withdrawn",
        "observation_7": "official Phase II describes a change request and later window; status XML reports Archived on 2025-10-29",
        "do_not_count_withdrawn_obs14_as_executed": True,
    },
    "restrictions": {"measured_depths_read": False, "spectra_or_images_downloaded": False,
                     "science_outcomes_read": False, "lhs_1140_b_accessed": False},
    "next_lead": "For a separately registered observation-level analysis, query MAST by proposal_id=6456 and acquire only the three explicit dataURI files listed above; obtain the missing 9256 file-level metadata using a healthy MAST Products endpoint before any download.",
}
OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
print(json.dumps({"output": str(OUT.relative_to(ROOT)), "mast_6456_rows": len(rows),
                  "lead_products": len(published_obs), "6456_archived_hours": visit6456["archived_reported_hours_sum"],
                  "9256_archived_hours": visit9256["archived_reported_hours_sum"],
                  "decision_status": result["decision_status"],
                  "time_budget_status": result["requests"]["budget_status"]}, indent=2))
