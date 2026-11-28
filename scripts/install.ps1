#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Builds LagScope, installs it as a Windows service (runs as LocalSystem, starts at boot),
  installs the tray helper (starts at sign-in; owns the global hotkey) and creates a Start-menu shortcut.
.EXAMPLE
  .\scripts\install.ps1
  .\scripts\install.ps1 -Port 47900 -Hotkey "Ctrl+Shift+Alt+L"
#>
param(
    [string]$InstallDir = "$env:ProgramFiles\LagScope",
    [int]$Port = 47800,
    [string]$Hotkey = "Ctrl+Alt+L"
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$svcName = 'LagScope'

# 1. Stop running copies so their files can be replaced.
Get-Process LagScope.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
$existing = Get-Service $svcName -ErrorAction SilentlyContinue
if ($existing -and $existing.Status -ne 'Stopped') {
    Write-Host "Stopping existing service..."
    Stop-Service $svcName -Force
    (Get-Service $svcName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(20))
}

# 2. Build and publish.
Write-Host "Publishing to $InstallDir..."
dotnet publish "$repo\src\LagScope.Service" -c Release -o $InstallDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (service) failed" }
$trayDir = Join-Path $InstallDir 'tray'
dotnet publish "$repo\src\LagScope.Tray" -c Release -o $trayDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (tray) failed" }
$trayExe = Join-Path $trayDir 'LagScope.Tray.exe'

# 3. Access token, readable only by SYSTEM, Administrators and you (ProgramData is world-readable by default).
$dataDir = Join-Path $env:ProgramData 'LagScope'
New-Item -ItemType Directory -Force $dataDir | Out-Null
$userSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
icacls $dataDir /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*${userSid}:(OI)(CI)RX" | Out-Null
$tokenFile = Join-Path $dataDir 'token.txt'
if (-not (Test-Path $tokenFile)) {
    $bytes = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $t = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    [IO.File]::WriteAllText($tokenFile, $t)
}
$token = (Get-Content $tokenFile -Raw).Trim()

# 4. Register (or update) the service; restart it automatically if it ever crashes.
$exe = Join-Path $InstallDir 'LagScope.exe'
$binPath = "`"$exe`" --port $Port"
if ($existing) {
    sc.exe config $svcName binPath= $binPath start= auto | Out-Null
} else {
    New-Service -Name $svcName -BinaryPathName $binPath -DisplayName 'LagScope' -StartupType Automatic `
        -Description 'Shows what is slowing the PC down (CPU, memory, disk paging, driver latency) with 10 minutes of history.' | Out-Null
}
sc.exe failure $svcName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
Start-Service $svcName

# 5. Tray helper: starts at sign-in, owns the hotkey. The Start-menu shortcut goes through it too; it opens
#    the UI in a standalone Edge app window with its own profile, so a hung main browser can't take it down.
$trayArgs = "--port $Port --hotkey `"$Hotkey`""
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'LagScope Tray' -Value "`"$trayExe`" $trayArgs"
$lnk = Join-Path ([Environment]::GetFolderPath('StartMenu')) 'Programs\LagScope.lnk'
$sh = New-Object -ComObject WScript.Shell
$s = $sh.CreateShortcut($lnk)
$s.TargetPath = $trayExe
$s.Arguments = "$trayArgs --open"
$s.Description = 'LagScope'
$s.Save()
# Launch through Explorer so the tray runs as you (not elevated like this script); otherwise the browser it
# opens would run as admin too.
Start-Process explorer.exe -ArgumentList "`"$lnk`""

Write-Host ""
Write-Host "LagScope is installed and running." -ForegroundColor Green
Write-Host "  Open it from the tray icon, the Start menu (LagScope) or press $Hotkey."
Write-Host "  Uninstall with: .\scripts\uninstall.ps1"
