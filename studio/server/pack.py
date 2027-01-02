"""Studio's ZIP adapter. Run with isolated Python in a private exchange directory."""

import json
import os
import re
import shutil
import stat
import struct
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO / "tools"))
import pack_event as pev

MIB = pev.MIB
TEXT = {".js", ".mjs", ".cjs", ".cs", ".shader", ".shaderlab", ".compute", ".cg", ".cginc",
        ".hlsl", ".hlsli", ".glsl", ".vert", ".frag"}


def check_names(entries):
    if len(entries) > pev.MAX_ENTRIES or sum(46 + len(n.encode()) for n, _ in entries) > 2 * MIB:
        raise ValueError("too many entries or ZIP directory exceeds 2 MiB")
    seen = {}
    for name, directory in entries:
        if (pev.norm_rel(name) != name or re.search(r"[\x7f-\x9f]", name) or
                re.search(r"(?:^|/)con(?:in|out)\$ *(?:\.|/|$)", name, re.I)):
            raise ValueError(f"unsafe package path: {name!r}")
        key = tuple(pev._ordinal_key(part) for part in name.split("/"))
        if key in seen:
            raise ValueError(f"duplicate archive entry: {name}")
        seen[key] = directory
    for key in seen:
        if any(seen.get(key[:i]) is False for i in range(1, len(key))):
            raise ValueError("a package file is also a directory")


def check_size(name, size, total):
    limit = 2 if name.lower() == "manifest.json" else 64
    if size > limit * MIB or total + size > pev.MAX_PACKAGE_BYTES:
        raise ValueError(f"package expansion limit exceeded: {name}")
    return total + size


def archive_count(stream):
    # As in PackageFiles.CheckArchive, cap the directory *before* ZipFile materializes it.
    size = stream.seek(0, os.SEEK_END)
    if size > pev.MAX_PACKAGE_BYTES:
        raise ValueError("package archive exceeds 128 MiB")
    stream.seek(max(0, size - 65535 - 22 - 20))  # include space for a ZIP64 locator
    tail = stream.read()
    end = tail.rfind(b"PK\x05\x06")
    if end < 0 or end + 22 > len(tail):
        raise ValueError("invalid ZIP directory")
    disk, start_disk, here, count, length, offset, comment = struct.unpack_from("<4H2IH", tail, end + 4)
    if (disk or start_disk or here != count or count > pev.MAX_ENTRIES or length > 2 * MIB or
            end + 22 + comment != len(tail) or offset + length + 22 + comment != size or
            (end >= 20 and tail[end - 20:end - 16] == b"PK\x06\x07")):
        raise ValueError("unsupported or oversized ZIP directory")
    return count


def read_zip():
    with open("package.event", "rb") as stream:
        count = archive_count(stream)
        with zipfile.ZipFile(stream) as archive:
            entries = archive.infolist()
            if len(entries) != count or sum(z.compress_size for z in entries) > pev.MAX_PACKAGE_BYTES:
                raise ValueError("invalid ZIP entry count or compressed size")
            check_names([(z.orig_filename.removesuffix("/"), z.is_dir()) for z in entries])
            total = 0
            for z in entries:
                mode = stat.S_IFMT(z.external_attr >> 16)
                if (z.filename != z.orig_filename or z.flag_bits & 1 or z.external_attr & 0x400 or
                        mode not in (0, stat.S_IFDIR if z.is_dir() else stat.S_IFREG) or
                        z.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED) or
                        (z.is_dir() and z.file_size)):
                    raise ValueError(f"linked or unsupported ZIP entry: {z.orig_filename!r}")
                total = check_size(z.filename, z.file_size, total)
                if z.compress_type == zipfile.ZIP_STORED and z.compress_size != z.file_size:
                    raise ValueError(f"invalid stored ZIP entry length: {z.filename}")
            # Finish all CRC and length checks before creating any workspace files.
            files = {}
            for z in entries:
                with archive.open(z) as source:
                    data = source.read(z.file_size + 1)
                if len(data) != z.file_size:
                    raise ValueError(f"invalid ZIP entry length: {z.filename}")
                if not z.is_dir():
                    files[z.filename] = data
            return files


