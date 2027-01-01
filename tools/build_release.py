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
CORE_VERSION = ET.parse(CORE_PROJECT).findtext("PropertyGroup/Version")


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
        info = json.loads(zf.read("PEV.Studio/Info.json").decode("utf-8"))
        if info.get("Version") != version:
            raise RuntimeError(f"Studio Info.json Version {info.get('Version')!r} != release {version}")
        for required in ("AI-EVENT-SPEC.md", "LICENSE", "README.md", "SHOWCASE.md",
                         "PEV.Studio.dll", "tools/pack_event.py", "studio/server/pack.py"):
            if "PEV.Studio/" + required not in names:
                raise RuntimeError(f"Studio ZIP is missing {required}")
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
        notices = [n for n in names if n.startswith("PEV.Studio/THIRD-PARTY-NOTICES/")]
        if not any(n.startswith("PEV.Studio/THIRD-PARTY-NOTICES/npm/") for n in notices):
            raise RuntimeError("Studio ZIP has no npm third-party notices")
    print(f"Studio ZIP cross-check OK: {len(names)} entries, {len(expected_templates)} templates match fresh packages")


def build_release(version: str, game_dir: str, out_dir: Path, replace: bool = False,
                  sync_templates: bool = False) -> None:
    if version != CORE_VERSION:
        raise ValueError(f"release version {version} does not match PEV.Core {CORE_VERSION}")
    game_dir = str(Path(game_dir).resolve())
    out_dir = Path(out_dir).resolve()
    if out_dir == REPO or out_dir in REPO.parents:
        raise ValueError("refusing to use the repository or one of its ancestors as --out")
    out_dir.parent.mkdir(parents=True, exist_ok=True)
    if out_dir.exists():
        if not out_dir.is_dir():
            raise ValueError(f"--out is not a directory: {out_dir}")
        if any(out_dir.iterdir()) and not replace:
            raise RuntimeError(f"output directory is not empty: {out_dir}; refusing to mix artifacts. "
                               "Use a fresh directory or pass --replace to rebuild it from scratch.")
    if not (REPO / "studio" / "node_modules").is_dir():
        raise RuntimeError("Studio dependencies are missing; run `cd studio && npm ci` before building a release")
    npm = shutil.which("npm")
    if not npm:
        raise RuntimeError("npm was not found on PATH; Node.js >= 22.18 and npm are required for a full release")
    staging = Path(tempfile.mkdtemp(prefix=f".{out_dir.name}.staging-", dir=str(out_dir.parent)))
    try:
        _build_into(version, game_dir, staging, replace, sync_templates, npm)
        if out_dir.exists():
            shutil.rmtree(out_dir)
        os.replace(staging, out_dir)
        staging = None
    finally:
        if staging is not None and staging.exists():
            shutil.rmtree(staging, ignore_errors=True)
    print(f"RELEASE DIR READY: {out_dir}")


def _build_into(version: str, game_dir: str, out_dir: Path, replace: bool,
                sync_templates: bool, npm: str) -> None:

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

    if os.name == "nt":
        run([sys.executable, "-B", str(REPO / "tools" / "check_contracts_abi.py"),
             str(contracts_dll), "--game-dir", game_dir])
        run([sys.executable, "-B", str(REPO / "tools" / "check_host_abi.py"),
             str(host_dll), "--game-dir", game_dir])
    run([sys.executable, "-B", str(REPO / "tools" / "check_script_api.py")])
    run([sys.executable, "-B", str(REPO / "tools" / "check_core_boundary.py")])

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
        for notice in sorted((REPO / "docs" / "third-party").glob("*")):
            if notice.is_file():
                write_zip_file(zf, notice, f"PEV.Core/THIRD-PARTY-NOTICES/{notice.name}")
        for f in (core_dll, contracts_dll, jint_dll, acornima_dll):
            write_zip_file(zf, f, f"PEV.Core/{f.name}")
        write_zip_file(zf, host_dll, f"PEV.Core/{host_dll.name}")
        if host_xml.is_file():
            write_zip_file(zf, host_xml, f"PEV.Core/{host_xml.name}")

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
        pack_event.pack(str(event_dir), str(out_dir / event_dir.name))

    # Studio embeds the committed templates, so they must be byte-identical to
    # the packages built from this tree before Studio is packed.
    for event_dir in event_dirs:
        fresh = out_dir / event_dir.name
        template = REPO / "template-events" / event_dir.name
        if sync_templates:
            template.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(fresh, template)
        elif not template.is_file() or template.read_bytes() != fresh.read_bytes():
            raise RuntimeError(f"template-events/{event_dir.name} is stale; run with --sync-templates "
                               "and commit the updated templates, then rebuild")

    env = dict(os.environ)
    env["ADOFAI_GAME_DIR"] = game_dir
    run([npm, "run", "build"], cwd=REPO / "studio", env=env)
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
    args = parser.parse_args()
    if not args.game_dir:
        parser.error("specify --game-dir or set ADOFAI_GAME_DIR")
    build_release(args.version, args.game_dir, args.out or REPO / "dist" / f"release-{args.version}",
                  replace=args.replace, sync_templates=args.sync_templates)
    return 0


if __name__ == "__main__":
    sys.exit(main())
