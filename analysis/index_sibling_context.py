"""Rebuild or search the local TRUTH reference catalogue from immutable Git objects."""
import argparse
import configparser
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import sqlite3
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[1]
SOURCES = ROOT / "sources"
COPIES = SOURCES / "checkouts"
DATABASE = COPIES / "context.sqlite"
LOCK = SOURCES / "sibling-revisions.json"


def git(repo, *args):
    return subprocess.check_output(["git", "-C", str(repo), *args])


def restore(rows):
    for row in rows:
        name, commit = row["name"], row["commit"]
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]*", name) or not re.fullmatch(r"[0-9a-f]{40}", commit):
            raise ValueError(f"Invalid repository or revision in {LOCK}")
        repo = COPIES / name
        if not repo.exists():
            subprocess.run(["git", "-c", "core.longpaths=true", "clone", "--no-checkout",
                            "--no-recurse-submodules", f"https://github.com/clickbytes/{name}.git", str(repo)], check=True)
            git(repo, "checkout", "--detach", commit)
        git(repo, "cat-file", "-e", commit + "^{commit}")


def inspect_repo(row, db, pdf_text):
    name, commit = row["name"], row["commit"]
    repo = COPIES / name
    if git(repo, "rev-parse", commit + "^{tree}").decode().strip() != row["tree"]:
        raise ValueError(f"Unexpected tree for {name}")
    entries = git(repo, "ls-tree", "-rlz", commit).split(b"\0")
    modules = configparser.RawConfigParser()
    links = {}
    with subprocess.Popen(["git", "-C", str(repo), "cat-file", "--batch"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE) as blobs:
        try:
            for entry in filter(None, entries):
                header, raw_path = entry.split(b"\t", 1)
                mode, kind, oid, size = header.decode().split()
                path = raw_path.decode("utf-8")
                if kind == "commit":
                    links[path] = oid
                    continue
                blobs.stdin.write(oid.encode() + b"\n")
                blobs.stdin.flush()
                actual_oid, actual_kind, actual_size = blobs.stdout.readline().decode().split()
                data = blobs.stdout.read(int(size))
                if (actual_oid, actual_kind, actual_size) != (oid, kind, size) or len(data) != int(size) or blobs.stdout.read(1) != b"\n":
                    raise IOError(f"Invalid object read for {name}/{path}")
                sha256 = hashlib.sha256(data).hexdigest()
                loc = PurePosixPath(path)
                body = None
                if any(part.lower() in {"sealed", "holdout"} for part in loc.parts[:-1]):
                    status = "reserved-directory"
                elif mode == "120000":
                    status = "symlink"
                elif data.startswith(b"version https://git-lfs.github.com/spec/v1\n"):
                    status = "lfs-pointer"
                elif data.startswith(b"%PDF-"):
                    status = "pdf"
                    if pdf_text:
                        import pymupdf
                        try:
                            with pymupdf.open(stream=data, filetype="pdf") as doc:
                                extracted = "\n".join(page.get_text() for page in doc)
                            if extracted.strip():
                                body, status = extracted, "pdf-text"
                        except (RuntimeError, ValueError):
                            status = "pdf-unreadable"
                elif b"\x00" not in data:
                    try:
                        body = data.decode("utf-8-sig")
                        status = "utf8"
                    except UnicodeDecodeError:
                        status = "other-encoding-or-binary"
                else:
                    status = "binary"
                if body is not None:
                    db.execute("INSERT INTO documents VALUES (?,?,?)", (name, path, body))
                db.execute("INSERT INTO files VALUES (?,?,?,?,?,?,?)", (name, path, mode, oid, sha256, int(size), status))
                if path == ".gitmodules":
                    modules.read_string(data.decode("utf-8-sig"))
        finally:
            blobs.stdin.close()
            blobs.stdout.close()
        if blobs.wait():
            raise RuntimeError(f"git cat-file failed for {name}")
    declared = {modules[s]["path"]: modules[s]["url"] for s in modules.sections()}
    for path in sorted(links.keys() | declared.keys()):
        db.execute("INSERT INTO edges VALUES (?,?,?,?)", (name, path, declared.get(path), links.get(path)))


def build(rows, pdf_text):
    with tempfile.NamedTemporaryFile(dir=COPIES, suffix=".sqlite", delete=False) as tmp:
        temporary = Path(tmp.name)
    db = sqlite3.connect(temporary)
    try:
        db.executescript("""
            CREATE TABLE files(repo TEXT, path TEXT, mode TEXT, blob TEXT, sha256 TEXT, bytes INTEGER, status TEXT, PRIMARY KEY(repo,path));
            CREATE TABLE edges(repo TEXT, path TEXT, url TEXT, pinned_commit TEXT, PRIMARY KEY(repo,path));
            CREATE VIRTUAL TABLE documents USING fts5(repo UNINDEXED, path, body);
        """)
        for row in rows:
            inspect_repo(row, db, pdf_text)
        db.execute("INSERT INTO documents(documents) VALUES ('integrity-check')")
        if db.execute("PRAGMA integrity_check").fetchall() != [("ok",)]:
            raise RuntimeError("SQLite integrity check failed")
        db.commit()
        print("Files / searchable documents / gitlinks:", *[db.execute(q).fetchone()[0] for q in (
            "SELECT count(*) FROM files", "SELECT count(*) FROM documents", "SELECT count(*) FROM edges WHERE pinned_commit IS NOT NULL")])
    except BaseException:
        db.close()
        temporary.unlink(missing_ok=True)
        raise
    db.close()
    temporary.replace(DATABASE)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--restore", action="store_true", help="Clone missing repositories at their locked commits before indexing")
    parser.add_argument("--pdf-text", action="store_true", help="Index embedded PDF text using PyMuPDF")
    parser.add_argument("--search", metavar="FTS5_QUERY", help="Search up to 30 matching paths in the existing catalogue")
    parser.add_argument("--repo", help="Restrict a search to one repository")
    args = parser.parse_args()
    if args.search:
        with sqlite3.connect(DATABASE.as_uri() + "?mode=ro", uri=True) as db:
            sql = "SELECT repo,path FROM documents WHERE documents MATCH ?"
            params = [args.search]
            if args.repo:
                sql += " AND repo=?"
                params.append(args.repo)
            for repo, path in db.execute(sql + " ORDER BY rank LIMIT 30", params):
                print(f"{repo}/{path}")
        return
    COPIES.mkdir(parents=True, exist_ok=True)
    rows = json.loads(LOCK.read_text(encoding="utf-8"))["repositories"]
    if args.restore:
        restore(rows)
    build(rows, args.pdf_text)


if __name__ == "__main__":
    main()
