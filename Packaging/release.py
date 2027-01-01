"""Build an immutable snapshot and publish a checked GitHub Release."""
import argparse
import os
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
REPO = "DeronsX/ConText"
# Ship the build and test sources. Do not archive logs, old releases or test data.
SOURCES = [".github/workflows/release.yml", ".gitignore", "README.md", "TESTING.md", "ARCHITECTURE.md", "ATEXT.md", "DEPENDENCIES.md", "Directory.Build.props", "ConText.slnx", "App",
           "Core", "Licenses", "Packaging", "Tests", "diagnostics/WindowsLab",
           "diagnostics/InteropProbe"]


def check(condition, message):
    if not condition:
        raise SystemExit(message)


def read(*cmd):
    return subprocess.check_output(cmd, cwd=ROOT, encoding="utf-8").strip()


def api(path, *args):
    return read("gh", "api", f"repos/{REPO}/{path}", *args)


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def clean_snapshot(commit, source):
    files = read("git", "ls-files", "-z", "--", *SOURCES).split("\0")
    files = [f for f in files if f and f != "Tests/Run.txt" and
             (not f.startswith("diagnostics/") or f.endswith((".cs", ".csproj", ".json", ".ps1", ".html", ".c", ".sh")))]
    for name in files:
        check(not name.lower().endswith((".db", ".log", ".dmp", ".atext", ".context", ".bak", "settings.json")),
              "Unexpected data in source tree")
    subprocess.run(["git", "archive", "--format=zip", "--prefix=ConText/",
                    "-o", str(source), commit, "--", *files], cwd=ROOT, check=True)
    with zipfile.ZipFile(source) as archive:
        check(archive.testzip() is None, "Source CRC mismatch")


def verify(installer, portable, src):
    with installer.open("rb") as stream:
        check(stream.read(2) == b"MZ", "Invalid installer")
    with zipfile.ZipFile(portable) as archive:
        prefix = "ConText Portable/"
        names = archive.namelist()
        check(archive.testzip() is None and len(names) == len(set(names)), "Invalid portable ZIP")
        for name in names:
            check(name.startswith(prefix) and ".." not in Path(name).parts and
                  not name.lower().endswith((".log", ".pdb", ".dmp", ".atext", ".context", "settings.json", ".db", ".db-wal", ".db-shm", ".bak")),
                  "Unexpected file in portable archive")
        for name in ("ConText.exe", "ConText.dll", "ConText.Core.dll", "e_sqlite3.dll"):
            check(archive.read(prefix + name)[:2] == b"MZ", "Missing binary " + name)
        check(archive.read(prefix+"README.md").replace(b"\r\n", b"\n") == (src/"README.md").read_bytes().replace(b"\r\n", b"\n"), "Build and source differ")
        check(archive.read(prefix+"Licenses/Inter.txt"), "Missing font license")


def release():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Build and verify without writing to GitHub")
    parser.add_argument("--from-build", type=Path, metavar="DIR", help="Reuse locally tested files from this commit")
    args = parser.parse_args()
    version = ET.parse(ROOT/"Directory.Build.props").findtext("./PropertyGroup/Version")
    check(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version or ""), "Invalid version")
    tag = "v" + version
    commit = read("git", "rev-parse", "HEAD")
    check(not read("git", "status", "--porcelain"), "Commit or set aside outstanding changes first")
    notes = ROOT / "Packaging" / "releases" / (tag + ".md")
    check(notes.is_file(), "Missing " + str(notes))

    check(ET.parse(ROOT/"App/app.manifest").find("{*}assemblyIdentity").get("version") == version + ".0", "Manifest version mismatch")
    nsi = (ROOT/"Packaging/ConText.nsi").read_text(encoding="utf-8")
    check(f"VIProductVersion {version}.0" in nsi and f'"DisplayVersion" "{version}"' in nsi, "Setup version mismatch")
    def preflight():
        check(os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("GITHUB_REF") == "refs/tags/" + tag
              and os.getenv("GITHUB_SHA") == commit and os.getenv("GITHUB_REPOSITORY") == REPO,
              "Publish through the tag workflow. Use --check locally.")

        check(api("commits/main", "--jq", ".sha") == commit, "HEAD differs from GitHub main")
        check(api("commits/" + tag, "--jq", ".sha") == commit, "Tag target mismatch")
        check(tag not in api("releases?per_page=100", "--paginate", "--jq", ".[].tag_name").splitlines(),
              "Release or draft already exists")

    if not args.check:
        preflight()
    base = ROOT / "out" / "releases" / tag
    base.mkdir(parents=True, exist_ok=True)
    source = base / f"ConText-{tag}-Source.zip"
    clean_snapshot(commit, source)
    with tempfile.TemporaryDirectory(prefix="ConText-", dir=base) as tmp:
        with zipfile.ZipFile(source) as archive:
            archive.extractall(tmp)
        src = Path(tmp) / "ConText"
        if args.from_build:
            build = args.from_build.resolve()
        else:
            subprocess.run([sys.executable, "Packaging/build.py"], cwd=src, check=True)
            build = src / "out"
        installer = build / f"ConText-{version}-Setup.exe"
        portable = build / f"ConText-{tag}-Portable-win-x64.zip"
        verify(installer, portable, src)
        if not args.from_build:
            installer = installer.replace(base/installer.name)
            portable = portable.replace(base/portable.name)
    manifest = base / "update.json"
    manifest.write_text(json.dumps({"version":version, "package":portable.name,
                                    "size":portable.stat().st_size, "sha256":sha256(portable)}, indent=2) + "\n", encoding="utf-8")
    assets = [installer, portable, source, manifest]
    sums = base / "SHA256SUMS.txt"
    sums.write_bytes("".join(f"{sha256(p)}  {p.name}\n" for p in assets).encode())
    print(sums.read_text(), flush=True)
    if args.check:
        return
    preflight()
    assets.append(sums)
    expected = {p.name: (p.stat().st_size, "sha256:" + sha256(p)) for p in assets}
    gh = ["gh", "release"]
    common = [tag, "--repo", REPO]
    subprocess.run([*gh, "create", *common, "--target", commit, "--verify-tag", "--draft", "--title",
                    "ConText 2.0 — Performance & Stability Update" if version=="2.0.0" else "ConText " + version, "--notes-file", str(notes)], check=True)
    subprocess.run([*gh, "upload", *common, *map(str, assets)], check=True)
    draft = json.loads(read(*gh, "view", *common, "--json", "apiUrl,isDraft,targetCommitish"))
    check(draft["isDraft"] and draft["targetCommitish"] == commit, "Unexpected draft target")
    uploaded = json.loads(api("releases/" + draft["apiUrl"].rsplit("/", 1)[-1]))["assets"]
    verified = {}
    for item in uploaded:
        check(item["state"] == "uploaded" and item["name"] in expected, "Unexpected release asset")
        digest = item.get("digest")
        check(item["uploader"]["id"] == 41898282 and item["uploader"]["login"] == "github-actions[bot]",
              "Unexpected release publisher")
        verified[item["name"]] = (item["size"], digest)
    check(verified == expected, "Asset digest mismatch. Draft left unpublished")
    subprocess.run([*gh, "edit", *common, "--draft=false", "--latest"], check=True)
    check(api("commits/" + tag, "--jq", ".sha") == commit, "Tag target mismatch")
    print(api("releases/tags/" + tag, "--jq", ".html_url"))


if __name__ == "__main__":
    release()
