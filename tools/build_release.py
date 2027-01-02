#!/usr/bin/env python3
"""Build one complete PEV release directory from a clean source tree.

Outputs: PEV.Core-<version>.zip, PEV.Studio-<version>.zip, seven .event
packages and SHA256SUMS.txt. Nothing is written into the final directory
until every build and cross-artifact check has succeeded; a non-empty
existing directory is never mixed with fresh artifacts.
"""

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path

import pack_event

REPO = Path(__file__).resolve().parent.parent
CORE_PROJECT = REPO / "src" / "PEV.Core" / "PEV.Core.csproj"
HOST_PROJECT = REPO / "src" / "PEV.Host.ADOFAI" / "PEV.Host.ADOFAI.csproj"
HOST_ENUMS_PROJECT = REPO / "tools" / "HostEnumCatalog" / "HostEnumCatalog.csproj"
CORE_VERSION = ET.parse(CORE_PROJECT).findtext("PropertyGroup/Version")
PINNED_DLL_SHA256 = {
    "Jint.dll": "A29683EFD3E1FA77BD5B8DFA200E6A53E8A578E8E15BE168BF3CCAF88DC21EA4",
    "Acornima.dll": "1B8EB7E9A88B29C8CDF88E9F0182851E9724B1D64BA13E1808AFEB01DEAAE2D1",
}
THIRD_PARTY_NOTICES = ("Acornima-LICENSE.txt", "Jint-LICENSE.txt", "README.md")
SKILL_FILES = (
    "README.md",
    "pev-event-creator/SKILL.md",
    "pev-event-creator/INSTALL.md",
    "pev-event-creator/scripts/install.py",
    "pev-event-creator/references/core-rules.md",
    "pev-event-creator/references/localization.md",
    "pev-event-creator/references/mcp-workflow.md",
    "pev-event-creator/references/review-checklist.md",
    "pev-event-creator/references/script-and-native.md",
)
# Game/Unity-derived enum data is local-only: no release artifact may contain the
# catalog file, an embedded copy (raw or JSON-string-escaped), or a bundle that still
# references a shipped host-enums.json.
HOST_ENUMS_EMBED_MARKER = re.compile(
    rb'PEV_HOST_ENUMS_TEXT|\\?"format\\?"\s*:\s*\\?"pev-host-enums-v1\\?"')


def assert_no_host_enums(label: str, entries) -> None:
    """Fail the build if any archive entry carries host enum catalog data or a marker."""
    for name, data in entries:
        base = str(name).replace("\\", "/").rsplit("/", 1)[-1].lower()
        if base == "host-enums.json" or (base.startswith("host-enums.") and base.endswith(".json")):
            raise RuntimeError(f"{label} contains a host enum catalog file: {name}")
        if isinstance(data, str):
            data = data.encode("utf-8")
        if HOST_ENUMS_EMBED_MARKER.search(data):
            raise RuntimeError(f"{label} entry {name!r} contains embedded host enum data or marker")
        if str(name).lower().endswith((".mjs", ".js", ".cjs")) and b"host-enums.json" in data:
            raise RuntimeError(f"{label} bundle {name!r} references host-enums.json")


def _check_zip_has_no_host_enums(label: str, archive: Path) -> None:
    with zipfile.ZipFile(archive) as zf:
        assert_no_host_enums(label, ((info.filename, zf.read(info)) for info in zf.infolist()
                                     if not info.is_dir()))


def _third_party_notices() -> list[Path]:
    """Only reviewed top-level notices may enter a release ZIP.

    docs/third-party is a directory, not a trust boundary: gitignored local files
    (for example audit-leak.log or a key) must never be swept into Core or Studio.
    """
    directory = REPO / "docs" / "third-party"
    result = []
    for name in THIRD_PARTY_NOTICES:
        path = directory / name
        if not path.is_file() or path.is_symlink():
            raise RuntimeError(f"missing third-party notice: {name}")
        result.append(path)
    return result


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest().upper()


def write_zip_entry(zf: zipfile.ZipFile, name: str, data: bytes) -> None:
    """Fixed metadata makes repeated builds of identical bytes byte-identical."""
    zi = zipfile.ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
    zi.compress_type = zipfile.ZIP_DEFLATED
    zi.external_attr = 0o100644 << 16
    zf.writestr(zi, data)


