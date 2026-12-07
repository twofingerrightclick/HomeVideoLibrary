#!/bin/bash
# Build a self-contained Apple Silicon .app (with bundled FFmpeg, MKVToolNix and LibVLC)
# and package it as a Velopack osx-arm64 release for GitHub Releases auto-updates.
set -euo pipefail

if [[ "$(uname -s)" != Darwin || "$(uname -m)" != arm64 ]]; then
  echo "Build the macOS Apple Silicon Velopack release on an Apple Silicon Mac." >&2
  exit 1
fi

script_dir="$(cd -- "$(dirname -- "$0")" && pwd)"
repo_dir="$(cd -- "$script_dir/.." && pwd)"
cd "$repo_dir"

if ! command -v vpk >/dev/null; then
  echo "Install the Velopack CLI first: dotnet tool install --global vpk --version 1.2.161 --allow-roll-forward" >&2
  exit 1
fi

version="${1:-${HVL_VERSION:-}}"
if [[ -z "$version" ]]; then
  # Only use a git tag when HEAD itself is tagged; otherwise VersionPrefix is the source of truth.
  release_tag="$(git describe --tags --exact-match --match 'v[0-9]*' 2>/dev/null || true)"
  if [[ -n "$release_tag" ]]; then
    version="${release_tag#v}"
  else
    version="$(python3 -c 'import xml.etree.ElementTree as E; print(E.parse("src/HomeVideoLibrary.Desktop/HomeVideoLibrary.Desktop.csproj").findtext(".//VersionPrefix"))')"
  fi
fi
version="${version#v}"

if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
  echo "Expected a SemVer version (MAJOR.MINOR.PATCH[-prerelease]); found '$version'." >&2
  exit 1
fi

releases_dir="${HVL_RELEASES_DIR:-$repo_dir/artifacts/macos/velopack-releases}"
mkdir -p "$releases_dir" "$repo_dir/artifacts/macos"

if [[ -n "${HVL_KEEP_APP_DIR:-}" ]]; then
  stage_app_dir="$HVL_KEEP_APP_DIR"
  mkdir -p "$stage_app_dir"
else
  stage_app_dir="$(mktemp -d "$repo_dir/artifacts/macos/.velopack-app.XXXXXX")"
  trap 'rm -rf -- "$stage_app_dir"' EXIT
fi

HVL_VERSION="$version" HVL_PACKAGE_DIR="$stage_app_dir" HVL_SKIP_APP_SIGN=1 bash "$script_dir/package-macos.sh" osx-arm64

app="$stage_app_dir/Home Video Library.app"
required_files=(
  "$app/Contents/MacOS/HomeVideoLibrary"
  "$app/Contents/Info.plist"
  "$app/Contents/Resources/app-icon.icns"
  "$app/Contents/Resources/build-info.json"
  "$app/Contents/Resources/Native/bin/ffmpeg"
  "$app/Contents/Resources/Native/bin/ffprobe"
  "$app/Contents/Resources/Native/bin/mkvmerge"
  "$app/Contents/Resources/Native/bin/mkvextract"
  "$app/Contents/Resources/Native/bin/mkvpropedit"
)
for path in "${required_files[@]}"; do
  if [[ ! -f "$path" ]]; then
    echo "Missing required bundle file before Velopack pack: $path" >&2
    exit 1
  fi
done
for dir in "$app/Contents/Resources/Native/vlc/lib" "$app/Contents/Resources/Native/vlc/plugins"; do
  if [[ ! -d "$dir" ]]; then
    echo "Missing required native directory before Velopack pack: $dir" >&2
    exit 1
  fi
done

# Always re-seal the .app after vpk injects UpdateMac and sq.version so Apple Silicon
# never sees a broken _CodeSignature (defaults to ad-hoc "-" when no Developer ID is set).
sign_app_identity="${APPLE_SIGN_APP_IDENTITY:--}"
pack_args=(
  --packId HomeVideoLibraryApp
  --packTitle "Home Video Library"
  --packVersion "$version"
  --packDir "$app"
  --mainExe HomeVideoLibrary
  --channel osx-arm64
  --runtime osx-arm64
  --outputDir "$releases_dir"
  --signAppIdentity "$sign_app_identity"
)

if [[ -n "${APPLE_SIGN_ENTITLEMENTS:-}" ]]; then
  pack_args+=(--signEntitlements "$APPLE_SIGN_ENTITLEMENTS")
fi
if [[ -n "${APPLE_SIGN_INSTALL_IDENTITY:-}" ]]; then
  pack_args+=(--signInstallIdentity "$APPLE_SIGN_INSTALL_IDENTITY")
fi
if [[ -n "${APPLE_NOTARY_PROFILE:-}" ]]; then
  pack_args+=(--notaryProfile "$APPLE_NOTARY_PROFILE")
fi
if [[ "${HVL_NO_PKG:-0}" == "1" ]]; then
  pack_args+=(--noInst)
fi

vpk pack "${pack_args[@]}"

echo "Velopack osx-arm64 release artifacts written to: $releases_dir"
if [[ -z "${APPLE_SIGN_APP_IDENTITY:-}" ]]; then
  echo "Note: Built with ad-hoc signing (-). Set APPLE_SIGN_APP_IDENTITY, APPLE_SIGN_ENTITLEMENTS, and APPLE_NOTARY_PROFILE for Gatekeeper-trusted public auto-updates."
fi
