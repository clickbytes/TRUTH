"""Independent compact check of the P-0043 design-role closure."""
import hashlib
import json
from pathlib import Path
import re

base = Path(__file__).resolve().parents[1]
old_bytes = (base / "results/P-0041-e-reference.json").read_bytes()
old = json.loads(old_bytes)
r = json.loads((base / "results/P-0043-reference-tail.json").read_bytes())
assert hashlib.sha256(old_bytes).hexdigest() == r["input_p0041_sha256"]
assert r["protocol"] == "P-0043" and r["status"] == "no_admitted_extension_in_scope"
c = r["capture"]
calls = c["requests"]
assert len(calls) == 2 <= c["request_cap"] == 4
assert c["elapsed_seconds"] < c["wall_cap_seconds"] == 120
assert sum(x["bytes"] for x in calls) == c["captured_bytes"] == 76_346
assert [x["url"] for x in calls] == [f"https://www.stsci.edu/jwst/phase2-public/{p}.pdf" for p in (2589,12492)]
assert all(x["http"] == 200 and not x["failure"] and x["bytes"] <= c["per_transfer_byte_cap"]
           and re.fullmatch(r"[a-f0-9]{64}", x["sha256"]) for x in calls)
rows = r["candidate_groups"]
fields = ("programme", "observation", "caom_group")
as_key = lambda k: tuple(k[f] for f in fields)
keys = {as_key(k) for k in rows}
assert len(rows) == len(keys) == 3
assert keys == {as_key(k) for k in old["catalogue_candidates"] if k["programme"] in (2589,12492)}
labels = {as_key(k): k["numbered_design"]["planet_labels"] for k in rows}
assert labels == {(2589,6,233644256):["g"],(2589,7,233637835):["g"],(12492,1,367206511):["b","e","i?"]}
for x in rows:
    assert not x["admitted"] and x["actual_planet_contacts"] is None
    assert x["programme_design_role"] == "documented_other_planet_or_mixed_intent"
    assert x["numbered_design"]["tentative_label_tokens"] == (["i?"] if x["programme"]==12492 else [])
assert r["admitted_reference_visits"] == old["total_admitted_reference_visits"] == 4
assert r["optimistic_disjoint_block_ceiling"] == r["admitted_reference_visits"] // 2 == 2
assert c["retrieved_science_payloads"] == 0 and not r["science_payloads_opened"] and not r["lhs_1140_b_accessed"]
print("PASS: P-0043 covers every residual P-0041 group, with no e-only reference admitted")
