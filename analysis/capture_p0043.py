"""Replayable metadata-only Phase II check for the two remaining P-0041 leads."""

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
from capture_p0041 import FORM_DATE, OBS_HEADER, overview_group, planets


ROOT = Path(__file__).resolve().parents[1]
DIR = ROOT / "runs/P-0043/capture"
RESULT = ROOT / "results/P-0043-reference-tail.json"
PINNED = "01d64de358a7837ce28b686573be65d2dea996dc461853fa00fa2aa9853242fb"
SCOPE = {2589: {6: 233644256, 7: 233637835}, 12492: {1: 367206511}}
URL = {
    "phase": "https://www.stsci.edu/jwst/phase2-public/{program}.pdf",
    "status": "https://www.stsci.edu/jwst-program-info/visits/?download=&program={program}",
    "identity": "https://www.stsci.edu/jwst-program-info/program/?program={program}",
}
WALL, CAP = 120, 340_000
COMBINED_LABEL = re.compile(r"\bTRAPPIST[\s_-]*1[\s_-]*([b-i](?:\s*\+\s*[b-i]\??)+)", re.I)


def sha(b):
    return hashlib.sha256(b).hexdigest()


def dump(path, doc):
    path.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n",
                    encoding="utf-8", newline="\n")


def previous():
    raw = (ROOT / "results/P-0041-e-reference.json").read_bytes()
    if sha(raw) != PINNED:
        raise ValueError("P-0041 result bytes drifted from frozen pin")
    doc = json.loads(raw)
    rows = {r["caom_group"]: r for r in doc["catalogue_candidates"]
            if (r["programme"] in SCOPE and r["observation"] in SCOPE[r["programme"]])}
    for program, obs in SCOPE.items():
        for n, group in obs.items():
            row = rows[group]
            if (row["programme"], row["observation"]) != (program, n):
                raise ValueError("pinned catalogue group and observing identity disagree")
    return rows


def raw(record):
    if not record or record["failure"]:
        return None
    data = (DIR / (record["name"] + ".raw")).read_bytes()
    if len(data) != record["bytes"] or sha(data) != record["sha256"]:
        raise ValueError(f'{record["name"]}: recorded raw digest mismatch')
    return data


def phase(record, program):
    data = raw(record)
    if data is None:
        return {"programme": program, "readable": False, "error": record["failure"] if record else "not_requested",
                "mappings": {}}
    try:
        pdf = PdfReader(BytesIO(data), strict=False)
        # Match only Phase II design labels and setup fields. Never follow links.
        pages = [page.extract_text() or "" for page in pdf.pages]
    except Exception as exc:
        return {"programme": program, "readable": False, "error": type(exc).__name__, "mappings": {}}
    mappings = {}
    for obs in sorted(SCOPE[program]):
        labels, page_numbers, set_up = set(), set(), set()
        for i, text in enumerate(pages, 1):
            headers = [m for m in OBS_HEADER.finditer(text)
                       if int(m[1]) == program and int(m[2]) == obs]
            if not headers:
                continue
            page_numbers.add(i)
            for h in headers:
                if label := h[3]:
                    labels.add(FORM_DATE.sub("", label.strip()))
            set_up.update(term for term in ("PRISM", "CLEAR", "S1600A1", "SUB512", "NRSRAPID")
                          if re.search(r"\b" + term + r"\b", text))
        pl = set(planets("\n".join(sorted(labels))))
        for label in labels:
            for mult in COMBINED_LABEL.finditer(label):
                pl.update(x.strip().lower() for x in mult[1].split("+"))
        pl = sorted(pl)
        witness = "observation label" if pl else None
        witness_pages = sorted(page_numbers) if pl else []
        if not pl and (folder := overview_group(pages, obs)):
            pl = [folder[0]]
            witness = "explicit planet folder and numbered observation row"
            witness_pages = [folder[1]]
        e_label = any("transit" in x.lower() and planets(x) == ["e"] for x in labels)
        role = ("documented_e_only_intent" if e_label and pl == ["e"]
                else "documented_other_planet_or_mixed_intent" if pl and pl != ["e"]
                else "unresolved_observing_intent")
        mappings[str(obs)] = {
            "observation": obs, "exact_numbered_design_pages": sorted(page_numbers),
            "observation_labels": sorted(labels), "planned_setup_keywords": sorted(set_up),
            "planet_labels": pl, "tentative_label_tokens": [x for x in pl if x.endswith("?")],
            "role_witness": witness, "role_witness_pages": witness_pages,
            "role": role,
        }
    return {"programme": program, "readable": True, "page_count": len(pages), "error": None, "mappings": mappings}


def parse_status(record, program):
    data = raw(record)
    if data is None:
        return None
    try:
        doc = ET.fromstring(data)
        if doc.attrib.get("id") != str(program):
            raise ValueError("nonmatching programme identifier")
        return [{"observation": int(v.attrib["observation"]), "visit": int(v.attrib["visit"]),
                 "status": v.findtext("status"), "apt_hours": v.findtext("hours"),
                 "scheduled_start_ut": v.findtext("startTime"), "scheduled_end_ut": v.findtext("endTime")}
                for v in doc.findall("visit") if int(v.attrib["observation"]) in SCOPE[program]]
    except (ET.ParseError, KeyError, ValueError):
        return None


