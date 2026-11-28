#Requires -RunAsAdministrator
<# .SYNOPSIS Removes the LagScope service, tray helper, files, token, startup entry and Start-menu shortcut. #>
param([string]$InstallDir = "$env:ProgramFiles\LagScope")
$ErrorActionPreference = 'Stop'

Get-Process LagScope.Tray -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'LagScope Tray' -ErrorAction SilentlyContinue
if (Get-Service LagScope -ErrorAction SilentlyContinue) {
    Stop-Service LagScope -Force -ErrorAction SilentlyContinue
    sc.exe delete LagScope | Out-Null
    Write-Host "Service removed."
}
foreach ($p in @($InstallDir, (Join-Path $env:ProgramData 'LagScope'),
                 (Join-Path ([Environment]::GetFolderPath('StartMenu')) 'Programs\LagScope.lnk'))) {
    if (Test-Path $p) { Remove-Item $p -Recurse -Force; Write-Host "Removed $p" }
}
Write-Host "LagScope is uninstalled. (The UI's Edge profile in $env:LOCALAPPDATA\LagScope was left in place.)"
