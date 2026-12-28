#requires -Version 7.4
<#
.SYNOPSIS
  Installs Setup.exe silently, checks that the installed app starts and stays running, then uninstalls it.
.DESCRIPTION
  For disposable machines: it installs into and removes %LocalAppData%\HomeVideoLibraryApp and starts the real app. It
  refuses to run outside CI unless -Force is given, and never when the app is already installed.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [ValidateRange(5, 120)][int]$RunSeconds = 15,
    [switch]$Force
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Run the installer test on Windows.' }
if (-not $env:CI -and -not $Force) { throw 'This installs, starts and uninstalls the app on this machine. Pass -Force to do that.' }

$installed = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'HomeVideoLibraryApp'
if (Test-Path -LiteralPath $installed) { throw "Already installed: $installed" }
$log = Join-Path ([IO.Path]::GetTempPath()) "hvl-setup-$([guid]::NewGuid().ToString('N')).log"

function Invoke-Bounded([string]$File, [string[]]$Arguments, [int]$Minutes) {
    # Start-Process joins the arguments with spaces; quote those that need it.
    $line = ($Arguments | ForEach-Object { $_ -match '\s' ? "`"$_`"" : $_ }) -join ' '
    $process = Start-Process -FilePath $File -ArgumentList $line -PassThru
    $null = $process.Handle # Keeps the exit code readable after the process ends.
    if (-not $process.WaitForExit($Minutes * 60000)) { $process.Kill($true); throw "$File did not finish within $Minutes minutes." }
    if ($process.ExitCode -ne 0) { throw "$File failed with exit code $($process.ExitCode)." }
}

$app = $null
try {
    Invoke-Bounded (Resolve-Path -LiteralPath $Setup).ProviderPath @('--silent', '--log', $log) 5
    $executable = Join-Path $installed 'current/HomeVideoLibrary.exe'
    foreach ($path in $executable, (Join-Path $installed 'Update.exe'), (Join-Path $installed 'current/native/bin/ffmpeg.exe'),
        (Join-Path $installed 'current/native/vlc/libvlc.dll')) {
        if (-not (Test-Path -LiteralPath $path)) { throw "The installer did not put in place: $path" }
    }

    $app = Start-Process -FilePath $executable -PassThru
    $null = $app.Handle
    if ($app.WaitForExit($RunSeconds * 1000)) { throw "The installed app exited within $RunSeconds seconds, exit code $($app.ExitCode)." }
    $app.Refresh()
    if ($app.MainWindowHandle -eq 0) { throw "The installed app showed no window within $RunSeconds seconds." }
    Write-Host "The installed app is running: '$($app.MainWindowTitle)'"
    $null = $app.CloseMainWindow()
    if (-not $app.WaitForExit(30000)) { throw 'The app did not close when asked.' }
    if ($app.ExitCode -ne 0) { throw "The app closed with exit code $($app.ExitCode)." }

    Invoke-Bounded (Join-Path $installed 'Update.exe') @('uninstall', '--silent') 2
    if (Test-Path -LiteralPath $executable) { throw 'Uninstalling left the app in place.' }
}
catch {
    if (Test-Path -LiteralPath $log) { Write-Host '--- Setup log ---'; Get-Content -LiteralPath $log | Write-Host }
    foreach ($entry in Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = '.NET Runtime', 'Application Error' } -MaxEvents 3 -ErrorAction Ignore) {
        Write-Host "--- $($entry.ProviderName) ---"; Write-Host $entry.Message
    }
    throw
}
finally {
    if ($app -and -not $app.HasExited) { $app.Kill($true) }
    Remove-Item -LiteralPath $log -Force -ErrorAction Ignore
}
