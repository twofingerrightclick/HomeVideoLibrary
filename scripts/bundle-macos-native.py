#!/usr/bin/env python3
"""Prepare relocatable arm64 native dependencies; audit/sign an assembled macOS app.

Build-machine inputs only: Homebrew's five media tools and a VLC 3 application.
No package manager, downloads, or mutations of installed dependencies are performed.
"""

import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import plistlib
import re
import shutil
import subprocess
import sys
import tempfile


TOOLS = ("ffmpeg", "ffprobe", "mkvmerge", "mkvextract", "mkvpropedit")
SYSTEM_PREFIXES = ("/usr/lib/", "/System/Library/")
MACH_MAGIC = {b"\xcf\xfa\xed\xfe", b"\xce\xfa\xed\xfe", b"\xfe\xed\xfa\xcf", b"\xfe\xed\xfa\xce", b"\xca\xfe\xba\xbe", b"\xbe\xba\xfe\xca", b"\xca\xfe\xba\xbf"}
MINIMUM = (15, 0, 0)
REPO = Path(__file__).resolve().parent.parent
MAX_WORKERS = os.cpu_count() or 4


def parallel_map(func, items):
    items = list(items)
    if len(items) <= 1:
        return [func(item) for item in items]
    with ThreadPoolExecutor(max_workers=min(MAX_WORKERS, len(items))) as pool:
        return list(pool.map(func, items))


def run(*args):
    result = subprocess.run([str(arg) for arg in args], capture_output=True, text=True)
    if result.returncode:
        raise RuntimeError(f"Command failed: {args}\n{result.stdout}{result.stderr}")
    return result.stdout.strip()


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def is_macho(path):
    if path.is_symlink() or not path.is_file():
        return False
    with path.open("rb") as stream:
        return stream.read(4) in MACH_MAGIC


def normalize_excludes(root, exclude_subdirs):
    root = Path(root).resolve()
    excluded = []
    for rel in exclude_subdirs:
        rel_path = Path(rel)
        if rel_path.is_absolute():
            raise ValueError(f"--exclude-subdir must be a relative path under {root}: {rel}")
        candidate = (root / rel_path).resolve()
        if candidate == root or not candidate.is_relative_to(root):
            raise ValueError(f"--exclude-subdir must stay strictly inside {root}: {rel}")
        excluded.append(candidate)
    return tuple(excluded)


def walk_paths(root, exclude_subdirs=()):
    root = Path(root).resolve()
    excluded = normalize_excludes(root, exclude_subdirs) if exclude_subdirs else ()
    for dirpath, dirnames, filenames in os.walk(root):
        current = Path(dirpath)
        if excluded:
            dirnames[:] = sorted(
                name for name in dirnames
                if not any((current / name) == ex or (current / name).is_relative_to(ex) for ex in excluded)
            )
        else:
            dirnames.sort()
        for name in dirnames:
            yield current / name
        for name in sorted(filenames):
            yield current / name


def native_files(root, exclude_subdirs=()):
    return sorted(path for path in walk_paths(root, exclude_subdirs) if is_macho(path))


def system_reference(reference):
    return reference.startswith(SYSTEM_PREFIXES)