def parse_identity(record, program):
    data = raw(record)
    if data is None:
        return None
    text = data.decode("utf-8", errors="replace")
    title = re.search(r"<title[^>]*>\s*([^<>]+)\s*</title>", text, re.I)
    return {"programme": program, "html_page_title": title[1].strip() if title else None,
            "claim_scope": "programme landing page only; no per-observation role inferred"}


def local_result(manifest):
    prior = previous()
    index = {x["name"]: x for x in manifest["requests"]}
    programmes = []
    rows = []
    for p, candidates in SCOPE.items():
        info = phase(index.get(f"phase_{p}"), p)
        status = parse_status(index.get(f"status_{p}"), p)
        programs = {"programme": p, "phase_ii": info, "visit_status": status,
                    "programme_identity": parse_identity(index.get(f"identity_{p}"), p)}
        programmes.append(programs)
        for o, group in candidates.items():
            detail = info["mappings"].get(str(o))
            tracked_status = [r for r in (status or []) if r["observation"] == o] or None
            role = detail["role"] if detail else "unresolved_official_identity"
            rows.append({"programme": p, "observation": o, "caom_group": group,
                         "catalogue_id": prior[group]["archive_id"], "catalogue_uri": prior[group]["catalogue_uri"],
                         "programme_design_role": role, "numbered_design": detail,
                         "visit_status_evidence": tracked_status,
                         "actual_planet_contacts": None, "compatible_off_transit_support": None,
                         "equal_charge_confirmed": None, "independent_validation": None,
                         "admitted": False})
    return {"protocol": "P-0043", "input_p0041_sha256": PINNED,
            "status": "no_admitted_extension_in_scope", "capture": manifest,
            "programme_source_reviews": programmes, "candidate_groups": rows,
            "purpose_counts": dict(sorted(Counter(r["programme_design_role"] for r in rows).items())),
            "admitted_reference_visits": 4, "optimistic_disjoint_block_ceiling": 2,
            "science_payloads_opened": False, "lhs_1140_b_accessed": False,
            "empirical_superiority": "not tested"}


def finish(manifest):
    result = local_result(manifest)
    dump(RESULT, result)
    print(json.dumps({"status": result["status"], "requests": len(manifest["requests"]),
                      "captured_bytes": manifest["captured_bytes"], "elapsed_seconds": manifest["elapsed_seconds"],
                      "purpose_counts": result["purpose_counts"]}))


def run():
    previous()
    DIR.mkdir(parents=True, exist_ok=False)
    start = time.monotonic()
    manifest = {"protocol": "P-0043", "requests": [], "skipped": [], "request_cap": 4,
                "per_transfer_byte_cap": CAP, "wall_cap_seconds": WALL, "python": sys.version.split()[0],
                "pypdf": importlib.metadata.version("pypdf"), "retrieved_science_payloads": 0}

    def request(kind, program):
        name, url = f"{kind}_{program}", URL[kind].format(program=program)
        remaining = WALL - (time.monotonic() - start) - 0.8
        r = {"name": name, "url": url, "method": "GET", "request": None,
             "utc": dt.datetime.now(dt.timezone.utc).isoformat(), "http": None, "bytes": 0, "failure": None}
        if remaining <= 1 or len(manifest["requests"]) >= 4:
            r["failure"] = "hard_capture_budget"
            manifest["skipped"].append(r)
            return r
        before = time.monotonic()
        manifest["requests"].append(r)
        out = DIR / f"{name}.raw"
        try:
            proc = subprocess.run([sys.executable, __file__, "--worker", url, str(out)],
                                  check=True, text=True, capture_output=True, timeout=min(20, remaining))
            r.update(json.loads(proc.stdout))
        except subprocess.TimeoutExpired:
            r["failure"] = "hard_request_deadline"
        except (ValueError, subprocess.CalledProcessError) as exc:
            r["failure"] = type(exc).__name__
        r["elapsed_seconds"] = round(time.monotonic() - before, 5)
        if out.exists() and not r["bytes"]:
            blob = out.read_bytes()
            r.update(bytes=len(blob), sha256=sha(blob))
        return r

    sources = {p: request("phase", p) for p in SCOPE}
    for p, r in sources.items():
        details = phase(r, p)
        if any(o["role"] == "documented_e_only_intent" for o in details["mappings"].values()):
            request("status", p)
        elif not details["readable"] or any(not o["exact_numbered_design_pages"]
                                            for o in details["mappings"].values()):
            request("identity", p)
        else:
            manifest["skipped"].append({"programme": p,
                                        "reason": "numbered Phase II visit design available; no explicit e-only label"})
    manifest["captured_bytes"] = sum(r["bytes"] for r in manifest["requests"])
    manifest["elapsed_seconds"] = round(time.monotonic() - start, 5)
    dump(DIR / "manifest.json", manifest)
    finish(manifest)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--replay", action="store_true")
    parser.add_argument("--worker", nargs=2, metavar=("URL", "FILE"))
    args = parser.parse_args()
    if args.worker:
        url, destination = args.worker
        allowable = {template.format(program=p): DIR / f"{kind}_{p}.raw"
                     for p in SCOPE for kind, template in URL.items()}
        if url not in allowable or Path(destination).resolve() != allowable[url].resolve():
            raise SystemExit("unregistered endpoint or path")
        capped_response_worker(url, "-", destination)
    elif args.replay:
        finish(json.loads((DIR / "manifest.json").read_bytes()))
    else:
        run()


if __name__ == "__main__":
    main()