def write_zip_file(zf: zipfile.ZipFile, source: Path, name: str) -> None:
    write_zip_entry(zf, name, source.read_bytes())


def run(cmd: list[str], cwd: Path = REPO, env: dict[str, str] | None = None) -> None:
    res = subprocess.run(cmd, cwd=str(cwd), env=env)
    if res.returncode != 0:
        raise RuntimeError(f"command failed ({res.returncode}): {' '.join(cmd)}")


def _check_studio_zip(studio_zip: Path, version: str, events_dir: Path) -> None:
    expected_templates = sorted(p.name for p in events_dir.glob("*.event"))
    with zipfile.ZipFile(studio_zip) as zf:
        names = zf.namelist()
        if not names or any(not n.startswith("PEV.Studio/") for n in names):
            raise RuntimeError("Studio ZIP root layout is wrong (expected single PEV.Studio/ root)")
        if any(n.endswith("/") for n in names):
            raise RuntimeError("Studio ZIP contains directory entries; expected files only")
        assert_no_host_enums("Studio ZIP", ((n, zf.read(n)) for n in names if not n.endswith("/")))
        info = json.loads(zf.read("PEV.Studio/Info.json").decode("utf-8"))
        if info.get("Version") != version:
            raise RuntimeError(f"Studio Info.json Version {info.get('Version')!r} != release {version}")
        for required in ("AI-EVENT-SPEC.md", "LICENSE", "README.md", "SHOWCASE.md",
                         "PEV.Studio.dll", "tools/pack_event.py", "studio/server/pack.py",
                         "tools/HostEnumCatalog/HostEnumCatalog.csproj", "tools/HostEnumCatalog/Program.cs",
                         "skills/pev-event-creator/SKILL.md", "skills/pev-event-creator/scripts/install.py"):
            if "PEV.Studio/" + required not in names:
                raise RuntimeError(f"Studio ZIP is missing {required}")
        for rel in ("tools/HostEnumCatalog/HostEnumCatalog.csproj", "tools/HostEnumCatalog/Program.cs"):
            if zf.read("PEV.Studio/" + rel) != (REPO / rel).read_bytes():
                raise RuntimeError(f"Studio ZIP embeds a stale local generator file: {rel}")
        spec = (REPO / "docs" / "AI-EVENT-SPEC.md").read_bytes()
        if zf.read("PEV.Studio/AI-EVENT-SPEC.md") != spec:
            raise RuntimeError("Studio ZIP embeds a stale AI-EVENT-SPEC.md")
        embedded = sorted(n.rsplit("/", 1)[1] for n in names
                          if n.startswith("PEV.Studio/template-events/") and n.endswith(".event"))
        if embedded != expected_templates:
            raise RuntimeError(f"Studio ZIP templates differ: {embedded} != {expected_templates}")
        for name in expected_templates:
            if zf.read("PEV.Studio/template-events/" + name) != (events_dir / name).read_bytes():
                raise RuntimeError(f"Studio ZIP embeds a stale template: {name}")
        skill_files = {}
        for rel in SKILL_FILES:
            path = REPO / "skills" / rel
            if not path.is_file() or path.is_symlink():
                raise RuntimeError(f"missing skill file: {rel}")
            skill_files["PEV.Studio/skills/" + rel] = path.read_bytes()
        actual_skill = {n for n in names if n.startswith("PEV.Studio/skills/")}
        if actual_skill != set(skill_files):
            raise RuntimeError(f"Studio ZIP skill set mismatch: {sorted(actual_skill ^ set(skill_files))}")
        for arc, data in skill_files.items():
            if zf.read(arc) != data:
                raise RuntimeError(f"Studio ZIP embeds a stale skill file: {arc}")
        notices = [n for n in names if n.startswith("PEV.Studio/THIRD-PARTY-NOTICES/")]
        expected_top = {f"PEV.Studio/THIRD-PARTY-NOTICES/{path.name}" for path in _third_party_notices()}
        actual_top = {n for n in notices if n.count("/") == 2}
        if actual_top != expected_top:
            raise RuntimeError(f"Studio ZIP third-party notice allowlist mismatch: {sorted(actual_top)}")
        for path in _third_party_notices():
            if zf.read(f"PEV.Studio/THIRD-PARTY-NOTICES/{path.name}") != path.read_bytes():
                raise RuntimeError(f"Studio ZIP has a stale third-party notice: {path.name}")
        npm_notices = [n for n in notices if n not in actual_top]
        if not npm_notices or any(not n.startswith("PEV.Studio/THIRD-PARTY-NOTICES/npm/") for n in npm_notices):
            raise RuntimeError("Studio ZIP has no npm third-party notices")
    print(f"Studio ZIP cross-check OK: {len(names)} entries, {len(expected_templates)} templates match fresh packages")