def inspect(path):
    architectures = run("/usr/bin/lipo", "-archs", path).split()
    if "arm64" not in architectures:
        raise RuntimeError(f"Missing arm64 slice: {path}: {architectures}")
    commands = run("/usr/bin/otool", "-arch", "arm64", "-l", path)
    dependencies, rpaths, minimums = [], [], []
    identity = None
    for block in re.split(r"Load command \d+\n", commands)[1:]:
        match = re.search(r"\bcmd (LC_\S+)", block)
        if not match:
            continue
        command = match.group(1)
        if command in {"LC_LOAD_DYLIB", "LC_LOAD_WEAK_DYLIB", "LC_REEXPORT_DYLIB", "LC_LOAD_UPWARD_DYLIB", "LC_LAZY_LOAD_DYLIB", "LC_ID_DYLIB"}:
            name = re.search(r"\bname (.+) \(offset \d+\)", block).group(1)
            if command == "LC_ID_DYLIB":
                identity = name
            else:
                dependencies.append(name)
        elif command == "LC_RPATH":
            rpaths.append(re.search(r"\bpath (.+) \(offset \d+\)", block).group(1))
        elif command == "LC_BUILD_VERSION":
            platform = re.search(r"\bplatform (\S+)", block).group(1)
            if platform not in {"1", "macos"}:
                raise RuntimeError(f"Not a macOS binary: {path}: platform {platform}")
            minimums.append(re.search(r"\bminos (\S+)", block).group(1))
        elif command == "LC_VERSION_MIN_MACOSX":
            minimums.append(re.search(r"\bversion (\S+)", block).group(1))
    if not minimums:
        raise RuntimeError(f"No macOS deployment target in {path}")
    for minimum in minimums:
        version = tuple(int(part) for part in minimum.split("."))
        if (version + (0, 0))[:3] > MINIMUM:
            raise RuntimeError(f"{path} needs macOS {minimum}; this package supports macOS 15.0")
    return {"architectures": architectures, "minimum_macos": max(minimums), "id": identity, "dependencies": dependencies, "rpaths": rpaths}


def expand(reference, loader, executable):
    return reference.replace("@loader_path", str(loader.parent)).replace("@executable_path", str(executable.parent))


def inventory(root, hash_cache=None):
    """Content hashes AND symlink targets/modes; timestamps never establish cache validity."""
    entries = []
    files_to_hash = []
    seen_to_hash = set()
    for path in sorted(root.rglob("*")):
        relative = str(path.relative_to(root))
        if path.is_symlink():
            entries.append((relative, "link", os.readlink(path), None))
        elif path.is_file():
            resolved = path.resolve()
            mode = path.stat().st_mode & 0o777
            entries.append((relative, "file", resolved, mode))
            if (hash_cache is None or resolved not in hash_cache) and resolved not in seen_to_hash:
                seen_to_hash.add(resolved)
                files_to_hash.append(resolved)
    computed = dict(zip(files_to_hash, parallel_map(sha256, files_to_hash))) if files_to_hash else {}
    if hash_cache is not None:
        hash_cache.update(computed)
    result = {}
    for relative, kind, value, mode in entries:
        if kind == "link":
            result[relative] = {"link": value}
        else:
            digest = hash_cache[value] if hash_cache is not None else computed[value]
            result[relative] = {"sha256": digest, "mode": mode}
    return result


