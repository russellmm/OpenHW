#!/usr/bin/env python3
"""Publishes the GitHub release for the version in Directory.Build.props.

The tag vX.Y.Z must already be pushed. The script then:
- creates the release (it refuses if the release exists), with CHANGELOG.md's sections as its notes: this version's
  and those of any versions tagged since the last published release but never published themselves;
- uploads dist/openhw_X.Y.Z_amd64.deb as **openhw_amd64.deb**;
- zips dist/win-x64 (with '/' in paths) and uploads it as **openhw_win-x64.zip**.

The file names never carry the version, so the README's
https://github.com/russellmm/OpenHW/releases/latest/download/<name> links always fetch the newest release. Both
builds are checked against the version first: build them from the tagged commit (packaging/windows/build.ps1,
packaging/build-deb.sh).

Token: $GH_TOKEN, or the file named by --token-file. Usage: python packaging/publish-release.py [--token-file PATH]
"""
import argparse
import json
import os
import re
import subprocess
import sys
import tempfile
import urllib.error
import urllib.request
import zipfile

REPO = "russellmm/OpenHW"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEB_NAME = "openhw_amd64.deb"
ZIP_NAME = "openhw_win-x64.zip"


def api(token, method, url, data=None, content_type="application/json"):
    request = urllib.request.Request(url, data=data, method=method, headers={
        "Authorization": f"token {token}", "Accept": "application/vnd.github+json", "Content-Type": content_type,
        "User-Agent": "openhw-publish-release",
    })
    try:
        with urllib.request.urlopen(request, timeout=600) as response:
            return json.load(response)
    except urllib.error.HTTPError as error:
        sys.exit(f"{method} {url}: {error.code} {error.read().decode(errors='replace')[:400]}")


def version():
    with open(os.path.join(ROOT, "Directory.Build.props"), encoding="utf-8") as f:
        return re.search(r"<Version>([^<]+)</Version>", f.read()).group(1)


def changelog_sections(v, since):
    """CHANGELOG.md's sections for v and every version after `since` (the last published release; None = v only),
    newest first, so a release carries the notes of any versions that were tagged but never published."""
    with open(os.path.join(ROOT, "CHANGELOG.md"), encoding="utf-8") as f:
        text = f.read()
    key = lambda s: tuple(int(p) for p in s.split("."))
    sections = []
    for match in re.finditer(r"^## (\d+\.\d+\.\d+) — .*?(?=^## |\Z)", text, re.M | re.S):
        found = match.group(1)
        if key(found) <= key(v) and (found == v or (since is not None and key(found) > key(since))):
            sections.append(match.group(0).strip().replace("## ", "### ", 1))
    if not any(s.startswith(f"### {v} — ") for s in sections):
        sys.exit(f"CHANGELOG.md has no '## {v} — ' section")
    return "\n\n".join(sections)


def latest_published(token):
    """The version of the latest published release ("1.1.4"), or None if there is none."""
    try:
        with urllib.request.urlopen(urllib.request.Request(f"https://api.github.com/repos/{REPO}/releases/latest",
                headers={"Authorization": f"token {token}", "User-Agent": "openhw-publish-release"}), timeout=60) as r:
            return json.load(r)["tag_name"].lstrip("v")
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return None
        raise


def windows_version(folder):
    """The ProductVersion of openhw.dll, read from its version resource ("1.1.1+df23555" → "1.1.1")."""
    data = open(os.path.join(folder, "openhw.dll"), "rb").read()
    found = re.search(rb"P\x00r\x00o\x00d\x00u\x00c\x00t\x00V\x00e\x00r\x00s\x00i\x00o\x00n\x00\x00\x00((?:[^\x00]\x00)+)", data)
    return found.group(1).decode("utf-16-le").split("+")[0] if found else None


def zip_folder(folder, out):
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for root, _, files in os.walk(folder):
            for name in files:
                path = os.path.join(root, name)
                z.write(path, os.path.relpath(path, folder).replace(os.sep, "/"))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--token-file", help="file holding a GitHub token (else $GH_TOKEN)")
    args = parser.parse_args()
    token = open(args.token_file).read().strip() if args.token_file else os.environ.get("GH_TOKEN", "")
    if not token:
        sys.exit("no token: set GH_TOKEN or pass --token-file")

    v = version()
    tag = f"v{v}"
    remote = subprocess.run(["git", "ls-remote", "--tags", "origin", tag], cwd=ROOT, capture_output=True, text=True).stdout
    if not remote.strip():
        sys.exit(f"{tag} isn't pushed: push the tag first")
    deb = os.path.join(ROOT, "dist", f"openhw_{v}_amd64.deb")
    win = os.path.join(ROOT, "dist", "win-x64")
    if not os.path.isfile(deb):
        sys.exit(f"missing {deb}: run packaging/build-deb.sh on the tagged commit")
    if windows_version(win) != v:
        sys.exit(f"dist/win-x64 is {windows_version(win)}, not {v}: run packaging/windows/build.ps1 on the tagged commit")

    base = f"https://api.github.com/repos/{REPO}/releases"
    try:
        urllib.request.urlopen(urllib.request.Request(f"{base}/tags/{tag}", headers={"Authorization": f"token {token}", "User-Agent": "openhw-publish-release"}), timeout=60)
        sys.exit(f"the {tag} release already exists")
    except urllib.error.HTTPError as error:
        if error.code != 404:
            raise

    body = (f"**Linux (Ubuntu):** `sudo apt install ./{DEB_NAME}`\n\n"
            f"**Windows 11 (x64, self-contained):** unzip `{ZIP_NAME}` to a folder and run `openhw.exe`. For the readings and "
            "controls that need the OpenHW Helper service (BMC, Super I/O, fans, power limits), install PawnIO and run "
            "`openhw-helper.exe --install` once from an elevated prompt in that folder. To update, stop the OpenHW Helper "
            "service and OpenHW, replace the files, then start them again.\n\n"
            f"{changelog_sections(v, latest_published(token))}\n\n🤖 Generated with [Claude Code](https://claude.com/claude-code)")
    title = re.search(rf"^## {re.escape(v)} — [^—]*— (.*)$", open(os.path.join(ROOT, "CHANGELOG.md"), encoding="utf-8").read(), re.M)
    release = api(token, "POST", base, json.dumps({
        "tag_name": tag, "name": f"OpenHW {v}" + (f" — {title.group(1)}" if title else ""), "body": body,
    }).encode())
    uploads = release["upload_url"].split("{")[0]

    with tempfile.TemporaryDirectory() as tmp:
        zipped = os.path.join(tmp, ZIP_NAME)
        zip_folder(win, zipped)
        for path, name, kind in [(deb, DEB_NAME, "application/vnd.debian.binary-package"), (zipped, ZIP_NAME, "application/zip")]:
            with open(path, "rb") as f:
                asset = api(token, "POST", f"{uploads}?name={name}", f.read(), kind)
            if asset.get("size") != os.path.getsize(path):
                sys.exit(f"{name}: uploaded {asset.get('size')} bytes, expected {os.path.getsize(path)}")
            print(f"uploaded {name} ({asset['size']:,} bytes)")
    print(release["html_url"])


if __name__ == "__main__":
    main()
