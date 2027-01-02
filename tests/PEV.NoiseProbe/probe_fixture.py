#!/usr/bin/env python3
"""Fixture support for tools/test_noise_probe.ps1.

Two explicitly derived inputs are produced here:
* trusted: candidate native package AssemblySha256 records (the same
  runtime/*.dll lowercase-path + NUL + bytes hash as Core/EventLoader.cs).
* legacy: synthetic old-format fixture metadata derived from the ACTUAL
  packages in dist/release-2.0.0 or dist/release-2.1.0. The resulting JSON
  only records their packageId/file/version/fingerprints; it is not a chart
  saved by the old runtime.
"""
import argparse
import datetime
import hashlib
import json
import pathlib
import sys
import zipfile


def read_archive(event_path):
    manifest = None
    files = {}
    dlls = {}
    with zipfile.ZipFile(event_path) as archive:
        for info in archive.infolist():
            if info.is_dir():
                continue
            name = info.filename.replace("\\", "/")
            body = archive.read(info)
            files[name] = body
            if name == "manifest.json":
                manifest = json.loads(body.decode("utf-8-sig"))
            if name.lower().startswith("runtime/") and name.lower().endswith(".dll"):
                dlls[name] = body
    if manifest is None:
        raise SystemExit(f"manifest.json missing from {event_path}")
    return manifest, files, dlls


def assembly_sha256(dlls):
    digest = hashlib.sha256()
    for name in sorted(dlls, key=str.lower):
        digest.update((name.lower() + "\0").encode("utf-8"))
        digest.update(dlls[name])
    return digest.hexdigest().upper()


def content_sha256_v1(files):
    digest = hashlib.sha256()
    for name in sorted(files, key=str):
        key = name.encode("utf-8")
        body = files[name]
        digest.update(len(key).to_bytes(4, "little"))
        digest.update(key)
        digest.update(len(body).to_bytes(4, "little"))
        digest.update(body)
    return digest.hexdigest().upper()


def package_id(manifest):
    return manifest.get("packageId") or manifest.get("id")


def command_trusted(args):
    packages_dir = pathlib.Path(args.packages)
    records = []
    for event_path in sorted(packages_dir.glob("*.event")):
        manifest, _files, dlls = read_archive(event_path)
        if (manifest.get("runtime") or {}).get("tier") != "native":
            continue
        if not dlls:
            raise SystemExit(f"native package has no runtime dll: {event_path.name}")
        pid = package_id(manifest)
        name = manifest.get("name") or {}
        records.append({
            "sha256": assembly_sha256(dlls),
            "packageId": pid,
            "eventName": name.get("en") or pid,
            "fileName": event_path.name,
        })
    if len(records) != 4:
        raise SystemExit(f"expected four native packages, found {len(records)} in {packages_dir}")
    now = datetime.datetime.now(datetime.timezone.utc).replace(microsecond=0).isoformat().replace("+00:00", "Z")
    trusted = {}
    for record in records:
        sha = record.pop("sha256")
        trusted[sha] = {
            "packageId": record["packageId"],
            "eventName": record["eventName"],
            "fileName": record["fileName"],
            "trustedAtUtc": now,
        }
    store = {"schema": 2, "trusted": trusted}
    out = pathlib.Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(store, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    for sha, record in trusted.items():
        print(f"trusted {record['packageId']} sha256={sha} file={record['fileName']}")


def command_legacy(args):
    release_dir = pathlib.Path(args.release_dir)
    version = args.version
    if version not in ("2.0.0", "2.1.0"):
        raise SystemExit(f"unsupported legacy fixture release {version}")
    packages = []
    for event_path in sorted(release_dir.glob("*.event")):
        manifest, files, dlls = read_archive(event_path)
        pid = package_id(manifest)
        native = (manifest.get("runtime") or {}).get("tier") == "native"
        assembly = assembly_sha256(dlls) if native else None
        content = content_sha256_v1(files) if version == "2.1.0" else None
        packages.append({
            "packageId": pid,
            "file": event_path.name,
            "version": manifest.get("version") or "2.0.0",
            "sha256": assembly,
            "contentSha256V1": content,
        })
    if len(packages) != 7:
        raise SystemExit(f"expected seven packages in {release_dir}, found {len(packages)}")
    fixture = {
        "schema": 1,
        "release": version,
        "source": f"dist/release-{version} actual .event archives",
        "origin": (
            f"SYNTHETIC old-format fixture derived from actual dist/release-{version} package fingerprints; "
            "NOT saved by the old runtime. Carriers are generated in the documented v2 pev2:/@PEV2 formats."
        ),
        "lockFormat": (
            "v2.0.0 locks: packageId/version/file; native packages carry assembly sha256, script packages are unhashed"
            if version == "2.0.0" else
            "v2.1.0 locks: packageId/version/file + contentSha256V1 for every package; native packages also carry old assembly sha256"
        ),
        "packages": packages,
    }
    out = pathlib.Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(fixture, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    for package in packages:
        print(
            f"legacy {version} {package['packageId']} sha256={package['sha256'] or '-'} "
            f"contentSha256V1={package['contentSha256V1'] or '-'}"
        )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    trusted = sub.add_parser("trusted")
    trusted.add_argument("--packages", required=True)
    trusted.add_argument("--out", required=True)
    legacy = sub.add_parser("legacy")
    legacy.add_argument("--release-dir", required=True)
    legacy.add_argument("--version", choices=("2.0.0", "2.1.0"), required=True)
    legacy.add_argument("--out", required=True)
    args = parser.parse_args()
    if args.command == "trusted":
        command_trusted(args)
    else:
        command_legacy(args)


if __name__ == "__main__":
    main()
