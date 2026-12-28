#requires -Version 7.4
<#
.SYNOPSIS
  Lays out the pinned Windows x64 native dependencies: native/bin (FFmpeg, MKVToolNix), native/vlc (LibVLC 3 with its
  plugins), soft_oal.dll and licenses. Runs on any platform; nothing downloaded is executed.
.PARAMETER Destination
  An existing or new application folder. Its native and licenses folders must not exist yet.
.PARAMETER DownloadCache
  Where verified archives are kept between builds. Every archive is hashed again before each use.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$DownloadCache = (Join-Path $PSScriptRoot '../artifacts/windows/downloads')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # Its progress bar makes Invoke-WebRequest much slower.

# Versioned URLs whose publishers keep old releases. To update one, change its version, URL and SHA-256 together, and
# compare the hash with the publisher's (linked in docs/windows-third-party.txt).
$components = [ordered]@{
    ffmpeg = [ordered]@{
        name = 'FFmpeg (gyan.dev essentials build)'; version = '9.0.2'; license = 'GPL-3.0-or-later'
        url = 'https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/ffmpeg-9.0.2-essentials_build.zip'
        sha256 = '60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba'
        source = 'https://github.com/FFmpeg/FFmpeg/commit/946fcce07b'
    }
    mkvtoolnix = [ordered]@{
        name = 'MKVToolNix'; version = '103.0'; license = 'GPL-2.0-or-later'
        url = 'https://mkvtoolnix.download/windows/releases/103.0/mkvtoolnix-64-bit-103.0.zip'
        sha256 = 'c860a10c707cb1ee587d1464f6171842f2ada3bb6f031dfff55fec75542f0417'
        source = 'https://mkvtoolnix.download/sources/'
    }
    libvlc = [ordered]@{
        name = 'LibVLC (VideoLAN.LibVLC.Windows)'; version = '3.0.24'; license = 'LGPL-2.1-or-later; some plugins GPL-2.0-or-later'
        url = 'https://api.nuget.org/v3-flatcontainer/videolan.libvlc.windows/3.0.24/videolan.libvlc.windows.3.0.24.nupkg'
        sha256 = '3da3f37ee2b2b10e5c788d830a3b513658c36521ea1b0f966ed86eb69f41ef3c'
        source = 'https://download.videolan.org/pub/videolan/vlc/3.0.24/'
    }
    # The same version as the Silk.NET.OpenAL.Soft.Native package, whose Windows build needs the Visual C++ runtime that a
    # clean Windows lacks. OpenAL Soft's own build needs nothing.
    openal = [ordered]@{
        name = 'OpenAL Soft'; version = '1.23.1'; license = 'LGPL-2.0-or-later'
        url = 'https://github.com/kcat/openal-soft/releases/download/1.23.1/openal-soft-1.23.1-bin.zip'
        sha256 = 'ea8bc36fd7fa05f64e13400d20886de753a227202a4ea3781913489a26b36fc6'
        source = 'https://github.com/kcat/openal-soft/releases/tag/1.23.1'
    }
}

function Get-VerifiedArchive([string]$Key) {
    $component = $components[$Key]
    $archive = Join-Path $DownloadCache "$Key-$($component.version).zip"
    if (-not (Test-Path -LiteralPath $archive)) {
        $partial = Join-Path $DownloadCache "$Key.$([guid]::NewGuid().ToString('N')).partial"
        try {
            Write-Host "Downloading $($component.name) $($component.version)"
            Invoke-WebRequest -Uri $component.url -OutFile $partial -MaximumRetryCount 4 -RetryIntervalSec 5
            Move-Item -LiteralPath $partial -Destination $archive
        }
        finally { Remove-Item -LiteralPath $partial -Force -ErrorAction Ignore }
    }
    $actual = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    if ($actual -ne $component.sha256) {
        Remove-Item -LiteralPath $archive -Force
        throw "SHA-256 mismatch for $($component.url): expected $($component.sha256), found $actual. The download was removed."
    }
    $archive
}

