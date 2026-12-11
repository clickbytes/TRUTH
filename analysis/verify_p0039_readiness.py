"""Verify the compact P-0039 result using only checked-in files.

The test checks internal consistency and the three frozen input hashes. It
does not attest raw response bytes when the local capture is absent.
"""

from datetime import datetime
from decimal import Decimal
from hashlib import sha256
from itertools import combinations
import json
from pathlib import Path
import re
from urllib.parse import urlparse


ROOT = Path(__file__).resolve().parents[1]
RESULT = "results/P-0039-readiness.json"
P0037 = "results/P-0037-mast-metadata.json"
P0032 = "results/archive-holdings/P-0032/catalog.json"
P0020 = "results/P-0020-transit-admission.json"
CAPTURE_ORDER = (
    "caom9256", "instrument9256", "visits1331",
    "caom1331", "products9256", "products1331",
)


def check(condition, message):
    if not condition:
        raise ValueError(message)


def load(relative):
    return json.loads((ROOT / relative).read_bytes())


def as_decimal(value):
    return Decimal(str(value))


def unit(programme, row):
    return programme, row["observation"], row["visit"]


def hashes(doc):
    declared = doc["inputs_sha256"]
    check(set(declared) == {P0037, P0032, P0020}, "frozen input set")
    protocol = (ROOT / "protocols/P-0039.md").read_text(encoding="utf-8")
    for path, digest in declared.items():
        check(f"`{digest}` for `{path}`" in protocol, f"unregistered input: {path}")
        check(sha256((ROOT / path).read_bytes()).hexdigest() == digest, f"input drift: {path}")


def receipts(doc):
    cap = doc["capture"]
    records = cap["requests"]
    check(cap["protocol"] == "P-0039", "capture protocol")
    check(0 < cap["elapsed_seconds"] <= cap["max_seconds"] == 120, "wall time cap")
    check(tuple(row["name"] for row in records) == CAPTURE_ORDER, "capture request order")
    check(sum(row["bytes"] for row in records) == cap["captured_bytes"] <= 2 * 1024**2,
          "aggregate byte accounting")
    check(cap["retrieved_science_payloads"] == 0, "capture recorded science payload")
    expected_rows = {
        "caom9256": 39, "instrument9256": 179, "caom1331": 12,
        "products9256": 61, "products1331": 61,
    }
    timestamps = []
    elapsed = 0.0
    for record in records:
        parsed = urlparse(record["url"])
        check(parsed.scheme == "https" and parsed.hostname in {"mast.stsci.edu", "www.stsci.edu"},
              "unexpected capture host")
        name = record["name"]
        check(record["http"] == 200 and record["failure"] is None, f"failed receipt: {name}")
        check(re.fullmatch(r"[a-f0-9]{64}", record["sha256"]), f"malformed digest: {name}")
        check(0 < record["bytes"] <= cap["max_bytes_each"], f"response byte cap: {name}")
        check(record["elapsed_seconds"] > 0, f"nonpositive duration: {name}")
        elapsed += record["elapsed_seconds"]
        timestamps.append(datetime.fromisoformat(record["utc"]))
        if name == "visits1331":
            check(parsed.path == "/jwst-program-info/visits/" and
                  "program=1331" in parsed.query and record["request"] is None,
                  "wrong visit-status metadata endpoint")
        else:
            check(record["api_status"] == "COMPLETE" and record["api_row_count"] == expected_rows[name],
                  f"unexpected API row count/status: {name}")
            check(parsed.path == "/api/v0/invoke" and not parsed.query and
                  record["request"]["service"] in {
                      "Mast.Caom.Filtered", "Mast.Jwst.Filtered.Nirspec", "Mast.Caom.Products",
                  }, f"unregistered service: {name}")
    check(timestamps == sorted(set(timestamps)) and all(t.utcoffset().total_seconds() == 0
                                                       for t in timestamps), "capture UTC order")
    check(elapsed <= cap["elapsed_seconds"] + 0.0003, "per-call elapsed exceeds wall time")


