#requires -Version 7.4
<#
.SYNOPSIS
  Tests the app inside a Velopack Portable.zip with its own runtime and media tools, using the same harness as macOS.
.DESCRIPTION
  Works on an extracted copy in a temporary folder whose name has spaces, with a system-only PATH. The app itself does not start and no
  user settings are read. The .NET SDK is needed only to build the harness.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PortableZip)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $IsWindows) { throw 'Run the Windows package smoke test on Windows.' }

# The hosted runner's TEMP is an 8.3 short path; the harness compares paths that Windows may report in long form.
$scratch = Join-Path ($env:RUNNER_TEMP ?? [IO.Path]::GetTempPath()) "hvl smoke $([guid]::NewGuid().ToString('N').Substring(0, 8))"
$saved = @{}
try {
    [IO.Compression.ZipFile]::ExtractToDirectory((Resolve-Path -LiteralPath $PortableZip).ProviderPath, (Join-Path $scratch 'app'))
    $app = (Get-Item -LiteralPath (Join-Path $scratch 'app/current')).FullName
    $work = (New-Item -ItemType Directory -Path (Join-Path $scratch 'work')).FullName

    dotnet build (Join-Path $PSScriptRoot 'package-smoke/PackageSmoke.csproj') -c Release -r win-x64 `
        "-p:PackagedApp=$app" -p:UseSharedCompilation=false -nodeReuse:false -o (Join-Path $scratch 'harness')
    Copy-Item -Path (Join-Path $scratch 'harness/PackageSmoke.exe'), (Join-Path $scratch 'harness/PackageSmoke.dll') -Destination $app
    # The harness uses exactly the app's runtime and dependency graph, not an installed .NET runtime.
    foreach ($kind in 'deps', 'runtimeconfig') {
        Copy-Item -LiteralPath (Join-Path $app "HomeVideoLibrary.$kind.json") -Destination (Join-Path $app "PackageSmoke.$kind.json")
    }

    # Nothing installed on this machine may stand in for a bundled file.
    $isolated = @{ PATH = "$env:SystemRoot\System32;$env:SystemRoot"; TEMP = $work; TMP = $work }
    foreach ($name in 'HOME_VIDEO_LIBRARY_LIBVLC', 'VLC_PLUGIN_PATH', 'DOTNET_ROOT', 'DOTNET_ROOT_X64') { $isolated[$name] = $null }
    foreach ($name in $isolated.Keys) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $isolated[$name])
    }
    & (Join-Path $app 'PackageSmoke.exe') $work
}
finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction Ignore
}
