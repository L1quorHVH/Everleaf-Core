"""Publish only a draft for the pinned source after validating all four assets."""
from pathlib import Path
import hashlib
import json
import os
import subprocess

repo = os.environ["GH_REPO"]
tag = os.environ["TAG"]
source = os.environ["SOURCE"]
api = f"repos/{repo}/releases"
assets = sorted(Path("dist").iterdir())
assert {p.name for p in assets} == {
    f"Everleaf-{tag}-win-x64.zip", f"Everleaf-{tag}-linux-x64.tar.gz",
    "everleaf-bin-0.1.0preview1-1-x86_64.pkg.tar.zst", "SHA256SUMS"
}

def request(path, payload=None, method="POST"):
    cmd = ["gh", "api", path]
    if payload is not None:
        cmd += ["-X", method, "--input", "-"]
    body = json.dumps(payload).encode() if payload is not None else None
    return json.loads(subprocess.check_output(cmd, input=body))

existing = [r for r in request(api) if r["tag_name"] == tag]
if existing:
    release = existing[0]
    if not release["draft"] or release["target_commitish"] != source or release["author"]["login"] != "github-actions[bot]":
        raise SystemExit("Refusing to replace an existing release.")
else:
    release = request(api, {
        "tag_name": tag, "target_commitish": source,
        "name": "Everleaf 青笺 · Avalonia " + tag,
        "body": Path(__file__).with_name("notes.md").read_text(),
        "draft": True, "prerelease": True,
    })
url = api + "/" + str(release["id"])
for p in assets:
    # Only replace files on this workflow's own unpublished draft.
    subprocess.run(["gh", "release", "upload", tag, str(p), "--clobber", "--repo", repo], check=True)
draft = request(url)
assert draft["draft"] and draft["prerelease"] and draft["target_commitish"] == source
assert {a["name"] for a in draft["assets"]} == {p.name for p in assets}
for a in draft["assets"]:
    p = Path("dist") / a["name"]
    assert a["state"] == "uploaded" and a["size"] == p.stat().st_size
    digest = "sha256:" + hashlib.sha256(p.read_bytes()).hexdigest()
    assert a["digest"] == digest, p.name
published = request(url, {"draft": False, "prerelease": True, "make_latest": "false"}, "PATCH")
assert not published["draft"] and published["prerelease"]
print(published["html_url"])
