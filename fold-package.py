#!/usr/bin/env python3
"""Fold the Shadows of Midgard release package (adapted 2026-11-29 from StackIT/fold-package.py; replaces hex-fold.ps1 on Linux).

THE RULE (the user, 2026-10-18): a RELEASE (plain Major.Minor.Patch) is ONE zip uploaded unchanged to Hexium AND
Thunderstore: HexiumDistrib/ShadowsOfMidgard-v<ver>.zip. A PRE-RELEASE (-alpha.N / -beta.N / -rc.N, manifest only) is
Hexium-only: HexiumDistrib/ShadowsOfMidgard-v<ver>-hexium.zip.

LAYOUT (the 2.0.10/2.0.11 zips', plus the PDB)
    HexiumDistrib/manifest.json, {README,CHANGELOG,LICENSE}.md, icon.png, MIGRATION-for-mod-authors.md,
    plugins/ShadowsOfMidgard.dll + ShadowsOfMidgard.pdb (studio rule, 2026-11-20)                -> the zip

    The fold copies bin/ShadowsOfMidgard.dll and .pdb into HexiumDistrib/plugins/. The plugin version is the one the build
    stamped (obj/Release/SoMBuildVersion.cs, from version.txt, which then ticks to the NEXT version). README.md is FORGED from README.src.md
    (README schema v3.1, ../libs-Tools/readme-forge/forge_readme.py) at every fold; never edit it by hand.

USAGE
    dotnet build -c Release && python3 fold-package.py     forge the README, stage the build, fold, verify
    python3 fold-package.py --check-badges                 ... and fetch every badge once (200 + SVG)
    python3 fold-package.py --out-dir DIR                  write the zip to DIR instead (trial builds)
    python3 fold-package.py --force                        rebuild a zip that exists

IT REFUSES TO FOLD when: the versions disagree; the build is missing, older than the source, or a Debug build; the PDB
does not match the DLL or records a full path; the README or CHANGELOG does not name the version.

An existing zip is left alone unless --force: an uploaded version is frozen; change anything that ships and bump the
version instead. The fold is deterministic (fixed timestamps and attributes).
"""
import glob
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import zipfile

ROOT = os.path.dirname(os.path.abspath(__file__))


def _libs_tools():
    for c in (os.environ.get("LIBS_TOOLS", ""), os.path.join(ROOT, "..", "libs-Tools"),
              os.path.expanduser("~/WubarrkCODING/libs-Tools")):
        if c and os.path.isfile(os.path.join(c, "pdb_match.py")):
            return os.path.abspath(c)
    raise SystemExit("libs-Tools/pdb_match.py not found (set LIBS_TOOLS)")


LIBS = _libs_tools()
sys.dont_write_bytecode = True
sys.path.insert(0, LIBS)
from pdb_match import check as pdb_check  # noqa: E402

NAME = "ShadowsOfMidgard"          # the DLL and the zip
PACKAGE = "Shadows_Of_Midgard"     # the store package (manifest name)
HEX = os.path.join(ROOT, "HexiumDistrib")
BUILT_DLL = os.path.join(ROOT, "bin", f"{NAME}.dll")
BUILT_PDB = os.path.join(ROOT, "bin", f"{NAME}.pdb")
FORGE = os.path.join(LIBS, "readme-forge", "forge_readme.py")

ENTRIES = ["manifest.json", "README.md", "CHANGELOG.md", "LICENSE.md", "icon.png", "MIGRATION-for-mod-authors.md",
           f"plugins/{NAME}.dll", f"plugins/{NAME}.pdb"]
MAX_DESCRIPTION = 250   # Thunderstore's limit
PRE_RELEASE = r"-(alpha|beta|rc)\.[1-9][0-9]*"

# What goes into the DLL. A build older than any of these is not the code that would ship.
SOURCES = ["*.cs", "*/*.cs", f"{NAME}.csproj", "../libs-Tools/ServerSync.cs"]
SKIP_DIRS = ("tools", "_legacy", "obj", "bin", "HexiumDistrib")