$null = New-Item -ItemType Directory -Force -Path $Destination, $DownloadCache
$Destination = (Resolve-Path -LiteralPath $Destination).ProviderPath
$DownloadCache = (Resolve-Path -LiteralPath $DownloadCache).ProviderPath
$native = Join-Path $Destination 'native'
$licenses = Join-Path $Destination 'licenses'
foreach ($folder in $native, $licenses) {
    if (Test-Path -LiteralPath $folder) { throw "Already exists: $folder" }
}
$scratch = Join-Path ([IO.Path]::GetTempPath()) "hvl-native-$([guid]::NewGuid().ToString('N'))"
try {
    $extracted = @{}
    foreach ($key in $components.Keys) {
        $archive = Get-VerifiedArchive $key # Verified before anything reads it.
        $extracted[$key] = Join-Path $scratch $key
        [IO.Compression.ZipFile]::ExtractToDirectory($archive, $extracted[$key]) # Refuses entries that leave the folder.
    }
    $ffmpeg = Join-Path $extracted.ffmpeg 'ffmpeg-9.0.2-essentials_build'
    $mkvtoolnix = Join-Path $extracted.mkvtoolnix 'mkvtoolnix'
    $libvlc = Join-Path $extracted.libvlc 'build/x64'
    $openal = Join-Path $extracted.openal 'openal-soft-1.23.1-bin'

    $bin = Join-Path $native 'bin'
    $vlc = Join-Path $native 'vlc'
    $null = New-Item -ItemType Directory -Path $bin, $vlc
    Copy-Item -LiteralPath (Join-Path $ffmpeg 'bin/ffmpeg.exe'), (Join-Path $ffmpeg 'bin/ffprobe.exe') -Destination $bin
    foreach ($tool in 'mkvmerge', 'mkvextract', 'mkvpropedit') {
        Copy-Item -LiteralPath (Join-Path $mkvtoolnix "$tool.exe") -Destination $bin
    }
    # The rest of build/x64 is headers and import libraries.
    foreach ($item in 'libvlc.dll', 'libvlccore.dll', 'plugins', 'lua', 'hrtfs') {
        Copy-Item -LiteralPath (Join-Path $libvlc $item) -Destination $vlc -Recurse
    }

    Copy-Item -LiteralPath (Join-Path $openal 'bin/Win64/soft_oal.dll') -Destination $Destination -Force

    $docs = Join-Path $PSScriptRoot '../docs'
    foreach ($folder in 'FFmpeg', 'MKVToolNix', 'LibVLC', 'OpenAL Soft') { $null = New-Item -ItemType Directory -Path (Join-Path $licenses $folder) }
    Copy-Item -LiteralPath (Join-Path $docs 'windows-third-party.txt') -Destination (Join-Path $licenses 'THIRD PARTY.txt')
    Copy-Item -LiteralPath (Join-Path $ffmpeg 'LICENSE') -Destination (Join-Path $licenses 'FFmpeg/LICENSE.txt')
    Copy-Item -LiteralPath (Join-Path $ffmpeg 'README.txt') -Destination (Join-Path $licenses 'FFmpeg')
    Copy-Item -LiteralPath (Join-Path $mkvtoolnix 'doc/COPYING.txt') -Destination (Join-Path $licenses 'MKVToolNix')
    Copy-Item -Path (Join-Path $mkvtoolnix 'doc/licenses/*.txt') -Destination (Join-Path $licenses 'MKVToolNix')
    Copy-Item -LiteralPath (Join-Path $openal 'COPYING') -Destination (Join-Path $licenses 'OpenAL Soft/COPYING.txt')
    # The NuGet package carries no licence texts; these are VLC 3.0.24's own, collected for the macOS bundle.
    foreach ($text in 'VLC-COPYING.txt', 'VLC-COPYING.LIB.txt') {
        Copy-Item -LiteralPath (Join-Path $docs "licenses/macos/$text") -Destination (Join-Path $licenses 'LibVLC')
    }

    $files = foreach ($file in Get-ChildItem -LiteralPath $native, (Join-Path $Destination 'soft_oal.dll') -Recurse -File | Sort-Object FullName) {
        [ordered]@{
            path = [IO.Path]::GetRelativePath($Destination, $file.FullName).Replace('\', '/')
            sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    [ordered]@{ components = @($components.Values); files = @($files) } | ConvertTo-Json -Depth 5 |
        Set-Content -LiteralPath (Join-Path $licenses 'native-manifest.json')
}
finally { Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction Ignore }
Write-Host "Native dependencies ready in $native"