def _inventory(directory: Path) -> dict[str, tuple]:
    result = {}
    for p in sorted(directory.rglob("*")):
        rel = p.relative_to(directory).as_posix()
        if p.is_symlink():
            result[rel] = ("link", os.readlink(p))
        elif p.is_dir():
            result[rel] = ("dir",)
        elif p.is_file():
            result[rel] = ("file", p.stat().st_size, sha256_file(p))
    return result


def _expected_release_names(version: str) -> set[str]:
    return {f"PEV.Core-{version}.zip", f"PEV.Studio-{version}.zip", "SHA256SUMS.txt"} | {
        p.name for p in (REPO / "src" / "Events").glob("*.event")}


def _replace_allowed(out_dir: Path, version: str) -> bool:
    # Exact project-owned directory name only. A user directory such as dist/release-notes,
    # or a dist/release-3.0.0 containing files we did not generate, is never replaced.
    dist = (REPO / "dist").resolve()
    if out_dir.parent != dist or out_dir.name != f"release-{version}":
        return False
    expected = _expected_release_names(version)
    try:
        entries = list(out_dir.iterdir())
    except OSError:
        return False
    names = {entry.name for entry in entries}
    return (names == expected and
            all(entry.is_file() and not entry.is_symlink() for entry in entries))


def _restore_templates(backup: dict[Path, bytes | None]) -> None:
    for path, original in backup.items():
        try:
            if original is None:
                if path.exists(): path.unlink()
            else:
                path.write_bytes(original)
        except Exception as e:
            print(f"WARNING: could not restore template {path}: {e}", file=sys.stderr)


def _publish(staging: Path, out_dir: Path, out_existed: bool, out_was_empty: bool,
             initial_inventory: dict[str, tuple] | None) -> None:
    backup = None
    created_empty = False
    if out_existed and not out_was_empty:
        if not out_dir.is_dir() or _inventory(out_dir) != initial_inventory:
            raise RuntimeError("output directory changed during build; refusing to replace it")
        # Reserve a unique backup name in the same directory, then atomically rename the old
        # release aside. Nothing is deleted until the new release is in place.
        holder = Path(tempfile.mkdtemp(prefix=f".{out_dir.name}.backup-", dir=str(out_dir.parent)))
        holder.rmdir()
        backup = holder
        os.replace(out_dir, backup)
    elif out_existed and out_was_empty:
        if not out_dir.is_dir() or any(out_dir.iterdir()):
            raise RuntimeError("output directory changed during build; refusing to replace it")
        out_dir.rmdir()
        created_empty = True
    elif out_dir.exists():
        raise RuntimeError("output directory appeared during build; refusing to overwrite it")

    try:
        os.replace(staging, out_dir)
    except BaseException:
        if backup is not None and backup.exists() and not out_dir.exists():
            try:
                os.replace(backup, out_dir)
                backup = None
            except Exception as rollback_error:
                raise RuntimeError(f"publishing failed and rollback failed; previous release is preserved at {backup}") from rollback_error
        elif created_empty and not out_dir.exists():
            try: out_dir.mkdir()
            except Exception: pass
        raise
    if backup is not None:
        try:
            shutil.rmtree(backup)
        except Exception as e:
            print(f"WARNING: new release is in place, but old backup could not be deleted: {backup} ({e})", file=sys.stderr)