def statuses(doc):
    published = load(P0037)
    declared = {}
    for programme in (6456, 9256):
        for row in published[f"{programme}_visit_status"]["visits"]:
            key = programme, row["observation_number"], row["visit_number"]
            declared[key] = row["status"], as_decimal(row["reported_hours"]), row["start"], row["end"]
    joints = {}
    for row in doc["joint_status"]:
        key = unit(row["programme"], row)
        check(key not in joints, f"duplicate joint visit: {key}")
        joints[key] = row
        actual = (row["status"], as_decimal(row["apt_hours"]),
                  row["scheduled_start_ut"], row["scheduled_end_ut"])
        check(declared.get(key) == actual, f"status/charge differs from P-0037: {key}")
        check(row["planet_event_midtimes_or_contacts"] is None, f"unverified planet events: {key}")
        if row["status"] != "Archived":
            check(row["caom_group"] is None and row["instrument_keywords"] is None,
                  f"nonarchived programme visit is linked to products: {key}")
    check(set(joints) == set(declared), "missing P-0037 visit-status entries")

    reference = {}
    for row in doc["reference_status"]:
        key = unit(1331, row)
        check(key not in reference, f"duplicate reference visit: {key}")
        reference[key] = row
    expected_obs = {1, 2, 3, 104}
    holdings = load(P0032)
    trappist = next(row for row in holdings["targets"] if row["id"].endswith(":TRAPPIST-1 e"))
    archive_group = {}
    for row in trappist["visitRows"]:
        obs = re.search(r"-o(\d{3})", row["obs_id"])
        check(obs is not None, "malformed P-0032 observation ID")
        archive_group[int(obs[1])] = row["obsid"]
    check(set(archive_group) == expected_obs, "unexpected P-0032 reference cohort")
    check(set(reference) == {(1331, i, 1) for i in expected_obs | {4}}, "unexpected 1331 visit set")
    for key, row in reference.items():
        check(row["caom_group"] == archive_group.get(key[1]), f"reference group mismatch: {key}")
        expected_status = "Archived" if key[1] in expected_obs else "Skipped"
        check(row["status"] == expected_status, f"reference status mismatch: {key}")
        check(as_decimal(row["apt_hours"]) == Decimal("5.65"), "nonuniform reported charge")
    return reference, joints


def disjoint_maximum(options):
    groups = {}
    for joint, pair in options:
        groups.setdefault(joint, []).append(set(pair))
    choices = tuple(groups.values())

    def search(index, used):
        if index == len(choices):
            return 0
        return max([search(index + 1, used)] + [
            1 + search(index + 1, used | pair) for pair in choices[index] if not pair & used
        ])

    return search(0, set())


def costs_and_design(doc, reference, joints):
    keep = {key[1]: as_decimal(row["apt_hours"]) for key, row in reference.items()
            if row["status"] == "Archived"}
    expected = {p: keep[p[0]] + keep[p[1]] for p in combinations(sorted(keep), 2)}
    cost = doc["cost"]
    check(cost["definition"] == "https://www.stsci.edu/public/help/visit-help-JWST.html",
          "reference for APT charge semantics")
    check(cost["annual_or_telescope_allocation_is_not_a_substitute"] is True,
          "incompatible allocation accepted as charge")
    check(as_decimal(cost["frozen_relative_tolerance"]) == Decimal("0.10"), "charge threshold changed")
    reported_pairs = cost["repeat_pairs"]
    actual = {tuple(row["observations"]): as_decimal(row["apt_hours"]) for row in reported_pairs}
    check(actual == expected and len(reported_pairs) == len(expected) == 6, "repeat-arm options/charges")
    archived = {(key[0], key[1]): as_decimal(row["apt_hours"]) for key, row in joints.items()
                if row["status"] == "Archived"}
    all_options = {(k, pair) for k in archived for pair in expected}
    passed, visited = set(), set()
    for row in cost["all_charge_screen_rows"]:
        key = (row["programme"], row["joint_observation"]), tuple(row["repeat_observations"])
        check(key in all_options and key not in visited, f"unexpected/duplicate charge-screen row: {key}")
        visited.add(key)
        ratio = archived[key[0]] / expected[key[1]] - 1
        check(abs(as_decimal(row["joint_to_repeat_minus_one"]) - ratio) <= Decimal("5.0001e-9"),
              f"charge ratio differs from source hours: {key}")
        acceptable = abs(ratio) <= Decimal("0.10")
        check(row["apt_charge_within_10pct"] is acceptable, f"charge flag mismatch: {key}")
        if acceptable:
            passed.add(key)
    check(visited == all_options and len(visited) == 84, "incomplete charge cross product")
    compatible = {k for k, _ in passed}
    check(compatible == {(6456, 1), (6456, 15), (9256, 9), (9256, 10), (9256, 12), (9256, 13)},
          "matched candidate tuple set")
    check(len(compatible) == cost["cost_only_candidate_count"] and
          len(passed) == cost["cost_only_row_count"] == 36, "reported charge-screen counts")

    ceiling = disjoint_maximum(passed)
    design = doc["design"]
    check(design["archived_reference_count"] == len(keep) == 4 and
          design["joint_status_archived_count"] == len(archived) == 14 and
          design["reference_pair_options"] == len(expected), "design cohort accounting")
    check(ceiling == design["optimistic_disjoint_block_ceiling"] == 2 and
          design["required_block_floor"] == 3 and design["eligible_heldout_blocks"] is None,
          "disjoint ceiling/floor")
    check(doc["status"] == "unresolved_metadata_or_design", "ineligible design was promoted")
    gates = design["gates"]
    check(gates["confirmed_charge_screen"] == "APT only" and gates["empirical_superiority"] == "not tested"
          and gates["holdout_lhs_accessed"] is False and gates["science_payloads_opened"] is False,
          "evidence boundary changed")
    return len(passed), ceiling