# DebuggableAttribute(DisableOptimizations | ...) as it sits in a Debug build.
DEBUG_BUILD_MARK = b"\x01\x00\x07\x01\x00\x00\x00\x00"


def md5(data):
    return hashlib.md5(data).hexdigest()


def read(path):
    with open(path, "rb") as fh:
        return fh.read()


def text(path):
    return read(path).decode("utf-8-sig") if os.path.isfile(path) else ""


def code_versions():
    """The version the build in bin/ was stamped with, twice: the generated const and the DLL's file version."""
    stamp = re.search(r'Version\s*=\s*"([^"]+)"', text(os.path.join(ROOT, "obj", "Release", "SoMBuildVersion.cs")))
    stamped = stamp.group(1) if stamp else None
    dll = read(BUILT_DLL) if os.path.isfile(BUILT_DLL) else b""
    in_dll = stamped if stamped and (stamped + ".0").encode("utf-16-le") in dll else None
    return (stamped, in_dll)


def newer_sources():
    built = os.path.getmtime(BUILT_DLL)
    found = [p for pattern in SOURCES for p in glob.glob(os.path.join(ROOT, pattern))
             if os.path.relpath(p, ROOT).split(os.sep)[0] not in SKIP_DIRS]
    return sorted(os.path.relpath(p, ROOT) for p in found if os.path.getmtime(p) > built)


def pdb_documents(path):
    """The source paths a portable PDB records. pdb_match.py searches for "/home/" as one string, but these are stored
    split into parts, so a full source path gets past it: they are read out here."""
    data = read(path)
    pos = 16 + struct.unpack_from("<I", data, 12)[0]
    count = struct.unpack_from("<H", data, pos + 2)[0]
    pos += 4
    streams = {}
    for _ in range(count):
        off, size = struct.unpack_from("<II", data, pos)
        pos += 8
        end = data.index(b"\0", pos)
        streams[data[pos:end].decode("ascii")] = data[off:off + size]
        pos = (end + 4) & ~3

    blob, table = streams["#Blob"], streams["#~"]

    def compressed(i):
        x = blob[i]
        if x & 0x80 == 0:
            return x, i + 1
        if x & 0xC0 == 0x80:
            return ((x & 0x3F) << 8) | blob[i + 1], i + 2
        return ((x & 0x1F) << 24) | (blob[i + 1] << 16) | (blob[i + 2] << 8) | blob[i + 3], i + 4

    heaps = table[6]
    valid = struct.unpack_from("<Q", table, 8)[0]
    at, rows = 24, {}
    for i in range(64):
        if valid >> i & 1:
            rows[i] = struct.unpack_from("<I", table, at)[0]
            at += 4
    if not rows or min(rows) != 0x30:   # Document is the first table of a stand-alone portable PDB
        raise ValueError("no Document table")
    blob_index = 4 if heaps & 4 else 2
    guid_index = 4 if heaps & 2 else 2
    row_size = 2 * blob_index + 2 * guid_index

    names = []
    for r in range(rows[0x30]):
        index = struct.unpack_from("<I" if blob_index == 4 else "<H", table, at + r * row_size)[0]
        length, i = compressed(index)
        end = i + length
        separator = chr(blob[i]) if blob[i] else ""
        i += 1
        parts = []
        while i < end:
            part, i = compressed(i)
            if part == 0:
                parts.append("")
            else:
                n, j = compressed(part)
                parts.append(blob[j:j + n].decode("utf-8", "replace"))
        names.append(separator.join(parts))
    return names


