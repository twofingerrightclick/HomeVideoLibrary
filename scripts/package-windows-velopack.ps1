#requires -Version 7.4
<#
.SYNOPSIS
  Builds the self-contained Windows x64 app with its media tools and packs it with Velopack: Setup.exe, a portable ZIP and
  the win-x64 update feed.
.DESCRIPTION
  Also runs on macOS and Linux, where vpk cross-packs, to check packaging without a Windows machine. The result is not
  code signed.
.PARAMETER Version
  SemVer version. Defaults to HVL_VERSION, a tag on HEAD, then the desktop project's VersionPrefix.
.PARAMETER ReleasesDir
  Output folder. Put the previous release's packages here first to get a delta package.
#>
[CmdletBinding()]
param(
    [string]$Version = $env:HVL_VERSION,
    [string]$ReleasesDir = (Join-Path $PSScriptRoot '../artifacts/windows/velopack-releases'),
    [string]$DownloadCache = (Join-Path $PSScriptRoot '../artifacts/windows/downloads'),
    [ValidateRange(1, 65535)][int]$BuildNumber = $(if ($env:HVL_BUILD_NUMBER) { $env:HVL_BUILD_NUMBER } else { 1 })
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true # A failing dotnet, git, python or vpk stops the build.

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$project = Join-Path $repo 'src/HomeVideoLibrary.Desktop/HomeVideoLibrary.Desktop.csproj'
$runtime = 'win-x64'

if (-not (Get-Command vpk -ErrorAction Ignore)) {
    throw 'Install the Velopack CLI first: dotnet tool install --global vpk --version 1.2.161 --allow-roll-forward'
}
$tag = @(git -C $repo tag --points-at HEAD --list 'v[0-9]*') | Select-Object -First 1
if (-not $Version) {
    $Version = if ($tag) { $tag } else { ([xml](Get-Content -Raw -LiteralPath $project)).SelectSingleNode('//VersionPrefix').InnerText }
}
$Version = $Version -replace '^v'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "Expected a SemVer version (MAJOR.MINOR.PATCH[-prerelease]); found '$Version'."
}
$numericVersion = $Version -replace '-.*$'
$revision = git -C $repo rev-parse HEAD
$dirty = [bool](git -C $repo status --porcelain --untracked-files=normal)
$informationalVersion = "$Version+build.$BuildNumber.g$($revision.Substring(0, 12))$(if ($dirty) { '.dirty' })"

$work = Join-Path $repo 'artifacts/windows'
$null = New-Item -ItemType Directory -Force -Path $work, $ReleasesDir
$ReleasesDir = (Resolve-Path -LiteralPath $ReleasesDir).ProviderPath
$app = Join-Path $work ".app-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
try {
    # Loose files as on macOS: Avalonia, SQLite and LibVLC interop load their native libraries from disk.
    dotnet publish $project -c Release -r $runtime --self-contained true `
        -p:UseAppHost=true -p:PublishSingleFile=false -p:PublishTrimmed=false `
        "-p:Version=$Version" "-p:FileVersion=$numericVersion.$BuildNumber" `
        "-p:InformationalVersion=$informationalVersion" -p:IncludeSourceRevisionInInformationalVersion=false -o $app

    & (Join-Path $PSScriptRoot 'prepare-windows-native.ps1') -Destination $app -DownloadCache $DownloadCache

    # The Windows runners and python.org installs have "python"; "python3" there can be the Store's placeholder.
    $python = $IsWindows ? 'python' : 'python3'
    & $python (Join-Path $PSScriptRoot 'collect-macos-managed-notices.py') `
        (Join-Path $repo 'src/HomeVideoLibrary.Desktop/obj/project.assets.json') (Join-Path $app 'licenses/managed') $runtime

    [ordered]@{
        version = $Version; buildNumber = $BuildNumber; gitRevision = $revision; releaseTag = $tag
        workingTreeDirty = $dirty; builtAtUtc = [DateTime]::UtcNow.ToString('o')
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $app 'build-info.json')

    $required = @(
        'HomeVideoLibrary.exe', 'HomeVideoLibrary.dll', 'coreclr.dll', 'hostfxr.dll', 'build-info.json'
        'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'av_libglesv2.dll', 'e_sqlite3.dll', 'soft_oal.dll'
        'native/bin/ffmpeg.exe', 'native/bin/ffprobe.exe'
        'native/bin/mkvmerge.exe', 'native/bin/mkvextract.exe', 'native/bin/mkvpropedit.exe'
        'native/vlc/libvlc.dll', 'native/vlc/libvlccore.dll'
        'native/vlc/plugins/codec/libavcodec_plugin.dll', 'native/vlc/plugins/demux/libmkv_plugin.dll'
        'native/vlc/plugins/video_output/libdirect3d11_plugin.dll', 'native/vlc/plugins/audio_output/libmmdevice_plugin.dll'
        'licenses/THIRD PARTY.txt', 'licenses/native-manifest.json', 'licenses/managed/manifest.json'
        'licenses/managed/dotnet-runtime/LICENSE.TXT', 'licenses/managed/dotnet-runtime/THIRD-PARTY-NOTICES.TXT'
        'licenses/FFmpeg/LICENSE.txt', 'licenses/MKVToolNix/COPYING.txt', 'licenses/LibVLC/VLC-COPYING.txt', 'licenses/OpenAL Soft/COPYING.txt'
    )
    $missing = @($required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $app $_) -PathType Leaf) })
    if ($missing) { throw "Missing required files before Velopack pack: $($missing -join ', ')" }

    # Avalonia cannot host LibVLC's video window unless the executable declares Windows 10 support (app.manifest).
    $executable = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes((Join-Path $app 'HomeVideoLibrary.exe')))
    if (-not $executable.Contains('{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}')) { throw 'HomeVideoLibrary.exe has no Windows 10 application manifest.' }

    # Off Windows, the [win] directive makes vpk build Windows packages.
    $directive = $IsWindows ? @() : @('[win]')
    vpk @directive pack --packId HomeVideoLibraryApp --packTitle 'Home Video Library' --packAuthors 'Home Video Library' `
        --packVersion $Version --packDir $app --mainExe HomeVideoLibrary.exe --channel $runtime --runtime $runtime `
        --icon (Join-Path $repo 'src/HomeVideoLibrary.Desktop/Assets/app-icon.ico') --outputDir $ReleasesDir
}
finally { Remove-Item -LiteralPath $app -Recurse -Force -ErrorAction Ignore }

foreach ($name in "HomeVideoLibraryApp-$runtime-Setup.exe", "HomeVideoLibraryApp-$runtime-Portable.zip",
    "HomeVideoLibraryApp-$Version-$runtime-full.nupkg", "releases.$runtime.json") {
    if (-not (Test-Path -LiteralPath (Join-Path $ReleasesDir $name))) { throw "vpk did not produce $name." }
}
Write-Host "Velopack $runtime release written to: $ReleasesDir"
Write-Host 'Not code signed: Windows SmartScreen warns about the downloaded installer.'
