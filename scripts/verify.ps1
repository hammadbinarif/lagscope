<#
.SYNOPSIS
  Checks that LagScope is installed and working. Run it as the user who installed LagScope
  (admin rights not needed). Prints PASS/FAIL per check and exits 0 only if everything passed.
.EXAMPLE
  .\scripts\verify.ps1
  .\scripts\verify.ps1 -Port 47900
#>
param([int]$Port = 47800)
$ErrorActionPreference = 'Continue'
$failed = 0
function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if ($ok) { Write-Host "PASS  $name" -ForegroundColor Green }
    else { Write-Host "FAIL  $name  $detail" -ForegroundColor Red; $script:failed++ }
}

# 1. Runtimes needed by the published (framework-dependent) apps.
$runtimes = (& dotnet --list-runtimes 2>$null) -join "`n"
Check '.NET 8 ASP.NET Core runtime' ($runtimes -match 'Microsoft\.AspNetCore\.App 8\.') 'install the .NET 8 SDK (winget install Microsoft.DotNet.SDK.8)'
Check '.NET 8 Windows Desktop runtime' ($runtimes -match 'Microsoft\.WindowsDesktop\.App 8\.') 'install the .NET 8 SDK (winget install Microsoft.DotNet.SDK.8)'

# 2. Service.
$svc = Get-Service LagScope -ErrorAction SilentlyContinue
Check 'Service "LagScope" is installed' ($null -ne $svc) 'run scripts\install.ps1 as administrator'
Check 'Service is running' ($svc -and $svc.Status -eq 'Running') "status: $($svc.Status). See 'Troubleshooting' in README.md"
Check 'Service starts automatically' ($svc -and $svc.StartType -eq 'Automatic') "start type: $($svc.StartType)"

# 3. Web server answers with the installed token.
$tokenFile = Join-Path $env:ProgramData 'LagScope\token.txt'
$token = $null
try { $token = (Get-Content $tokenFile -Raw -ErrorAction Stop).Trim() } catch { }
Check 'Access token is readable by this user' ($null -ne $token) "$tokenFile missing or not readable: rerun install.ps1 as this user"
$health = $null
if ($token) {
    try { $health = (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:$Port/api/health" -Headers @{ 'X-LagScope-Token' = $token } -TimeoutSec 5).StatusCode }
    catch { $health = [int]$_.Exception.Response.StatusCode }
}
Check "API answers on 127.0.0.1:$Port with the installed token" ($health -eq 200) $(if ($health -eq 401) { 'got 401: another copy of LagScope is probably using the port' } else { "got: $health" })
try { $page = (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:$Port/" -TimeoutSec 5).Content } catch { $page = '' }
Check 'UI page is served' ($page -match '<title>LagScope</title>')
try { $noTok = (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:$Port/api/health" -TimeoutSec 5).StatusCode } catch { $noTok = [int]$_.Exception.Response.StatusCode }
Check 'API rejects requests without the token' ($noTok -eq 401) "got: $noTok"

# 4. Tray helper and shortcut.
$tray = Get-Process LagScope.Tray -ErrorAction SilentlyContinue
Check 'Tray helper is running' ($null -ne $tray) 'start it from the Start menu (LagScope)'
$conn = $tray -and (Get-NetTCPConnection -RemotePort $Port -State Established -ErrorAction SilentlyContinue | Where-Object { $_.OwningProcess -in $tray.Id })
Check 'Tray helper is connected to the service' ([bool]$conn)
$run = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).'LagScope Tray'
Check 'Tray helper starts at sign-in' ([bool]$run)
Check 'Start-menu shortcut exists' (Test-Path (Join-Path ([Environment]::GetFolderPath('StartMenu')) 'Programs\LagScope.lnk'))

Write-Host ""
if ($failed -eq 0) { Write-Host "All checks passed." -ForegroundColor Green; exit 0 }
Write-Host "$failed check(s) failed." -ForegroundColor Red
exit 1
