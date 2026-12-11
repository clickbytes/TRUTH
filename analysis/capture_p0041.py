"""Bounded public archive metadata and official Phase II design audit, P-0041."""

import argparse
from collections import Counter
import datetime as dt
import hashlib
import importlib.metadata
from io import BytesIO
import json
from pathlib import Path
import re
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

from pypdf import PdfReader
from capture_p0039 import worker as capped_response_worker


ROOT = Path(__file__).resolve().parents[1]
DIR = ROOT / "runs/P-0041/capture"
OUT = ROOT / "results/P-0041-e-reference.json"
PINNED = "3bea7de56273876ed500f4a99805ece0aa9e6b2473aede943cf298485356afed"
API = "https://mast.stsci.edu/api/v0/invoke"
PHASE = "https://www.stsci.edu/jwst/phase2-public/{program}.pdf"
VISITS = "https://www.stsci.edu/jwst-program-info/visits/?download=&program={program}"
WALL, BYTES, REQUESTS = 120, 340_000, 6
EXCLUDED = {1331, 6456, 9256}
ALIASES = ["TRAPPIST-1", "TRAPPIST-1 E", "TRAPPIST-1e"]
HOST = re.compile(r"TRAPPIST[\s_-]*1(?:[\s_-]*([b-h]))?", re.I)
EVENT = re.compile(r"\bTRAPPIST[\s_-]*1[\s_-]*([b-h])\b", re.I)
SHORT_EVENT = re.compile(r"\bPlanet\s+([b-h])\b", re.I)
OBS_HEADER = re.compile(r"(?m)^[ \t]*(?:JWST )?Proposal\s+(\d+),?\s*(?:-|\s)\s*Observation\s+(\d+)(?:\s*:\s*([^\r\n]+))?", re.I)
FORM_DATE = re.compile(r"\s+(?:Mon|Tue|Wed|Thu|Fri|Sat|Sun)\s+[A-Z][a-z]{2}\s+\d+\b.*$")


def digest(b):
    return hashlib.sha256(b).hexdigest()


def write(path, data):
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n",
                    encoding="utf-8", newline="\n")


def caom(wild=False):
    columns = ("obsid,obs_collection,proposal_id,obs_id,target_name,instrument_name,filters,"
               "dataproduct_type,calib_level,dataRights,t_exptime,t_min,t_max,"
               "provenance_name,obs_title,dataURL")
    filters = [
        {"paramName": "obs_collection", "values": ["JWST"]},
        {"paramName": "calib_level", "values": ["3"]},
        {"paramName": "instrument_name", "values": ["NIRSPEC/SLIT"]},
        {"paramName": "target_name", "values": [],
         "freeText": "TRAPPIST%1%"} if wild else {"paramName": "target_name", "values": ALIASES},
    ]
    return {"service": "Mast.Caom.Filtered", "format": "json", "pagesize": 1000, "page": 1,
            "removenullcolumns": False, "params": {"columns": columns, "filters": filters}}


def check_input():
    if digest((ROOT / "results/P-0039-readiness.json").read_bytes()) != PINNED:
        raise ValueError("P-0039 input bytes differ from registered hash")


def accepted(row):
    host = HOST.fullmatch(str(row.get("target_name", "")).strip())
    if host is None:
        return "identity"
    if row.get("obs_collection") != "JWST" or str(row.get("calib_level")) != "3":
        return "collection_level"
    if row.get("instrument_name") != "NIRSPEC/SLIT" or row.get("filters") != "CLEAR;PRISM":
        return "instrument_or_passband"
    if row.get("dataRights") != "PUBLIC" or str(row.get("dataproduct_type")).lower() != "timeseries":
        return "rights_or_product_type"
    program, group = str(row.get("proposal_id")), str(row.get("obsid"))
    if not program.isdecimal() or not group.isdecimal():
        return "identity"
    obsid = str(row.get("obs_id")).lower()
    obs = re.match(fr"jw{int(program):05d}-o(\d{{3}})(?:_|$)", obsid)
    if obs is None:
        return "observation_id"
    aperture = re.search(r"s\d{4}a\d", obsid)
    subarray = re.search(r"sub\d+[a-z]?", obsid)
    if (aperture and aperture[0] != "s1600a1") or (subarray and subarray[0] != "sub512"):
        return "aperture_or_subarray"
    if not str(row.get("dataURL")).startswith("mast:JWST/product/"):
        return "catalogue_product_uri"
    return {
        "programme": int(program), "observation": int(obs[1]), "caom_group": int(group),
        "archive_id": row["obs_id"], "target_label": row["target_name"], "filters": row["filters"],
        "instrument": row["instrument_name"], "public_rights": row["dataRights"],
        "catalogue_uri": row["dataURL"], "proposal_title": row.get("obs_title"),
        "aperture_in_catalogue_id": aperture[0].upper() if aperture else None,
        "subarray_in_catalogue_id": subarray[0].upper() if subarray else None,
        "start_end_mjd": [row.get("t_min"), row.get("t_max")],
        "caom_t_exptime_seconds_never_charged_hours": row.get("t_exptime"),
    }