def stage():
    """Copy the build into HexiumDist/plugins/, after the checks that say it is the build to ship."""
    missing = [os.path.relpath(p, ROOT) for p in (BUILT_DLL, BUILT_PDB) if not os.path.isfile(p)]
    if missing:
        return [f"no build: {', '.join(missing)} (dotnet build -c Release)"]
    errors = []
    stale = newer_sources()
    if stale:
        errors.append(f"the build is older than {', '.join(stale[:6])}{' ...' if len(stale) > 6 else ''} - rebuild")
    if DEBUG_BUILD_MARK in read(BUILT_DLL):
        errors.append("bin/ holds a Debug build (dotnet build -c Release)")
    if not errors:
        os.makedirs(os.path.join(HEX, "plugins"), exist_ok=True)
        for src in (BUILT_DLL, BUILT_PDB):
            shutil.copy2(src, os.path.join(HEX, "plugins", os.path.basename(src)))
    return errors


def validate():
    errors, notes = [], []

    def need(ok, message):
        if not ok:
            errors.append(message)

    csproj_version, plugin_version = code_versions()
    need(csproj_version and csproj_version == plugin_version,
         f"the build stamp ({csproj_version}) is not the version inside bin/{NAME}.dll ({plugin_version})")
    need(re.fullmatch(r"\d+\.\d+\.\d+", plugin_version or "") is not None,
         f"Plugin.ModVersion {plugin_version!r} must stay plain Major.Minor.Patch")

    for name in ENTRIES:
        need(os.path.isfile(os.path.join(HEX, name)), f"missing: HexiumDistrib/{name}")

    staged = os.path.join(HEX, "plugins", f"{NAME}.dll")
    staged_pdb = os.path.join(HEX, "plugins", f"{NAME}.pdb")
    if os.path.isfile(staged) and os.path.isfile(BUILT_DLL):
        need(md5(read(staged)) == md5(read(BUILT_DLL)), "HexiumDistrib/plugins DLL is not the build in bin/ (stale copy)")
    if os.path.isfile(staged) and os.path.isfile(staged_pdb):
        ok, msg = pdb_check(staged, staged_pdb)
        need(ok, "PDB: " + msg)
        if ok:
            notes.append(msg)
            try:
                documents = pdb_documents(staged_pdb)
                full = [d for d in documents if d.startswith(("/", "\\")) or re.match(r"[A-Za-z]:", d)]
                need(documents and not full,
                     f"PDB records {len(full)} of {len(documents)} source paths in full (add a <PathMap> entry): {full[:3]}")
                if documents and not full:
                    notes.append(f"PDB source paths: 0 full paths in {len(documents)}")
            except Exception as e:
                need(False, f"PDB source paths could not be read ({e})")

    m = json.loads(text(os.path.join(HEX, "manifest.json")))
    v = m.get("version_number") or ""
    need(m.get("name") == PACKAGE, f"manifest name is {m.get('name')!r}, expected {PACKAGE!r}")
    need(re.fullmatch(re.escape(csproj_version or "") + "(" + PRE_RELEASE + ")?", v) is not None,
         f"manifest version {v!r} does not match the plugin version {csproj_version}")
    need(len(m.get("description", "")) <= MAX_DESCRIPTION, f"description is over {MAX_DESCRIPTION} characters")
    need(bool(m.get("dependencies")), "manifest lists no dependencies")
    need(re.fullmatch(r"[A-Za-z0-9_]+", m.get("name") or "") is not None, "name may only hold letters, digits and _")
    need(m.get("website_url", "").startswith("https://"), "website_url must be https://")
    icon = read(os.path.join(HEX, "icon.png")) if os.path.isfile(os.path.join(HEX, "icon.png")) else b""
    need(icon[:8] == b"\x89PNG\r\n\x1a\n" and icon[16:24] == (256).to_bytes(4, "big") * 2, "icon.png must be a 256x256 PNG")

    readme = text(os.path.join(HEX, "README.md"))
    need(readme.startswith("<!-- README schema v3 -->"), "README line 1 must be the schema v3 marker (forge it)")
    need("](#" not in readme and '<a href="#' not in readme, "README has jump links (stores break them)")
    need(re.search(r"!\[[^\]]*\]\((?!https://)", readme) is None, "README has an image without an https:// address")
    need(f"VERSION-{v.replace('-', '--')}-" in readme, f"README VERSION badge does not say {v}")
    need(f"NEW_IN_{v.replace('-', '--')}-" in readme, f"README has no NEW IN {v} banner")
    changelog = text(os.path.join(HEX, "CHANGELOG.md"))
    need(re.search(r"^## " + re.escape(v) + r"\b", changelog, re.M) is not None, f"CHANGELOG has no '## {v}' section")
    need(len(changelog) < 100000, "CHANGELOG is over Thunderstore's 100,000-character limit")

    release = re.fullmatch(r"\d+\.\d+\.\d+", v) is not None
    notes.append("RELEASE: one zip for Hexium AND Thunderstore" if release
                 else "PRE-RELEASE: Hexium only (Thunderstore takes plain Major.Minor.Patch only)")
    return m, release, errors, notes


