"""Replay P-0039 from registered input hashes and local metadata response bytes."""
from collections import Counter
from decimal import Decimal
import hashlib
from itertools import combinations
import json
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PINS = {
    "results/P-0037-mast-metadata.json": "70d581ab499d789183e93bee7cdd24968287ad101b954bb814d0cd3cd7359467",
    "results/archive-holdings/P-0032/catalog.json": "7648bbb47b35a0bff677f89da8d807a37224054e40a03a6f1bd919a08007119d",
    "results/P-0020-transit-admission.json": "8d07e909eccfb560980c3c149c37737c92827b6b3cf2f54c284479b392bff72d",
}
APT_DOC = "https://www.stsci.edu/public/help/visit-help-JWST.html"


def require(condition, explanation):
    if not condition:
        raise ValueError(explanation)


def load_pin(filename):
    data = (ROOT / filename).read_bytes()
    require(hashlib.sha256(data).hexdigest() == PINS[filename], f"pin changed: {filename}")
    return json.loads(data)


def dec(v):
    require(v is not None, "missing required charge value")
    return Decimal(str(v))


def obs_num(row, code):
    match = re.fullmatch(rf"jw{code:05d}-o(\d{{3}})_t001_nirspec_clear-prism-s1600a1-sub512",
                         row["obs_id"], flags=re.I)
    require(match is not None, f"invalid registered observation syntax: {row['obs_id']}")
    return int(match[1])


def l3(doc, code):
    rows = [r for r in doc["data"] if r["calib_level"] == 3]
    for row in rows:
        require(int(row["proposal_id"]) == code and row["target_name"] == "TRAPPIST-1"
                and row["instrument_name"] == "NIRSPEC/SLIT" and row["filters"] == "CLEAR;PRISM"
                and row["dataRights"] == "PUBLIC", f"unexpected L3 identity for programme {code}")
    out = {obs_num(row, code): row for row in rows}
    require(len(out) == len(rows) == len({row["obsid"] for row in rows}), "duplicate L3 group")
    return out


def product_check(rows, p, group):
    rows = [r for r in rows if r["calib_level"] == 3
            and r["productSubGroupDescription"] == "X1DINTS" and r["productType"] == "SCIENCE"]
    require(len(rows) == 1, f"ambiguous L3 product for {p}")
    x = rows[0]
    require(x["parent_obsid"] == group["obsid"] and int(x["proposal_id"]) == p
            and x["dataURI"] == group["dataURL"] and x["dataRights"] == "PUBLIC", "product parent/URI mismatch")
    return {k: x[k] for k in ("parent_obsid", "dataURI", "prvversion", "size")}