def raw(record):
    if not record or record["failure"]:
        return None
    data = (DIR / (record["name"] + ".raw")).read_bytes()
    if len(data) != record["bytes"] or digest(data) != record["sha256"]:
        raise ValueError("Raw replay mismatch: " + record["name"])
    return data


def candidates(records):
    dedup, excluded = {}, Counter()
    for r in records:
        if not r["name"].startswith("caom_"):
            continue
        data = raw(r)
        if data is None:
            continue
        for row in json.loads(data)["data"]:
            projected = accepted(row)
            if isinstance(projected, str):
                excluded[projected] += 1
                continue
            key = projected["caom_group"]
            if key not in dedup:
                dedup[key] = dict(projected, capture_queries=[r["name"]])
            else:
                dedup[key]["capture_queries"].append(r["name"])
    return sorted(dedup.values(), key=lambda r: (r["programme"], r["observation"], r["caom_group"])), dict(excluded)


def planets(value):
    return sorted({m[1].lower() for pattern in (EVENT, SHORT_EVENT) for m in pattern.finditer(value)})


def overview_group(pages, obs):
    """Only explicit planet-folder followed by numbered TRAPPIST-1 table rows."""
    for i, text in enumerate(pages[:3], 1):
        lines = text.splitlines()
        for j, line in enumerate(lines):
            folder = EVENT.fullmatch(line.strip())
            if not folder:
                continue
            for entry in lines[j + 1:]:
                row = re.fullmatch(r"\s*(\d+)\s+.*NIRSpec Bright Object Time Series.*TRAPPIST-1\s*", entry)
                if row is None:
                    break
                if int(row[1]) == obs:
                    return folder[1].lower(), i
    return None


def copy_design_scope(pages, program, labels):
    """Link an explicit WOPR COPY label only if a unique original and single-planet design are stated."""
    copies = [m[1] for label in labels if (m := re.fullmatch(r"(.+?)\s*-\s*WOPR COPY", label, re.I))]
    if len(copies) != 1:
        return None
    original_hits, scope_hits = [], []
    for i, text in enumerate(pages, 1):
        for h in OBS_HEADER.finditer(text):
            if int(h[1]) == program and h[3] and FORM_DATE.sub("", h[3].strip()) == copies[0]:
                original_hits.append((int(h[2]), i))
        if i <= 3:
            scope = re.search(r"We will observe [^.]{0,100}? primary transits of the terrestrial planet "
                              r"TRAPPIST[\s_-]*1[\s_-]*([b-h])\b", text, re.I)
            if scope:
                scope_hits.append((scope[1].lower(), i))
    if len(original_hits) == len(scope_hits) == 1:
        return (*scope_hits[0], *original_hits[0])
    return None


