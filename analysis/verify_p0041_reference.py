"""Verify the frozen public P-0041 snapshot without the unredistributed responses."""
import hashlib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
r = json.loads((ROOT / "results/P-0041-e-reference.json").read_bytes())
prior = (ROOT / "results/P-0039-readiness.json").read_bytes()
if hashlib.sha256(prior).hexdigest() != r["input_p0039_sha256"]:
    raise ValueError("P-0039 byte pin")
old = json.loads(prior)
assert r["protocol"] == "P-0041" and r["status"] == "no_admitted_extension_in_scope"
c = r["capture"]
receipts = c["requests"]
assert len(receipts) == 5 <= c["request_cap"] == 6 and c["elapsed_seconds"] < c["wall_cap_seconds"] == 120
assert c["captured_bytes"] == sum(x["bytes"] for x in receipts) < 2 * 1024**2
assert all(x["http"] == 200 and not x["failure"] and x["bytes"] <= c["per_transfer_byte_cap"]
           and re.fullmatch(r"[a-f0-9]{64}", x["sha256"]) for x in receipts)
q0, q1 = receipts[:2]
assert q0["sha256"] == q1["sha256"] and q0["url"] == q1["url"] == "https://mast.stsci.edu/api/v0/invoke"
for q in (q0, q1):
    p = q["advertised_counts"]["paging"]
    assert q["api_status"] == "COMPLETE" and q["api_row_count"] == p["rows"] == p["rowsFiltered"] == 29
    assert p["page"] == p["pagesFiltered"] == 1
rows = r["catalogue_candidates"]
keys = [(x["programme"], x["observation"]) for x in rows]
assert len(keys) == len(set(keys)) == len({x["caom_group"] for x in rows}) == 26
established = {1331, 6456, 9256}
extra = {(p, n) for p, n in keys if p not in established}
assert len(extra) == 8
pids = sorted({p for p, _ in extra})
assert pids == r["new_candidate_programme_ids"]
reviewed = r["phase_ii_reviews"]
assert [p["programme"] for p in reviewed] == r["programme_ids_for_phase_review_in_numeric_order"] == pids[:3]
assert all(x["url"].endswith(f"/{p['programme']}.pdf") for p, x in zip(reviewed, receipts[2:]))
actual = {(p["programme"], x["observation"]): x["planet_labels"]
          for p in reviewed for x in p["observations"]}
assert actual == {(1201,111):["d"],(1201,112):["d"],(1981,51):["h"],(1981,53):["h"],(2420,5):["c"]}
assert all(x["actual_event_contacts"] is None and x["compatible_off_transit_support"] is None
           for p in reviewed for x in p["observations"])
assert len(extra - actual.keys()) == 3 and sorted({p for p, _ in extra - actual.keys()}) == [2589,12492]
assert c["retrieved_science_payloads"] == 0 and not r["gates"]["science_payloads_opened"] and not r["gates"]["lhs_1140_b_accessed"]
assert not r["documented_e_only_not_admitted"] and not r["admitted_extension"] and r["visit_status"] is None
assert r["total_admitted_reference_visits"] == old["design"]["archived_reference_count"] == 4
assert r["optimistic_reference_block_ceiling"] == r["total_admitted_reference_visits"] // 2 == 2
print("PASS: P-0041 filter, 26 unique archive groups, five reviewed non-e designs, three unresolved candidates, no cohort extension")
