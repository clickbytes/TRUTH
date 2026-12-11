"""Exercise HWR publication against a temporary catalogue using the Release binary."""
import hashlib
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[2]
SEED = ROOT / "sources/world-catalogue/seed.json"
DLL = ROOT / "src/Truth.Catalogue/bin/Release/net10.0/Truth.Catalogue.dll"


def check(directory):
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        base = f"http://127.0.0.1:{sock.getsockname()[1]}"
    env = dict(os.environ, TRUTH_CATALOGUE_URL=base)
    env.pop("TRUTH_CATALOGUE_HWR_CARDS", None)
    args = ["dotnet", DLL, "--seed", SEED, "--db", directory / "catalogue.db"]
    sidecar = directory / "hwr.json"

    def request(path, data=None):
        body = json.dumps(data).encode() if data is not None else None
        req = Request(base + path, data=body, headers={"Content-Type": "application/json"})
        with urlopen(req, timeout=3) as response:
            return response.read()

    def start(with_cards):
        process = subprocess.Popen(args + (["--hwr-cards", sidecar] if with_cards else []),
                                   cwd=ROOT, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
        try:
            for _ in range(100):
                if process.poll() is not None:
                    raise RuntimeError(process.stderr.read().decode(errors="replace"))
                try:
                    request("/api/health")
                    return process
                except (URLError, TimeoutError):
                    time.sleep(.05)
            raise RuntimeError("Catalogue startup timed out")
        except BaseException:
            process.kill()
            process.wait()
            raise

    process = start(False)
    try:
        assert json.loads(request("/api/hwr"))["status"] == "unavailable"
        export = request("/api/catalogue/export")
        objects = json.loads(export)
        assert len({x["id"] for x in objects}) == 100
    finally:
        process.terminate()
        process.wait()
    pilot = next(x for x in objects if x["name"] == "Barnard b")
    card = dict(targetId=pilot["id"], host=pilot["host"], identityStatus="fixture",
                stateStatus="missing", source="test fixture")
    document = dict(schemaVersion=1, revision=1, seedSha256=hashlib.sha256(SEED.read_bytes()).hexdigest(),
                    catalogueSha256=hashlib.sha256(export).hexdigest(), cards=[card])
    for edit, error in [({"revision": 2}, "published catalogue"), ({"seedSha256": "0"*64}, "published catalogue"),
                        ({"catalogueSha256": "0"*64}, "published catalogue"), ({"cards": [card, card]}, "Invalid HWR identity")]:
        sidecar.write_text(json.dumps(document | edit))
        try:
            process = start(True)
        except RuntimeError as exc:
            assert error in str(exc), exc
        else:
            process.terminate()
            process.wait()
            raise AssertionError(f"Accepted invalid document: {edit}")
    sidecar.write_text(json.dumps(document))
    process = start(True)
    try:
        assert json.loads(request("/api/hwr"))["cards"] == [card | {"direction": None}]
        assert b"Historical host states" in request("/hwr.html")
        protected = [x for x in objects if x["id"].startswith("solar-system:") or x["role"] == "preselected spectroscopy target"]
        assert len(protected) == 8
        for i, outgoing in enumerate(protected + [pilot]):
            incoming = dict(pilot, id=f"test:{i}", role="test")
            proposal = json.loads(request("/api/proposals", dict(requestId=f"submit-{i}", actor="test",
                expectedRevision=1, outgoingId=outgoing["id"], incoming=incoming, reason="fixture")))
            try:
                request(f"/api/proposals/{proposal['id']}/decision", dict(requestId=f"approve-{i}",
                        actor="test", expectedRevision=1, approve=True, reason="fixture"))
                assert outgoing == pilot
            except HTTPError as exc:
                assert outgoing in protected and exc.code == 409, exc
        view = json.loads(request("/api/hwr"))
        assert (view["revision"], view["status"], view["cards"]) == (2, "stale", [])
        assert len(json.loads(request("/api/catalogue/export"))) == 100
    finally:
        process.terminate()
        process.wait()


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as temp:
        check(Path(temp))
    print("PASS HWR optional sidecar, revision, hashes, duplicates, protected roles and exchange")