def _worktree_state() -> tuple[bool, str | None]:
    # An unpacked archive has no .git of its own. Do not let an enclosing parent Git
    # repository report an empty status for files that are actually outside its index.
    if not (REPO / ".git").exists():
        return False, None
    try:
        top = subprocess.run(["git", "rev-parse", "--show-toplevel"], cwd=str(REPO),
                             capture_output=True, text=True)
    except FileNotFoundError:
        return False, None
    if top.returncode != 0 or Path(top.stdout.strip()).resolve() != REPO:
        raise RuntimeError("git top-level directory is not this source tree; refusing to treat it as clean")
    res = subprocess.run(["git", "status", "--porcelain", "--untracked-files=all"], cwd=str(REPO),
                         capture_output=True, text=True)
    if res.returncode != 0:
        raise RuntimeError("git status failed; cannot verify that the worktree is clean")
    return True, res.stdout.strip()


def build_release(version: str, game_dir: str, out_dir: Path, replace: bool = False,
                  sync_templates: bool = False, allow_dirty: bool = False) -> None:
    if version != CORE_VERSION:
        raise ValueError(f"release version {version} does not match PEV.Core {CORE_VERSION}")
    has_git, dirty = _worktree_state()
    if not has_git and not allow_dirty:
        raise RuntimeError("source tree is not a git checkout; cannot verify a clean worktree "
                           "(pass --allow-dirty for a non-release candidate build)")
    if has_git and dirty and not allow_dirty:
        raise RuntimeError("tracked or untracked source changes are present; commit them first "
                           "(or pass --allow-dirty for a non-release candidate build)")
    if not has_git:
        dirty = "no-git-archive"
    game_dir = str(Path(game_dir).resolve())
    out_dir = Path(out_dir).resolve()
    if out_dir == REPO or out_dir in REPO.parents:
        raise ValueError("refusing to use the repository or one of its ancestors as --out")
    dist_dir = (REPO / "dist").resolve()
    if allow_dirty and (out_dir == dist_dir or dist_dir in out_dir.parents):
        raise ValueError("--allow-dirty candidate builds cannot write into the project's dist/ directory; "
                         "use an explicit output path outside dist")
    out_dir.parent.mkdir(parents=True, exist_ok=True)
    out_existed = out_dir.exists()
    out_was_empty = False
    initial_inventory = None
    if out_dir.exists():
        if not out_dir.is_dir():
            raise ValueError(f"--out is not a directory: {out_dir}")
        entries = list(out_dir.iterdir())
        out_was_empty = not entries
        if not out_was_empty and not replace:
            raise RuntimeError(f"output directory is not empty: {out_dir}; refusing to mix artifacts. "
                               "Use a fresh directory or pass --replace to rebuild it from scratch.")
        if not out_was_empty and replace and not _replace_allowed(out_dir, version):
            raise ValueError(f"--replace is only allowed for a project-owned dist/release-{version} "
                             "directory containing exactly our release artifacts; move extra files out "
                             "or use a fresh --out path")
        initial_inventory = _inventory(out_dir) if not out_was_empty else {}
    for assembly, expected in PINNED_DLL_SHA256.items():
        dependency = REPO / "packages" / "jint-lib" / assembly
        if not dependency.is_file():
            raise RuntimeError(f"{assembly} is missing; run `python tools/restore_dependencies.py` first")
        if sha256_file(dependency) != expected:
            raise RuntimeError(f"pinned dependency checksum mismatch: {assembly}")
    if not (REPO / "studio" / "node_modules").is_dir():
        raise RuntimeError("Studio dependencies are missing; run `cd studio && npm ci` before building a release")
    npm = shutil.which("npm")
    if not npm:
        raise RuntimeError("npm was not found on PATH; Node.js >= 22.18 and npm are required for a full release")
    staging = Path(tempfile.mkdtemp(prefix=f".{out_dir.name}.staging-", dir=str(out_dir.parent)))
    template_backup: dict[Path, bytes | None] = {}
    previous_host_enums = pack_event.get_host_enums_path()
    host_enum_temp = None
    try:
        # Official Enum: parameters are validated against a catalog generated locally from
        # this machine's game install into a temporary directory OUTSIDE the repository.
        # It is passed explicitly to pack_event and Studio's build environment, then
        # removed; it never enters the staging tree, release directory or any archive.
        host_enum_temp = tempfile.TemporaryDirectory(prefix="pev-host-enums-")
        host_enum_root = Path(host_enum_temp.name).resolve()
        if host_enum_root == REPO or REPO in host_enum_root.parents:
            raise RuntimeError(f"temporary host enum catalog must live outside the repository: {host_enum_root}")
        managed = Path(game_dir) / "A Dance of Fire and Ice_Data" / "Managed"
        if not managed.is_dir():
            raise RuntimeError(f"ADOFAI Managed directory not found: {managed}")
        host_enums_path = host_enum_root / "host-enums.json"
        run(["dotnet", "run", "--project", str(HOST_ENUMS_PROJECT), "-c", "Release", "--",
             str(managed), str(host_enums_path)])
        if not host_enums_path.is_file():
            raise RuntimeError("HostEnumCatalog did not produce the temporary local enum catalog")
        pack_event.set_host_enums_path(str(host_enums_path))
        _build_into(version, game_dir, staging, sync_templates, npm, template_backup, str(host_enums_path))
        _publish(staging, out_dir, out_existed, out_was_empty, initial_inventory)
        staging = None
    except BaseException:
        _restore_templates(template_backup)
        raise
    finally:
        pack_event.set_host_enums_path(previous_host_enums)
        if host_enum_temp is not None:
            host_enum_temp.cleanup()
        if staging is not None and staging.exists():
            shutil.rmtree(staging, ignore_errors=True)
    if template_backup:
        print("SOURCE SYNC: templates/generated docs were updated; commit them and rebuild from a clean checkout before releasing")
    if template_backup or dirty or allow_dirty:
        print(f"DIRTY/CANDIDATE OUTPUT WRITTEN (not a release-ready build): {out_dir}")
    else:
        print(f"RELEASE DIR READY: {out_dir}")