def validate(files):
    # The CLI's collect_files filters development files. Studio already has an explicit
    # inventory, so use the same validator/hash callbacks on the exact bytes being shipped.
    manifest, _, sha = pev._validate(files, files.__getitem__, lambda name: len(files[name]))
    json.dumps(manifest, allow_nan=False)  # Python also accepts NaN/Infinity, JSON.parse doesn't.
    return manifest, sha


def directory(path, create=False):
    # lstat each component before descending, including any Windows junctions.
    for parent in (*reversed(path.parents), path):
        try:
            info = pev._check_entry(parent)
        except FileNotFoundError:
            if not create:
                raise
            parent.mkdir()
            continue
        if not stat.S_ISDIR(info.st_mode):
            raise ValueError(f"not a directory: {parent}")


def unpack(assets):
    files = read_zip()
    manifest, _ = validate(files)
    filename = next(name for name in files if name.lower() == "manifest.json")
    scripts = {pev._ordinal_key(item["script"].strip().replace("\\", "/"))
               for item in [manifest.get("runtime", {}), *(manifest.get("events") or [manifest])]
               if isinstance(item.get("script"), str)}
    directory(assets, create=True)
    if any(assets.iterdir()):
        raise ValueError("asset directory must be empty")
    Path("manifest.json").write_bytes(files.pop(filename))
    sources, binaries = [], []
    for name, data in files.items():
        if Path(name).suffix.lower() in TEXT or pev._ordinal_key(name) in scripts:
            try:
                data.decode("utf-8")
            except UnicodeDecodeError:
                pass  # keep non-UTF-8 files byte-for-byte as assets
            else:
                Path(str(len(sources))).write_bytes(data)
                sources.append(name)
                continue
        target = assets / name
        directory(target.parent, create=True)
        with target.open("xb") as out:
            out.write(data)
        binaries.append(name)
    return {"manifest": filename, "sources": sources, "assets": binaries}