def instrument_and_products(doc, reference, joints):
    archived9256 = {k[1]: row for k, row in joints.items() if k[0] == 9256 and row["status"] == "Archived"}
    check(set(archived9256) == set(range(6, 14)), "missing/extra 9256 archived observations")
    groups = {r["caom_group"] for r in archived9256.values()}
    uris = {r["caom_catalogue_uri"] for r in archived9256.values()}
    check(None not in groups and len(groups) == len(uris) == 8, "missing or repeated 9256 groups")
    instrument_count = doc["instrument_9256_exp_type_counts"]
    check(instrument_count == {"NRS_BRIGHTOBJ": 163, "NRS_TACONFIRM": 8, "NRS_WATA": 8},
          "instrument keyword category counts")
    detector_rows = 0
    for obs, row in archived9256.items():
        expected_uri = f"mast:JWST/product/jw09256-o{obs:03}_t001_nirspec_clear-prism-s1600a1-sub512_x1dints.fits"
        check(row["caom_catalogue_uri"] == expected_uri, f"9256 URI/observation mismatch: {obs}")
        kw = row["instrument_keywords"]
        check(kw["setup"] == "NRS_BRIGHTOBJ CLEAR PRISM SUB512 NRSRAPID", f"9256 setup: {obs}")
        counts = kw["native_detector_rows"]
        check(set(counts) == {"NRS1", "NRS2"} and sum(counts.values()) == kw["science_metadata_rows"],
              f"detector product accounting: {obs}")
        detector_rows += kw["science_metadata_rows"]
        diagnostic = kw["exploratory_segment_deduplication"]
        base = diagnostic["deduplicated_nrs1_exposure_filename_base"]
        check(re.fullmatch(fr"jw09256{obs:03}001_\d{{5}}_\d{{5}}", base), f"exposure base/visit: {obs}")
        segments = diagnostic["unique_nrs1_file_segments"]
        effective = as_decimal(diagnostic["native_effexptm_seconds"])
        duration = as_decimal(diagnostic["native_duration_seconds"])
        check(segments == (2, 6, 4, 4, 4, 3, 4, 4)[obs - 6] and 0 < effective < duration,
              f"native segment accounting: {obs}")
        check(abs(as_decimal(row["caom_t_exptime_seconds_never_charged_hours"]) - segments * effective)
              <= Decimal("0.000001") and
              diagnostic["l3_caom_t_exptime_equals_segments_times_native_effexptm"] is True,
              f"published CAOM repetition is not reproduced: {obs}")
        lo, hi = map(as_decimal, diagnostic["metadata_times_utc_mjd"])
        caom_lo, caom_hi = map(as_decimal, row["caom_start_end_mjd"])
        tick = Decimal("0.002")
        check(lo < hi and (caom_lo - lo) * 86400 <= tick and (hi - caom_hi) * 86400 <= tick
              and abs((hi - lo) * 86400 - duration) <= tick,
              f"inconsistent native vs programme time spans: {obs}")
    check(detector_rows == instrument_count["NRS_BRIGHTOBJ"], "per-visit science metadata row count")

    products = doc["products_verified_metadata_only"]
    check(set(products) == {"9256", "1331"}, "unexpected product receipt set")
    check(products["9256"]["parent_obsid"] == archived9256[6]["caom_group"] == 295129097 and
          products["9256"]["dataURI"] == archived9256[6]["caom_catalogue_uri"] and
          products["9256"]["prvversion"] == "3.0.0" and products["9256"]["size"] == 708128640,
          "9256 file-level parent/identity")
    check(products["1331"]["parent_obsid"] == reference[(1331, 1, 1)]["caom_group"] == 233595071 and
          products["1331"]["dataURI"] ==
          "mast:JWST/product/jw01331-o001_t001_nirspec_clear-prism-s1600a1-sub512_x1dints.fits" and
          products["1331"]["prvversion"] == "2.0.1" and products["1331"]["size"] == 634731840,
          "1331 file-level parent/identity")
    capture = {r["name"]: r for r in doc["capture"]["requests"]}
    for programme, product in products.items():
        req = capture[f"products{programme}"]["request"]
        check(int(req["params"]["obsid"]) == product["parent_obsid"], f"receipt parent mismatch: {programme}")


def main():
    doc = load(RESULT)
    check(doc["protocol"] == "P-0039", "result protocol")
    hashes(doc)
    receipts(doc)
    reference, joints = statuses(doc)
    count, ceiling = costs_and_design(doc, reference, joints)
    instrument_and_products(doc, reference, joints)
    print(f"PASS: P-0039 compact records, {count} charge-only tuples, {ceiling} disjoint block ceiling, "
          "8 public 9256 groups and two file-level parent receipts. Raw response bytes not rechecked.")


if __name__ == "__main__":
    main()
