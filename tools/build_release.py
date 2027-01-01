#!/usr/bin/env python3
"""Build the PEV host ZIP and separate sample .event packages."""

import argparse
import hashlib
import json
import os
import subprocess
import sys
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


def run(cmd: list[str]) -> None:
    res = subprocess.run(cmd, cwd=str(REPO))
    if res.returncode != 0:
        raise RuntimeError(f"command failed ({res.returncode}): {' '.join(cmd)}")


def build_release(version: str, game_dir: str, out_dir: Path) -> None:
    if version != CORE_VERSION:
        raise ValueError(f"release version {version} does not match PEV.Core {CORE_VERSION}")
    game_dir = str(Path(game_dir).resolve())
    out_dir.mkdir(parents=True, exist_ok=True)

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

    for event_dir in sorted((REPO / "src" / "Events").glob("*.event")):
        pack_event.pack(str(event_dir), str(out_dir / event_dir.name))


def main() -> int:
    parser = argparse.ArgumentParser(description="Build PEV.Core release package.")
    parser.add_argument("--version", default=CORE_VERSION)
    parser.add_argument("--game-dir", default=os.environ.get("ADOFAI_GAME_DIR", ""))
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    if not args.game_dir:
        parser.error("specify --game-dir or set ADOFAI_GAME_DIR")
    build_release(args.version, args.game_dir, args.out or REPO / "dist" / f"release-{args.version}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
