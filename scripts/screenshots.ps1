<#
.SYNOPSIS
  Regenerates the README screenshots in docs\screenshots from the UI's demo mode (simulated data only),
  using headless Microsoft Edge. No service or admin rights needed.
.EXAMPLE
  .\scripts\screenshots.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$edge = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'Microsoft Edge not found.' }

$outDir = Join-Path $root 'docs\screenshots'
New-Item -ItemType Directory -Force $outDir | Out-Null
$profileDir = Join-Path ([IO.Path]::GetTempPath()) "lagscope-shots-$PID"
$page = ([Uri](Join-Path $root 'ui\index.html')).AbsoluteUri

# name, window height, demo parameters (see the header of ui\demo.js)
$shots = @(
    @('overview-dark', 1400, 'theme=dark'),
    @('rewind-driver', 900, 'theme=light&scene=rewind-driver'),
    @('rewind-disk', 900, 'theme=dark&scene=rewind-disk'),
    @('actions-menu', 760, 'theme=dark&scene=table'),
    @('kill-confirm', 600, 'theme=light&scene=kill')
)
$ErrorActionPreference = 'Continue' # Edge writes harmless log lines to stderr
try {
    foreach ($s in $shots) {
        $out = Join-Path $outDir "$($s[0]).png"
        & $edge --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=1.5 "--window-size=1200,$($s[1])" `
            --virtual-time-budget=7000 "--user-data-dir=$profileDir" "--screenshot=$out" "$page#$($s[2])" 2>&1 | Out-Null
        Write-Host "Wrote $out"
    }
} finally {
    Start-Sleep -Milliseconds 500
    Remove-Item -Recurse -Force $profileDir -ErrorAction SilentlyContinue
}