def copy(source, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    if source.is_dir():
        shutil.copytree(source, destination, symlinks=True, dirs_exist_ok=True)
    else:
        shutil.copy2(source, destination)


class Bundle:
    def __init__(self, brew_bin, vlc_app):
        self.brew_bin = brew_bin
        self.vlc_app = vlc_app
        self.vlc = vlc_app / "Contents/MacOS"
        self.mapping = {}
        self.trees = {}
        self.metadata = {}
        self.edges = {}
        self.formulas = {}
        self.source_hashes = {}

    def add_tree(self, source, destination):
        self.trees[source] = destination
        for path in native_files(source):
            self.mapping[path.resolve()] = destination / path.relative_to(source)

    def locate(self, reference, source, metadata):
        executable = self.vlc / "VLC" if source.is_relative_to(self.vlc_app) else source
        if reference.startswith("@rpath/"):
            suffix = reference[len("@rpath/"):]
            candidates = [Path(expand(root, source, executable)) / suffix for root in metadata["rpaths"]]
            # VLC's distribution expects its launcher to supply the lib directory.
            candidates += [source.parent / suffix, self.vlc / "lib" / suffix, self.vlc_app / "Contents/Frameworks" / suffix]
        else:
            candidates = [Path(expand(reference, source, executable))]
        matches = [candidate.resolve() for candidate in candidates if candidate.is_file()]
        if not matches:
            raise RuntimeError(f"Cannot resolve {reference} loaded by {source}")
        return matches[0]

    def add_dependency(self, source):
        source = source.resolve()
        if source in self.mapping:
            return
        for parent in source.parents:
            if parent.suffix == ".framework":
                self.add_tree(parent, Path("Frameworks") / parent.name)
                return
        # Formula-qualified paths avoid collisions between unrelated dylibs.
        formula = self.formula_root(source)
        if formula is None:
            raise RuntimeError(f"Unexpected dependency outside Homebrew/VLC: {source}")
        self.mapping[source] = Path("lib") / formula.parent.name / source.name

    @staticmethod
    def formula_root(path):
        parts = path.parts
        if "Cellar" not in parts:
            return None
        index = parts.index("Cellar")
        return Path(*parts[:index + 3])

    def discover(self):
        for name in TOOLS:
            source = (self.brew_bin / name).resolve(strict=True)
            self.mapping[source] = Path("bin") / name
        with (self.vlc_app / "Contents/Info.plist").open("rb") as stream:
            self.vlc_version = plistlib.load(stream)["CFBundleShortVersionString"]
        if not self.vlc_version.startswith("3."):
            raise RuntimeError(f"LibVLC 3 is required; found {self.vlc_version}")
        for directory in ("lib", "plugins", "share"):
            source = self.vlc / directory
            if not source.is_dir():
                raise RuntimeError(f"Missing VLC runtime directory: {source}")
            self.add_tree(source, Path("vlc") / directory)
        while pending := sorted(set(self.mapping) - set(self.metadata)):
            inspected = parallel_map(inspect, pending)
            for source, metadata in zip(pending, inspected):
                self.metadata[source] = metadata
                edges = {}
                for reference in metadata["dependencies"]:
                    if system_reference(reference):
                        continue
                    target = self.locate(reference, source, metadata)
                    self.add_dependency(target)
                    edges[reference] = target
                self.edges[source] = edges
        destinations = list(self.mapping.values())
        if len(set(destinations)) != len(destinations):
            raise RuntimeError("Two source binaries map to the same bundle path")
        for source in self.mapping:
            formula = self.formula_root(source)
            if formula:
                self.formulas[formula] = Path("Licenses/Homebrew") / formula.parent.name / formula.name
        # Preserve MKVToolNix translations, including their copyright notices.
        mkv_root = self.formula_root((self.brew_bin / "mkvmerge").resolve())
        self.trees[mkv_root / "share/locale"] = Path("share/locale")

    def sources(self):
        hash_cache = {}
        notice_paths = [path for root in self.formulas for path in self.notice_files(root)]
        single_files = list(self.mapping) + notice_paths + [Path(__file__), REPO / "docs/macos-third-party.txt"]
        unique_files = list(dict.fromkeys(path.resolve() for path in single_files))
        for path, digest in zip(unique_files, parallel_map(sha256, unique_files)):
            hash_cache[path] = digest
        self.source_hashes = {source: hash_cache[source.resolve()] for source in self.mapping}
        sources = {str(source): {"sha256": self.source_hashes[source]} for source in self.mapping}
        for source in self.trees:
            sources[str(source)] = inventory(source, hash_cache=hash_cache)
        for path in notice_paths:
            sources[str(path)] = {"sha256": hash_cache[path.resolve()]}
        sources["bundler"] = hash_cache[Path(__file__).resolve()]
        sources["notices"] = inventory(REPO / "docs/licenses/macos", hash_cache=hash_cache)
        sources["third-party-notice"] = hash_cache[(REPO / "docs/macos-third-party.txt").resolve()]
        sources["vlc-version"] = self.vlc_version
        return sources

    @staticmethod
    def notice_files(root):
        # Retain the installed formula and bottle/source checksums, not just an upstream homepage.
        files = [path for path in root.iterdir() if path.is_file() and (path.name.upper().startswith(("COPYING", "LICENSE", "NOTICE", "AUTHORS", "COPYRIGHT", "README")) or path.name in {"INSTALL_RECEIPT.json", "sbom.spdx.json"})]
        files.extend((root / ".brew").glob("*.rb"))
        return sorted(files)

    def prepare(self, output, fingerprint):
        for source, destination in self.trees.items():
            copy(source, output / destination)
        for source, destination in self.mapping.items():
            if not (output / destination).exists():
                copy(source, output / destination)
        for root, destination in self.formulas.items():
            for source in self.notice_files(root):
                copy(source, output / destination / source.name)
        copy(REPO / "docs/licenses/macos", output / "Licenses/Upstream")
        copy(REPO / "docs/macos-third-party.txt", output / "Licenses/READ ME.txt")
        # Cached plugin indexes embed offsets from the original signed binaries. Let LibVLC rescan.
        for path in output.rglob("plugins.dat"):
            path.unlink()
        for path in sorted(output.rglob("_CodeSignature"), reverse=True):
            if path.is_dir():
                shutil.rmtree(path)

        def relocate(item):
            source, destination = item
            target = output / destination
            target.chmod(target.stat().st_mode | 0o200)
            metadata = self.metadata[source]
            if metadata["architectures"] != ["arm64"]:
                thin = target.with_name(target.name + ".arm64")
                run("/usr/bin/lipo", target, "-thin", "arm64", "-output", thin)
                thin.replace(target)
            arguments = []
            if metadata["id"]:
                arguments += ["-id", "@loader_path/" + target.name]
            for reference, dependency in self.edges[source].items():
                relocated = "@loader_path/" + os.path.relpath(output / self.mapping[dependency], target.parent)
                arguments += ["-change", reference, relocated]
            # All non-system dependencies are now loader-relative; remove build-machine search paths.
            for rpath in dict.fromkeys(metadata["rpaths"]):
                arguments += ["-delete_rpath", rpath]
            if arguments:
                run("/usr/bin/install_name_tool", *arguments, target)
            source_hash = self.source_hashes.get(source) or sha256(source)
            return {"path": str(destination), "source": str(source), "source_sha256": source_hash, **metadata}

        records = parallel_map(relocate, sorted(self.mapping.items()))
        manifest = {
            "architecture": "arm64", "minimum_macos": "15.0", "cache_key": fingerprint,
            "vlc": {"version": self.vlc_version, "source": str(self.vlc_app), "upstream": "https://download.videolan.org/pub/videolan/vlc/" + self.vlc_version + "/"},
            "tools": {},
            "homebrew_components": [{"name": root.parent.name, "version": root.name, "provenance": str(destination)} for root, destination in sorted(self.formulas.items())],
            "native_files": records,
            "redistribution": "Local build only. Collected notices and source URLs are not a complete corresponding-source distribution. See Licenses/READ ME.txt.",
        }
        sign(output)
        tool_versions = parallel_map(
            lambda name: run(output / "bin" / name, "-version" if name.startswith("ff") else "--version").splitlines()[0],
            TOOLS,
        )
        for name, version in zip(TOOLS, tool_versions):
            manifest["tools"][name] = version
        (output / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
        audit(output)


def thin_file(path):
    thin = path.with_name(path.name + ".arm64")
    run("/usr/bin/lipo", path, "-thin", "arm64", "-output", thin)
    thin.replace(path)


def thin_binaries(root, exclude_subdirs=(), reinspect_thinned=False):
    root = root.resolve()
    binaries = native_files(root, exclude_subdirs)
    inspected = dict(zip(binaries, parallel_map(inspect, binaries)))
    to_thin = [path for path in binaries if inspected[path]["architectures"] != ["arm64"]]
    if to_thin:
        parallel_map(thin_file, to_thin)
        if reinspect_thinned:
            for path, metadata in zip(to_thin, parallel_map(inspect, to_thin)):
                inspected[path] = metadata
    return inspected


def audit(root, exclude_subdirs=(), inspected=None):
    """Fail closed on external references, wrong architecture/OS, or escaping symlinks."""
    root = root.resolve()
    for path in walk_paths(root, exclude_subdirs):
        if path.is_symlink() and (not path.exists() or not path.resolve().is_relative_to(root)):
            raise RuntimeError(f"Broken or escaping symlink: {path}")
    binaries = native_files(root, exclude_subdirs)
    metadata_by_path = dict(inspected) if inspected is not None else {}
    missing = [path for path in binaries if path not in metadata_by_path]
    if missing:
        for path, metadata in zip(missing, parallel_map(inspect, missing)):
            metadata_by_path[path] = metadata
    executable = root / "Contents/MacOS/HomeVideoLibrary" if root.suffix == ".app" else root / "bin/ffmpeg"
    for path in binaries:
        metadata = metadata_by_path[path]
        if metadata["architectures"] != ["arm64"]:
            raise RuntimeError(f"Bundle must contain arm64 only: {path}: {metadata['architectures']}")
        for rpath in metadata["rpaths"]:
            resolved = Path(expand(rpath, path, executable)).resolve()
            if "@" in str(resolved) or not resolved.is_relative_to(root):
                raise RuntimeError(f"External runtime search path in {path}: {rpath}")
        for reference in metadata["dependencies"]:
            if system_reference(reference):
                continue
            if reference.startswith("@rpath/"):
                candidates = [Path(expand(rpath, path, executable)) / reference[len("@rpath/"):] for rpath in metadata["rpaths"]]
            elif reference.startswith(("@loader_path/", "@executable_path/")):
                candidates = [Path(expand(reference, path, executable))]
            else:
                raise RuntimeError(f"Non-relocatable dependency in {path}: {reference}")
            if not any(candidate.is_file() and candidate.resolve().is_relative_to(root) for candidate in candidates):
                raise RuntimeError(f"Unresolved bundled dependency in {path}: {reference}")
    print(f"Audited {len(binaries)} native files: arm64, macOS <= 15.0, no external non-system dependencies.", flush=True)


def is_bundle_executable(path):
    # Standard app/xpc/bundle layout: Contents/MacOS/<exe> with Contents/Info.plist.
    # Versioned framework layout: Versions/A/<exe> with Versions/A/Resources/Info.plist.
    # Flat bundle layout: <bundle>/<exe> with <bundle>/Info.plist.
    candidates = []
    if path.parent.name == "MacOS":
        candidates.append(path.parent.parent / "Info.plist")
    candidates.append(path.parent / "Resources" / "Info.plist")
    candidates.append(path.parent / "Info.plist")
    for plist in candidates:
        if plist.is_file():
            with plist.open("rb") as stream:
                if plistlib.load(stream).get("CFBundleExecutable") == path.name:
                    return True
    return False


def bundle_executable(bundle_dir):
    plist = bundle_dir / "Contents/Info.plist"
    if plist.is_file():
        with plist.open("rb") as stream:
            name = plistlib.load(stream).get("CFBundleExecutable")
        if name:
            return bundle_dir / "Contents/MacOS" / name
    return None


def sign_adhoc(path):
    # Replacing a vendor signature in place fails when codesign dislikes its timestamp (.NET 10.0.16's libclrgc.dylib:
    # "timestamps differ by 182 seconds"), so take it off first.
    run("/usr/bin/codesign", "--remove-signature", path)
    run("/usr/bin/codesign", "--force", "--sign", "-", path)


def sign(root, exclude_subdirs=(), skip_outer_app_sign=False):
    root = root.resolve()
    binaries = native_files(root, exclude_subdirs)
    # Sign leaves first. Do not rely on --deep to discover nested executable helpers in Resources.
    # Signing a bundle's main executable implicitly signs the whole enclosing bundle,
    # so defer it until its nested libraries/frameworks have been signed.
    leaves = [path for path in binaries if not is_bundle_executable(path)]
    parallel_map(sign_adhoc, leaves)
    containers = [
        path for path in walk_paths(root, exclude_subdirs)
        if path.is_dir() and not path.is_symlink() and path.suffix in {".framework", ".app", ".xpc", ".bundle"}
    ]
    for container in sorted(containers, key=lambda path: len(path.parts), reverse=True):
        run("/usr/bin/codesign", "--force", "--sign", "-", container)
    if root.suffix == ".app" and not skip_outer_app_sign:
        run("/usr/bin/codesign", "--force", "--deep", "--sign", "-", root)
    root_exe = bundle_executable(root) if (root.suffix == ".app" and skip_outer_app_sign) else None
    verify_targets = [path for path in binaries if path != root_exe]
    parallel_map(lambda path: run("/usr/bin/codesign", "--verify", "--strict", path), verify_targets)
    if root.suffix == ".app" and not skip_outer_app_sign:
        run("/usr/bin/codesign", "--verify", "--deep", "--strict", root)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--brew-bin", type=Path, default=Path("/opt/homebrew/bin"))
    parser.add_argument("--vlc-app", type=Path, default=Path("/Applications/VLC.app"))
    parser.add_argument("--cache", type=Path, default=REPO / "artifacts/macos/native-cache")
    parser.add_argument("--audit", action="store_true")
    parser.add_argument("--sign", action="store_true")
    parser.add_argument("--thin", action="store_true", help="Thin universal NuGet natives in the assembled app before auditing/signing")
    parser.add_argument("--exclude-subdir", action="append", default=[], help="Relative subdirectory under destination to skip during --thin/--audit/--sign")
    parser.add_argument("--skip-app-sign", action="store_true", help="Skip outer .app bundle signing/verification when a downstream packager (e.g. vpk) will re-seal the .app")
    args = parser.parse_args()
    if sys.platform != "darwin":
        raise RuntimeError("Build and audit macOS bundles on macOS")
    if args.audit or args.sign or args.thin:
        inspected = None
        if args.thin:
            inspected = thin_binaries(args.destination, exclude_subdirs=args.exclude_subdir, reinspect_thinned=args.audit)
        if args.audit:
            audit(args.destination, exclude_subdirs=args.exclude_subdir, inspected=inspected)
        if args.sign:
            sign(args.destination, exclude_subdirs=args.exclude_subdir, skip_outer_app_sign=args.skip_app_sign)
        return
    if args.destination.exists():
        raise RuntimeError(f"Destination already exists: {args.destination}")
    print("Inspecting native dependency closure and hashing build inputs…", flush=True)
    bundle = Bundle(args.brew_bin, args.vlc_app)
    bundle.discover()
    sources = bundle.sources()
    fingerprint = hashlib.sha256(json.dumps(sources, sort_keys=True).encode()).hexdigest()
    entry = args.cache / fingerprint
    payload = entry / "Native"
    valid = payload.is_dir() and (entry / "inventory.json").is_file()
    if valid:
        valid = inventory(payload) == json.loads((entry / "inventory.json").read_text())
    if valid:
        print(f"Reusing content-verified native cache {fingerprint[:16]}", flush=True)
    else:
        args.cache.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".prepare-", dir=args.cache) as temporary:
            stage = Path(temporary)
            bundle.prepare(stage / "Native", fingerprint)
            (stage / "sources.json").write_text(json.dumps(sources, indent=2) + "\n")
            (stage / "inventory.json").write_text(json.dumps(inventory(stage / "Native"), indent=2) + "\n")
            if entry.exists():
                shutil.rmtree(entry)
            stage.rename(entry)
        print(f"Prepared native cache {fingerprint[:16]}", flush=True)
    copy(payload, args.destination)


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, OSError, ValueError) as exception:
        print(f"Native packaging failed: {exception}", file=sys.stderr)
        sys.exit(1)