def design(record, program, rows):
    data = raw(record)
    if data is None:
        return {"programme": program, "readable": False, "observations": [], "error": record["failure"]}
    try:
        pdf = PdfReader(BytesIO(data), strict=False)
        # Phase II content is planned observing design; no science product URL is followed.
        pages = [page.extract_text() or "" for page in pdf.pages]
    except Exception as exc:
        return {"programme": program, "readable": False, "observations": [], "error": type(exc).__name__}
    out = []
    for obs in sorted({r["observation"] for r in rows}):
        labels, page_nums, readouts, setups_seen = [], set(), set(), set()
        for i, text in enumerate(pages, 1):
            headers = [m for m in OBS_HEADER.finditer(text)
                       if int(m[1]) == program and int(m[2]) == obs]
            if not headers:
                continue
            page_nums.add(i)
            labels.extend(FORM_DATE.sub("", m[3].strip()) for m in headers if m[3] and m[3].strip())
            modes = tuple(x for x in ("PRISM", "CLEAR", "S1600A1", "SUB512", "NRSRAPID")
                          if re.search(r"\b" + x + r"\b", text))
            setups_seen.update(modes)
            readouts.update(re.findall(r"\bNRS(?:RAPID|IRS2RAPID|IRS2|)\b", text))
        pl = planets("\n".join(labels))
        label_supports_e = any("transit" in x.lower() and planets(x) == ["e"] for x in labels)
        source = {"kind": "explicit_observation_label", "pages": sorted(page_nums)} if pl else None
        if not pl and (folder := overview_group(pages, obs)):
            pl = [folder[0]]
            source = {"kind": "explicit_planet_folder_with_observation_row", "pages": [folder[1]]}
        if not pl and (scope := copy_design_scope(pages, program, labels)):
            pl = [scope[0]]
            source = {"kind": "explicit_design_scope_and_unique_original_visit_of_wopr_copy",
                      "pages": [scope[1], scope[3]], "original_observation": scope[2]}
        # An admissible e-only mapping is not inferred from a proposal title.
        role = ("explicit_e_transit_visit_label" if label_supports_e and pl == ["e"]
                else "explicit_other_or_mixed_planet_label" if pl and pl != ["e"]
                else "unresolved_per_observation_role")
        out.append({"observation": obs, "phase_pages": sorted(page_nums),
                    "observation_labels": sorted(set(labels)), "planet_labels": pl, "design_role_source": source,
                    "planned_setup_keywords": sorted(setups_seen), "planned_readout_patterns": sorted(readouts),
                    "role": role, "actual_event_contacts": None, "compatible_off_transit_support": None})
    return {"programme": program, "readable": True, "page_count": len(pages),
            "observations": out, "error": None}


def visit_status(record, program):
    data = raw(record)
    if data is None:
        return []
    try:
        rest = ET.fromstring(data)
        if rest.attrib["id"] != str(program):
            raise ValueError("unexpected programme in visit-status response")
        return [{"observation": int(v.attrib["observation"]), "visit": int(v.attrib["visit"]),
                 "status": v.findtext("status"), "apt_hours": v.findtext("hours"),
                 "scheduled_start_ut": v.findtext("startTime"), "scheduled_end_ut": v.findtext("endTime")}
                for v in rest.findall("visit")]
    except (ET.ParseError, KeyError, ValueError):
        return []


def local_result(manifest):
    rows, rejects = candidates(manifest["requests"])
    by_prog = {p: [r for r in rows if r["programme"] == p] for p in {r["programme"] for r in rows}}
    new = sorted(set(by_prog) - EXCLUDED)
    phase = [design(r, int(r["name"].split("_")[1]), by_prog[int(r["name"].split("_")[1])])
             for r in manifest["requests"] if r["name"].startswith("phase_")]
    documented = [{"programme": p["programme"], **o, "admitted": False,
                   "missing_for_admission": ["actual event timing and compatible off-transit support",
                                             "equivalent execution lineage/readout not verified"]}
                  for p in phase for o in p["observations"] if o["role"] == "explicit_e_transit_visit_label"]
    status_record = next((r for r in manifest["requests"] if r["name"].startswith("status_")), None)
    checked_status = ({"programme": (program := int(status_record["name"].split("_")[1])),
                       "visits": visit_status(status_record, program)} if status_record else None)
    return {
        "protocol": "P-0041", "status": "no_admitted_extension_in_scope",
        "input_p0039_sha256": PINNED,
        "capture": manifest, "programme_ids_in_catalogue_filter": sorted(by_prog),
        "programme_ids_for_phase_review_in_numeric_order": new[:3], "new_candidate_programme_ids": new,
        "catalogue_candidates": rows, "out_of_scope_catalogue_occurrence_counts_across_queries": rejects,
        "phase_ii_reviews": phase, "documented_e_only_not_admitted": documented,
        "visit_status": checked_status, "admitted_extension": [],
        "total_admitted_reference_visits": 4, "optimistic_reference_block_ceiling": 2,
        "coverage": "This is the registered bounded search only, not a complete archive census.",
        "limits": ["The CAOM catalogue is not retrieval of a data product.",
                   "Phase II per-observation roles are plans, not proof of actual events or contact times.",
                   "Catalogue time and t_exptime are not APT charged hours.",
                   "No independent full equivalent-visit readiness validation follows."],
        "gates": {"science_payloads_opened": False, "lhs_1140_b_accessed": False,
                  "empirical_superiority": "not tested"},
    }