def analyze(capture):
    previous, holdings, admission = [load_pin(source) for source in PINS]
    manifest = json.loads((capture / "manifest.json").read_bytes())
    receipts = {r["name"]: r for r in manifest["requests"]}
    require(len(receipts) == len(manifest["requests"]) <= 6 and
            manifest["elapsed_seconds"] < 120 and manifest["captured_bytes"] <= 2 * 1024**2
            and manifest["retrieved_science_payloads"] == 0, "capture limits/receipts")
    require(manifest["captured_bytes"] == sum(r.get("bytes", 0) for r in receipts.values()),
            "byte accounting error")

    def raw(name):
        receipt = receipts[name]
        data = (capture / (name + ".raw")).read_bytes()
        require(receipt["http"] == 200 and not receipt["failure"] and
                len(data) == receipt["bytes"] and hashlib.sha256(data).hexdigest() == receipt["sha256"],
                f"raw receipt mismatch: {name}")
        return data

    def rows(name):
        obj = json.loads(raw(name))
        require(obj["status"] == "COMPLETE" and len(obj["data"]) == receipts[name]["api_row_count"],
                f"incomplete API response: {name}")
        return obj

    a, e = l3(rows("caom9256"), 9256), l3(rows("caom1331"), 1331)
    groups = {r["obsid"] for r in e.values()}
    old = next(t for t in holdings["targets"] if t["id"] == "nasa-exoplanet-archive:TRAPPIST-1 e")
    require(groups == {r["obsid"] for r in old["visitRows"]}, "1331 group difference from P32")
    require(len({r["sha256"] for r in admission["visits"]}) == len(e), "P20 count mismatch")
    visit_doc = ET.fromstring(raw("visits1331"))
    require(visit_doc.attrib.get("id") == "1331", "unexpected visit XML")
    refs = {}
    for v in visit_doc.findall("visit"):
        n, visit = int(v.attrib["observation"]), int(v.attrib["visit"])
        require(v.findtext("target") == "TRAPPIST-1" and visit == 1 and n not in refs,
                "unexpected reference visit")
        refs[n] = {"observation": n, "visit": visit, "status": v.findtext("status"),
                   "apt_hours": str(dec(v.findtext("hours"))), "caom_group": e[n]["obsid"] if n in e else None,
                   "scheduled_start_ut": v.findtext("startTime"), "scheduled_end_ut": v.findtext("endTime")}
    ready_ref = sorted(n for n, v in refs.items() if v["status"] == "Archived" and n in e)
    require(set(ready_ref) == set(e), "CAOM observations lack archived visit confirmation")

    sci = rows("instrument9256")["data"]
    require(all(int(r["program"]) == 9256 for r in sci), "wrong instrument programme")
    by_obs = {}
    for n in sorted(a):
        s = [r for r in sci if int(r["observtn"]) == n and r["exp_type"] == "NRS_BRIGHTOBJ"]
        require(s and all((r["timesys"], r["filter"], r["grating"], r["subarray"], r["readpatt"])
                          == ("UTC", "CLEAR", "PRISM", "SUB512", "NRSRAPID") for r in s),
                f"unexpected 9256 configuration {n}")
        # Exploratory diagnostic after capture; grouping cannot count stages as exposures.
        parts = []
        for r in s:
            match = re.fullmatch(r"(jw\d+_\d+_\d+)-seg(\d+)_nrs1_(?:calints|x1dints)\.fits", r["filename"])
            if match and r["detector"] == "NRS1":
                parts.append((match[1], int(match[2]), tuple(r[k] for k in
                              ("expstart", "expend", "nints", "effexptm", "duration"))))
        exposures = {p[0] for p in parts}
        tuples = {p[2] for p in parts}
        segment_count = len({(p[0], p[1]) for p in parts})
        diagnostic = None
        if len(exposures) == len(tuples) == 1:
            t = next(iter(tuples))
            diagnostic = {"deduplicated_nrs1_exposure_filename_base": next(iter(exposures)),
                          "unique_nrs1_file_segments": segment_count,
                          "native_effexptm_seconds": t[3], "native_duration_seconds": t[4],
                          "metadata_times_utc_mjd": list(t[:2]),
                          "l3_caom_t_exptime_equals_segments_times_native_effexptm":
                          dec(a[n]["t_exptime"]) == segment_count * dec(t[3])}
        by_obs[n] = {"science_metadata_rows": len(s), "exploratory_segment_deduplication": diagnostic,
                     "native_detector_rows": dict(sorted(Counter(r["detector"] for r in s).items())),
                     "calibration_versions": sorted({r["cal_ver"] for r in s if r["cal_ver"]}),
                     "min_header_expstart_mjd_utc": min(r["expstart"] for r in s if r["expstart"] is not None),
                     "max_header_expend_mjd_utc": max(r["expend"] for r in s if r["expend"] is not None),
                     "setup": "NRS_BRIGHTOBJ CLEAR PRISM SUB512 NRSRAPID"}

    lead = {r["published_observation_number"]: r for r in previous["selected_6456_products_at_level_3"]}
    joint = []
    for prog in (6456, 9256):
        for v in sorted(previous[f"{prog}_visit_status"]["visits"], key=lambda x: x["observation_number"]):
            n = v["observation_number"]
            require(v["target"] == "TRAPPIST-1", "unexpected joint target")
            metadata = a.get(n) if prog == 9256 else lead.get(n)
            joint.append({"programme": prog, "observation": n, "visit": v["visit_number"],
                          "status": v["status"], "apt_hours": str(dec(v["reported_hours"])),
                          "caom_group": (metadata.get("obsid", metadata.get("mast_obsid_product_group_id"))
                                         if metadata else None),
                          "caom_catalogue_uri": (metadata.get("dataURL", metadata.get("data_uri"))
                                                 if metadata else None),
                          "caom_t_exptime_seconds_never_charged_hours": (
                              metadata.get("t_exptime", metadata.get("t_exptime_seconds_CAOM"))
                              if metadata else None),
                          "caom_start_end_mjd": (
                              [metadata.get("t_min", metadata.get("t_min_MJD")),
                               metadata.get("t_max", metadata.get("t_max_MJD"))] if metadata else None),
                          "instrument_keywords": by_obs.get(n) if prog == 9256 else None,
                          "scheduled_start_ut": v["start"], "scheduled_end_ut": v["end"],
                          "planet_event_midtimes_or_contacts": None})
    eligible_joint = [j for j in joint if j["status"] == "Archived"]
    require({j["observation"] for j in eligible_joint if j["programme"] == 9256} == set(a),
            "9256 archived status/CAOM set mismatch")

    repeat = [{"observations": list(pair), "apt_hours": str(sum(dec(refs[n]["apt_hours"]) for n in pair))}
              for pair in combinations(ready_ref, 2)]
    comparisons = []
    for j in eligible_joint:
        for pair in repeat:
            frac = dec(j["apt_hours"]) / dec(pair["apt_hours"]) - 1
            comparisons.append({"programme": j["programme"], "joint_observation": j["observation"],
                                "repeat_observations": pair["observations"], "joint_to_repeat_minus_one":
                                float(round(frac, 8)), "apt_charge_within_10pct": abs(frac) <= Decimal(".10")})
    positives = [x for x in comparisons if x["apt_charge_within_10pct"]]
    return {"protocol": "P-0039", "status": "unresolved_metadata_or_design", "inputs_sha256": PINS,
            "capture": manifest, "reference_status": [refs[n] for n in sorted(refs)], "joint_status": joint,
            "instrument_9256_exp_type_counts": dict(sorted(Counter(r["exp_type"] for r in sci).items())),
            "products_verified_metadata_only": {
                "9256": product_check(rows("products9256")["data"], 9256, a[min(a)]),
                "1331": product_check(rows("products1331")["data"], 1331, e[min(e)])},
            "cost": {"units": "APT charged visit-hours, as populated in STScI Visit Status; not actual elapsed",
                     "definition": APT_DOC, "frozen_relative_tolerance": .10,
                     "annual_or_telescope_allocation_is_not_a_substitute": True,
                     "repeat_pairs": repeat, "all_charge_screen_rows": comparisons,
                     "cost_only_candidate_count": len({(x["programme"], x["joint_observation"]) for x in positives}),
                     "cost_only_row_count": len(positives)},
            "design": {"archived_reference_count": len(ready_ref), "joint_status_archived_count": len(eligible_joint),
                       "reference_pair_options": len(repeat),
                       "optimistic_disjoint_block_ceiling": min(len(ready_ref)//2, len(eligible_joint)),
                       "required_block_floor": 3, "eligible_heldout_blocks": None,
                       "why_unresolved": ["actual b/e event midtimes, contacts and common baseline not verified",
                                          "full equivalence of exposure/masks/readout and close-epoch support not verified",
                                          "no independent validation arm beyond the four reference visits was admitted",
                                          "minimum disjoint-block floor cannot be reached in the frozen reference cohort"],
                       "gates": {"confirmed_charge_screen": "APT only", "empirical_superiority": "not tested",
                                 "holdout_lhs_accessed": False, "science_payloads_opened": False}}}


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("usage: python analysis/paired_readiness_p0039.py CAPTURE_DIR OUTPUT_JSON")
    data = analyze(Path(sys.argv[1]))
    Path(sys.argv[2]).write_text(json.dumps(data, indent=2, allow_nan=False) + "\n", encoding="utf-8", newline="\n")
    print(json.dumps({key: data["cost"][key] for key in ("cost_only_candidate_count", "cost_only_row_count")}
                     | data["design"]))
