#!/usr/bin/env python3
"""Collect exact resolved NuGet versions and available notices without downloading packages (macOS and Windows).

Usage: collect-macos-managed-notices.py <project.assets.json> <destination> <runtime identifier>
"""
import json
from pathlib import Path
import shutil
import sys
import xml.etree.ElementTree as ET


assets_path, destination = map(Path, sys.argv[1:3])
runtime_pack = f"Microsoft.NETCore.App.Runtime.{sys.argv[3]}"
assets = json.loads(assets_path.read_text(encoding="utf-8"))
destination.mkdir(parents=True, exist_ok=True)
packages = []
for identity, library in sorted(assets["libraries"].items()):
    if library["type"] != "package":
        continue
    roots = [Path(root) / library["path"] for root in assets["packageFolders"]]
    root = next((candidate for candidate in roots if candidate.is_dir()), None)
    if root is None:
        raise RuntimeError(f"Resolved package is missing: {identity}")
    record = {"package": identity, "sha512": library.get("sha512"), "notices": []}
    for name in library.get("files", []):
        source = root / name
        basename = source.name.lower()
        if source.is_file() and (basename.endswith(".nuspec") or any(term in basename for term in ("license", "copying", "notice", "copyright"))):
            relative = Path(identity) / name
            target = destination / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, target)
            record["notices"].append(relative.as_posix())
            if basename.endswith(".nuspec"):
                document = ET.parse(source)
                for element in document.iter():
                    tag = element.tag.rsplit("}", 1)[-1]
                    if tag in {"license", "licenseUrl", "projectUrl", "copyright"}:
                        record[tag] = {"value": element.text, **element.attrib}
    packages.append(record)

# A self-contained app ships the .NET runtime, which NuGet lists as a download rather than as a library.
versions = {dependency["version"].strip("[]").split(",")[0] for framework in assets["project"]["frameworks"].values()
            for dependency in framework.get("downloadDependencies") or [] if dependency["name"] == runtime_pack}
if len(versions) != 1:
    raise RuntimeError(f"Expected one resolved version of {runtime_pack}; found {sorted(versions)}")
version = versions.pop()
roots = [Path(root) / runtime_pack.lower() / version for root in assets["packageFolders"]]
root = next((candidate for candidate in roots if candidate.is_dir()), None)
if root is None:
    raise RuntimeError(f"Resolved package is missing: {runtime_pack}/{version}")
target = destination / "dotnet-runtime"
target.mkdir(exist_ok=True)
notices = ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")
for name in notices:
    shutil.copy2(root / name, target / name)
packages.append({"package": f"{runtime_pack}/{version}", "notices": [f"{target.name}/{name}" for name in notices]})

(destination / "manifest.json").write_text(json.dumps(packages, indent=2) + "\n", encoding="utf-8")
print(f"Collected provenance and available notices for {len(packages)} NuGet packages.")