def persist(manifest):
    write(DIR / "manifest.json", manifest)
    result = local_result(manifest)
    write(OUT, result)
    print(json.dumps({"status": result["status"], "requests": len(manifest["requests"]),
                      "captured_bytes": manifest["captured_bytes"], "elapsed_seconds": manifest["elapsed_seconds"],
                      "catalogue_candidates": len(result["catalogue_candidates"]),
                      "new_programmes": result["new_candidate_programme_ids"],
                      "phase_ii": [(x["programme"], x["readable"]) for x in result["phase_ii_reviews"]],
                      "documented_not_admitted": len(result["documented_e_only_not_admitted"])}))


def run():
    check_input()
    DIR.mkdir(parents=True, exist_ok=False)
    clock = time.monotonic()
    manifest = {"protocol": "P-0041", "python": sys.version.split()[0],
                "pypdf": importlib.metadata.version("pypdf"), "request_cap": REQUESTS,
                "per_transfer_byte_cap": BYTES, "wall_cap_seconds": WALL, "requests": [], "skipped": []}

    def capture(name, url, data=None, soft_cap=18):
        remaining = WALL - (time.monotonic() - clock) - 0.8
        if remaining <= 1 or len(manifest["requests"]) >= REQUESTS:
            manifest["skipped"].append({"name": name, "reason": "hard capture budget"})
            return None
        started = time.monotonic()
        r = {"name": name, "url": url, "request": data, "utc": dt.datetime.now(dt.timezone.utc).isoformat(),
             "http": None, "bytes": 0, "failure": None}
        manifest["requests"].append(r)
        destination = DIR / (name + ".raw")
        argv = [sys.executable, __file__, "--worker", url,
                json.dumps(data, separators=(",", ":")) if data else "-", str(destination)]
        try:
            response = subprocess.run(argv, check=True, text=True, capture_output=True,
                                      timeout=min(remaining, soft_cap))
            r.update(json.loads(response.stdout))
        except subprocess.TimeoutExpired:
            r["failure"] = "hard_request_deadline"
        except (ValueError, subprocess.CalledProcessError) as exc:
            r["failure"] = type(exc).__name__
        r["elapsed_seconds"] = round(time.monotonic() - started, 5)
        if destination.is_file() and not r["bytes"]:
            blob = destination.read_bytes()
            r.update(bytes=len(blob), sha256=digest(blob))
        if data and not r["failure"]:
            try:
                response = json.loads(raw(r))
                r["api_status"] = response.get("status")
                r["api_row_count"] = len(response["data"])
                r["advertised_counts"] = {k: v for k, v in response.items()
                                          if re.search(r"count|total|paging", k, re.I)}
            except (ValueError, KeyError, AttributeError, TypeError):
                r["failure"] = "unexpected_metadata_response"
        return r

    capture("caom_exact", API, caom())
    capture("caom_wildcard", API, caom(True))
    rows, _ = candidates(manifest["requests"])
    reviewed = []
    for program in sorted({r["programme"] for r in rows} - EXCLUDED)[:3]:
        r = capture(f"phase_{program}", PHASE.format(program=program), soft_cap=17)
        if r:
            reviewed.append(design(r, program, [row for row in rows if row["programme"] == program]))
    for p in reviewed:
        if any(o["role"] == "explicit_e_transit_visit_label" for o in p["observations"]):
            program = p["programme"]
            capture(f"status_{program}", VISITS.format(program=program), soft_cap=14)
            break
    manifest["elapsed_seconds"] = round(time.monotonic() - clock, 5)
    manifest["captured_bytes"] = sum(r["bytes"] for r in manifest["requests"])
    manifest["retrieved_science_payloads"] = 0
    persist(manifest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--replay", action="store_true")
    parser.add_argument("--worker", nargs=3, metavar=("URL", "QUERY", "FILE"))
    opts = parser.parse_args()
    if opts.worker:
        url, request, filename = opts.worker
        is_mast = url == API and request in {
            json.dumps(caom(), separators=(",", ":")), json.dumps(caom(True), separators=(",", ":")),
        }
        is_stsci = request == "-" and (
            re.fullmatch(re.escape(PHASE).replace(re.escape("{program}"), r"\d{4,5}"), url) or
            re.fullmatch(re.escape(VISITS).replace(re.escape("{program}"), r"\d{4,5}"), url))
        if not (is_mast or is_stsci) or Path(filename).parent.resolve() != DIR.resolve():
            raise SystemExit("unregistered endpoint/request/local capture path")
        capped_response_worker(url, request, filename)
    elif opts.replay:
        check_input()
        persist(json.loads((DIR / "manifest.json").read_bytes()))
    else:
        run()


if __name__ == "__main__":
    main()