def build_native(name, sources):
    if not re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_.-]*", name) or name.endswith("."):
        raise ValueError("invalid native assembly name")
    game = os.environ.get("ADOFAI_GAME_DIR")
    if not game or not Path(game).is_absolute():
        raise ValueError("Set ADOFAI_GAME_DIR to your ADOFAI installation for native builds")
    managed = Path(game) / "A Dance of Fire and Ice_Data" / "Managed"
    if not (managed / "UnityEngine.CoreModule.dll").is_file():
        raise ValueError("missing UnityEngine.CoreModule.dll under ADOFAI_GAME_DIR")
    candidates = [Path(game) / "Mods" / "PEV.Core" / "PEV.Contracts.dll",
                  REPO / "src/PEV.Contracts/bin/Release/PEV.Contracts.dll",
                  REPO / "src/PEV.Core/bin/Release/PEV.Contracts.dll"]
    contracts = next((p for p in candidates if p.is_file()), None)
    if not contracts:
        raise ValueError("Install PEV.Core under ADOFAI_GAME_DIR/Mods or build PEV.Contracts in Release")
    # Official native effects (for example NoiseField) also use the concrete Host
    # services shipped in Core ZIP / built here. Expose Host when present so Studio
    # can compile them without weakening the default Contracts-only environment.
    host_candidates = [Path(game) / "Mods" / "PEV.Core" / "PEV.Host.ADOFAI.dll",
                       REPO / "src/PEV.Host.ADOFAI/bin/Release/PEV.Host.ADOFAI.dll",
                       REPO / "src/PEV.Core/bin/Release/PEV.Host.ADOFAI.dll"]
    host = next((p for p in host_candidates if p.is_file()), None)

    # Only controlled names enter the build tree. In particular no package paths, DLLs,
    # response files, projects, analyzers, props or targets are passed to MSBuild.
    build = Path("native")
    build.mkdir()
    refs = build / "refs"
    refs.mkdir()
    shutil.copyfile(contracts, refs / "PEV.Contracts.dll")
    if host is not None:
        shutil.copyfile(host, refs / "PEV.Host.ADOFAI.dll")
    for dll in managed.glob("UnityEngine*.dll"):
        if re.fullmatch(r"UnityEngine(?:\.[A-Za-z0-9_]+)*\.dll", dll.name):
            shutil.copyfile(dll, refs / dll.name)
    for i, data in enumerate(sources):
        (build / f"Source{i}.cs").write_bytes(data)
    (build / "Module.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <AssemblyName>{name}</AssemblyName>
    <LangVersion>latest</LangVersion>
    <EnableDefaultItems>false</EnableDefaultItems>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
    <DebugType>none</DebugType>
    <RunAnalyzers>false</RunAnalyzers>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Source*.cs" />
    <Reference Include="refs/*.dll" Private="false" />
  </ItemGroup>
</Project>""", encoding="utf-8")
    with (build / "build.log").open("w+b") as log:
        result = subprocess.run([
            "dotnet", "build", "Module.csproj", "-c", "Release", "--nologo", "-v:q",
            "--disable-build-servers", "-noAutoResponse", "-p:NuGetAudit=false",
            "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
            "-p:ImportDirectoryPackagesProps=false",
        ], cwd=build, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT, timeout=120)
        if result.returncode:
            log.seek(0)
            raise ValueError("Native build failed: " + log.read(8192).decode("utf-8", "replace"))
    return pev._read_entry(build / "bin/Release/net48" / f"{name}.dll")


def pack(assets, output, native):
    index = json.loads(Path("index.json").read_bytes())
    filename, sources = index["manifest"], index["sources"]
    if filename.lower() != "manifest.json" or not output.is_absolute():
        raise ValueError("invalid manifest or output path")
    paths = [(filename, Path("manifest.json"))]
    paths.extend((name, Path(str(i))) for i, name in enumerate(sources))
    paths.extend((name, assets / name) for name in index["assets"])
    check_names([(name, False) for name, _ in paths])
    files = {}
    total = 0
    for name, path in paths:
        if path.is_absolute():
            directory(path.parent)
            if path == output:
                raise ValueError("output would overwrite an asset")
        data = pev._read_entry(path)
        total = check_size(name, len(data), total)
        files[name] = data

    cs = [files[name] for name in sources if name.lower().endswith(".cs")]
    if native and cs:
        doc = json.loads(files[filename].decode("utf-8-sig"), object_pairs_hook=pev._unique_object)
        runtime = doc.get("runtime", {})
        if runtime.get("tier", "script").strip().lower() in ("native", "hybrid"):
            assembly = pev.norm_rel(runtime.get("assembly"))
            key = pev._ordinal_key(assembly)
            target = next((n for n in files if pev._ordinal_key(n) == key), assembly)
            # Validate the declared location, entry type and all other resources before dotnet.
            files.setdefault(target, b"")
            check_names([(name, False) for name in files])
            validate(files)
            dll = build_native(Path(target).stem, cs)
            check_size(target, len(dll), total - len(files[target]))
            files[target] = dll

    _, sha = validate(files)
    content = pev.content_sha256_v1(files, files.__getitem__)
    directory(output.parent, create=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
        archive = Path(tmp) / "package.event"
        with zipfile.ZipFile(archive, "w") as zf:
            for name in sorted(files):
                entry = zipfile.ZipInfo(name, date_time=(2026, 1, 1, 0, 0, 0))
                zf.writestr(entry, files[name], compress_type=zipfile.ZIP_DEFLATED)
        size = archive.stat().st_size
        if size > pev.MAX_PACKAGE_BYTES:
            raise ValueError("compressed package exceeds 128 MiB")
        os.replace(archive, output)
    result = {"contentSha256V1": content, "size": size}
    if sha:
        result["sha256"] = sha
    return result


if __name__ == "__main__":
    try:
        root = Path(sys.argv[2])
        if sys.argv[1] == "unpack":
            result = unpack(root)
        else:
            result = pack(root, Path(sys.argv[3]), sys.argv[4:] == ["--native"])
        print(json.dumps(result, ensure_ascii=False))
    except Exception as error:
        sys.exit(str(error)[:8192])