def fold(out_path):
    tmp = out_path + ".tmp"
    with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED) as zf:
        for entry in ENTRIES:
            info = zipfile.ZipInfo(entry, date_time=(1980, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            zf.writestr(info, read(os.path.join(HEX, entry)))
    with zipfile.ZipFile(tmp) as zf:
        assert zf.testzip() is None, "zip integrity check failed"
        assert zf.namelist() == ENTRIES, f"unexpected entries: {zf.namelist()}"
        for entry in ENTRIES:
            assert zf.read(entry) == read(os.path.join(HEX, entry)), f"{entry} in the zip differs from the file on disk"
    os.replace(tmp, out_path)


def describe(path):
    with zipfile.ZipFile(path) as zf:
        m = json.loads(zf.read("manifest.json").decode("utf-8-sig"))
        dll = md5(zf.read(f"plugins/{NAME}.dll"))
        print(f"    {os.path.relpath(path, ROOT)}  {os.path.getsize(path):,} bytes  md5 {md5(read(path))[:12]}")
        for i in zf.infolist():
            print(f"      {i.file_size:>11,}  {i.filename}")
    print(f"    manifest: name={m['name']}  version={m['version_number']}  dependencies={', '.join(m['dependencies'])}")
    print(f"    inner DLL md5 {dll}")


def main(argv):
    force = "--force" in argv
    out_dir = None
    if "--out-dir" in argv:
        out_dir = os.path.abspath(argv[argv.index("--out-dir") + 1])
        os.makedirs(out_dir, exist_ok=True)

    # -X utf8: the forge's last line prints the page's runes, which a Windows console code page cannot encode; without it the
    # forge writes the README and then exits 1, and this fold never runs (2026-12-08). -I ignores PYTHONUTF8, so it is passed here.
    forge = [sys.executable, "-I", "-B", "-X", "utf8", FORGE, os.path.join(ROOT, "README.src.md"), os.path.join(HEX, "README.md"),
             "--manifest", os.path.join(HEX, "manifest.json"),
             "--code-root", ROOT] + (["--check-badges"] if "--check-badges" in argv else [])
    if subprocess.run(forge).returncode != 0:
        print("NOT FOLDING - the README did not forge")
        return 1

    # A frozen zip is checked for nothing and touched by nothing, its staged files included.
    version = json.loads(text(os.path.join(HEX, "manifest.json"))).get("version_number", "")
    release = re.fullmatch(r"\d+\.\d+\.\d+", version) is not None
    out_path = os.path.join(out_dir or HEX, f"{NAME}-v{version}.zip" if release else f"{NAME}-v{version}-hexium.zip")
    if os.path.exists(out_path) and not force:
        print(f"    {os.path.relpath(out_path, ROOT)} already exists - left alone (--force to rebuild; "
              "an uploaded version is frozen, bump the version instead)")
        return 0

    errors = stage()
    if not errors:
        _, release, errors, notes = validate()
        for note in notes:
            print("note:", note)
    if errors:
        print("NOT FOLDING - fix these first:")
        for e in errors:
            print("  -", e)
        return 1

    fold(out_path)
    describe(out_path)
    print("Upload this same zip to Hexium AND Thunderstore." if release else "Pre-release: upload to Hexium only.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