def _clean_build_outputs() -> None:
    """Remove gitignored build outputs so stale/tampered bin, obj, runtime or dist content
    can never be packed instead of a fresh build from the verified source tree."""
    for root in (REPO / "src", REPO / "studio" / "mod"):
        if not root.exists():
            continue
        candidates = sorted(root.rglob("*"), key=lambda p: len(p.parts))
        for path in candidates:
            if path.exists() and path.is_dir() and path.name in ("bin", "obj"):
                shutil.rmtree(path)
    for event_dir in (REPO / "src" / "Events").glob("*.event"):
        runtime = event_dir / "runtime"
        if runtime.is_dir():
            shutil.rmtree(runtime)
    studio_dist = REPO / "studio" / "dist"
    if studio_dist.exists():
        shutil.rmtree(studio_dist)


def _build_into(version: str, game_dir: str, out_dir: Path, sync_templates: bool, npm: str,
                template_backup: dict[Path, bytes | None], host_enums_path: str) -> None:

    _clean_build_outputs()
    # Reinstall Studio dependencies from package-lock before every build. node_modules is
    # gitignored, so a clean git status cannot prove it is untampered; npm ci removes the
    # tree and restores the lockfile-pinned packages before they can influence Studio ZIP.
    run([npm, "ci", "--no-audit", "--no-fund"], cwd=REPO / "studio")
    run([npm, "run", "check:mcp"], cwd=REPO / "studio")

    run([
        "dotnet", "build", str(CORE_PROJECT),
        "-c", "Release", f"-p:GameDir={game_dir}", "-p:NuGetAudit=false", "--nologo",
    ])
    # PEV.Host.ADOFAI holds the game-facing services and is loaded from the PEV.Core
    # install directory by Plugin.Load. It references Core compile-time only
    # (Private=false), so the ZIP still carries one Core and one Contracts copy.
    run([
        "dotnet", "build", str(HOST_PROJECT),
        "-c", "Release", f"-p:GameDir={game_dir}", "-p:NuGetAudit=false", "--nologo",
    ])

    bin_dir = REPO / "src" / "PEV.Core" / "bin" / "Release"
    core_dll = bin_dir / "PEV.Core.dll"
    contracts_dll = bin_dir / "PEV.Contracts.dll"
    jint_dll = bin_dir / "Jint.dll"
    acornima_dll = bin_dir / "Acornima.dll"
    host_bin_dir = REPO / "src" / "PEV.Host.ADOFAI" / "bin" / "Release"
    host_dll = host_bin_dir / "PEV.Host.ADOFAI.dll"
    host_xml = host_bin_dir / "PEV.Host.ADOFAI.xml"
    for p in (core_dll, contracts_dll, jint_dll, acornima_dll, host_dll):
        if not p.is_file():
            raise FileNotFoundError(f"missing release output: {p}")
    if (sha256_file(jint_dll) != PINNED_DLL_SHA256["Jint.dll"] or
            sha256_file(acornima_dll) != PINNED_DLL_SHA256["Acornima.dll"]):
        raise RuntimeError("freshly built Jint/Acornima output does not match the pinned SHA-256")

    if os.name == "nt":
        run([sys.executable, "-B", str(REPO / "tools" / "check_contracts_abi.py"),
             str(contracts_dll), "--game-dir", game_dir])
        run([sys.executable, "-B", str(REPO / "tools" / "check_host_abi.py"),
             str(host_dll), "--game-dir", game_dir])
    run([sys.executable, "-B", str(REPO / "tools" / "check_script_api.py")])
    run([sys.executable, "-B", str(REPO / "tools" / "check_core_boundary.py")])
    run([sys.executable, "-B", str(REPO / "tools" / "check_official_events.py")])
    run([sys.executable, "-B", str(REPO / "tools" / "check_manifest_contract.py")])
    run([sys.executable, "-B", str(REPO / "tools" / "check_storage_contract.py")])

    info_json = json.dumps({
        "Id": "PEV.Core",
        "DisplayName": "Programmable Events Core",
        "Author": "ShakeCrane",
        "Version": version,
        "ManagerVersion": "0.27.0",
        "AssemblyName": "PEV.Core.dll",
        "EntryMethod": "PEV.Core.Plugin.Load",
    }, indent=2) + "\n"

    zip_path = out_dir / f"PEV.Core-{version}.zip"
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        write_zip_entry(zf, "PEV.Core/Info.json", info_json.encode("utf-8"))
        write_zip_file(zf, REPO / "LICENSE", "PEV.Core/LICENSE")
        for notice in _third_party_notices():
            write_zip_file(zf, notice, f"PEV.Core/THIRD-PARTY-NOTICES/{notice.name}")
        for f in (core_dll, contracts_dll, jint_dll, acornima_dll):
            write_zip_file(zf, f, f"PEV.Core/{f.name}")
        write_zip_file(zf, host_dll, f"PEV.Core/{host_dll.name}")
        if host_xml.is_file():
            write_zip_file(zf, host_xml, f"PEV.Core/{host_xml.name}")

    with zipfile.ZipFile(zip_path) as zf:
        names = zf.namelist()
        expected_notices = {f"PEV.Core/THIRD-PARTY-NOTICES/{path.name}" for path in _third_party_notices()}
        actual_notices = {n for n in names if n.startswith("PEV.Core/THIRD-PARTY-NOTICES/")}
        if actual_notices != expected_notices:
            raise RuntimeError(f"Core ZIP third-party notice allowlist mismatch: {sorted(actual_notices)}")
        for path in _third_party_notices():
            if zf.read(f"PEV.Core/THIRD-PARTY-NOTICES/{path.name}") != path.read_bytes():
                raise RuntimeError(f"Core ZIP has a stale third-party notice: {path.name}")
        assert_no_host_enums("Core ZIP", ((info.filename, zf.read(info)) for info in zf.infolist()
                                         if not info.is_dir()))

    print(f"RELEASE ZIP: {zip_path} ({zip_path.stat().st_size} bytes)")
    print(f"  PEV.Core.dll      SHA-256: {sha256_file(core_dll)}")
    print(f"  PEV.Contracts.dll SHA-256: {sha256_file(contracts_dll)}")
    print(f"  PEV.Host.ADOFAI.dll SHA-256: {sha256_file(host_dll)}")

    # Build native event modules and pack all 7 sample .event packages
    for csproj in sorted((REPO / "src" / "Events").glob("*/*.csproj")):
        run([
            "dotnet", "build", str(csproj),
            "-c", "Release", f"-p:GameDir={game_dir}", "-p:NuGetAudit=false", "--nologo",
        ])

    event_dirs = sorted((REPO / "src" / "Events").glob("*.event"))
    for event_dir in event_dirs:
        event_archive = out_dir / event_dir.name
        pack_event.pack(str(event_dir), str(event_archive))
        _check_zip_has_no_host_enums(f"event package {event_dir.name}", event_archive)

    # Studio embeds the committed templates, so they must be byte-identical to
    # the packages built from this tree before Studio is packed.
    for event_dir in event_dirs:
        fresh = out_dir / event_dir.name
        template = REPO / "template-events" / event_dir.name
        if sync_templates:
            template.parent.mkdir(parents=True, exist_ok=True)
            old = template.read_bytes() if template.is_file() else None
            if old != fresh.read_bytes():
                if template not in template_backup:
                    template_backup[template] = old
                template.write_bytes(fresh.read_bytes())
        elif not template.is_file() or template.read_bytes() != fresh.read_bytes():
            raise RuntimeError(f"template-events/{event_dir.name} is stale; run with --sync-templates "
                               "and commit the updated templates, then rebuild")

    env = dict(os.environ)
    env["ADOFAI_GAME_DIR"] = game_dir
    env["PEV_HOST_ENUMS_PATH"] = host_enums_path
    for generated in (REPO / "docs" / "AI-EVENT-SPEC.md", REPO / "llms.txt"):
        if generated not in template_backup:
            template_backup[generated] = generated.read_bytes() if generated.is_file() else None
    run([npm, "run", "build"], cwd=REPO / "studio", env=env)
    for generated in (REPO / "docs" / "AI-EVENT-SPEC.md", REPO / "llms.txt"):
        if generated in template_backup:
            current = generated.read_bytes() if generated.is_file() else None
            if current == template_backup[generated]:
                del template_backup[generated]
    studio_zip = REPO / "studio" / "dist" / "PEV.Studio.zip"
    if not studio_zip.is_file():
        raise FileNotFoundError(f"Studio build did not produce {studio_zip}")
    _check_studio_zip(studio_zip, version, out_dir)
    shutil.copyfile(studio_zip, out_dir / f"PEV.Studio-{version}.zip")

    artifacts = sorted(p for p in out_dir.iterdir() if p.is_file())
    expected = {f"PEV.Core-{version}.zip", f"PEV.Studio-{version}.zip"} | {p.name for p in event_dirs}
    if {p.name for p in artifacts} != expected:
        raise RuntimeError(f"release artifact set mismatch: {sorted(p.name for p in artifacts)}")
    sums = out_dir / "SHA256SUMS.txt"
    sums.write_text("".join(f"{sha256_file(p)} *{p.name}\n" for p in artifacts),
                    encoding="utf-8", newline="\n")
    print(f"RELEASE SHA256SUMS: {sums} ({len(artifacts)} artifacts)")
    for p in artifacts:
        print(f"  {p.name}  {sha256_file(p)}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Build the complete PEV release directory.")
    parser.add_argument("--version", default=CORE_VERSION)
    parser.add_argument("--game-dir", default=os.environ.get("ADOFAI_GAME_DIR", ""))
    parser.add_argument("--out", type=Path)
    parser.add_argument("--replace", action="store_true",
                        help="replace an existing --out directory only after a successful staged build")
    parser.add_argument("--sync-templates", action="store_true",
                        help="overwrite template-events with freshly built packages before packing Studio")
    parser.add_argument("--allow-dirty", action="store_true",
                        help="allow a non-release candidate build from a dirty worktree")
    args = parser.parse_args()
    if not args.game_dir:
        parser.error("specify --game-dir or set ADOFAI_GAME_DIR")
    build_release(args.version, args.game_dir, args.out or REPO / "dist" / f"release-{args.version}",
                  replace=args.replace, sync_templates=args.sync_templates, allow_dirty=args.allow_dirty)
    return 0


if __name__ == "__main__":
    sys.exit(main())
