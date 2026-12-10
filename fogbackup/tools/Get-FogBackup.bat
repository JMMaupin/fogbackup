@echo off
rem Get-FogBackup.bat: downloads the latest FogBackup.exe from the FOG server
rem (local network) and puts it on the Desktop, after checking its SHA-256
rem hash (version.json). Double-click, no administrator rights needed.
rem Source: fogbackup/tools/Get-FogBackup.bat in the fogx repository. The
rem server address is a marker there, replaced by tools/publish-vm.sh when it
rem uploads this file to the FOG server: use the copy served by the server.
rem The exe keeps a trace of that server (Zone.Identifier stream, like a
rem browser download) and adds it to its settings (0.8.3).
chcp 65001 >nul
title FogBackup - download
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$ErrorActionPreference = 'Stop';" ^
  "$base = 'http://@FOG_SERVER_IP@/fogbackup';" ^
  "$desk = [Environment]::GetFolderPath('Desktop');" ^
  "$dest = Join-Path $desk 'FogBackup.exe';" ^
  "$tmp = Join-Path $desk 'FogBackup.exe.download';" ^
  "try {" ^
  "  if ($base.Contains('@')) { throw 'This copy has no server address: take Get-FogBackup.bat from the FOG server (/fogbackup/Get-FogBackup.bat).' }" ^
  "  $v = Invoke-RestMethod \"$base/version.json\" -TimeoutSec 10;" ^
  "  Write-Host ('Version on the server: ' + $v.version + ' (' + [math]::Round($v.bytes / 1MB) + ' MB, published ' + $v.published + ')');" ^
  "  $inst = Join-Path $env:ProgramFiles 'FogBackup\FogBackup.exe';" ^
  "  $mine = @($inst, $dest) | Where-Object { Test-Path $_ } | Select-Object -First 1;" ^
  "  if ($mine) { Write-Host ('Version on this PC:    ' + (Get-Item $mine).VersionInfo.ProductVersion) }" ^
  "  if (Get-Process FogBackup -ErrorAction SilentlyContinue) { throw 'FogBackup is open: close it, then run this file again.' }" ^
  "  Write-Host 'Downloading...';" ^
  "  $ProgressPreference = 'SilentlyContinue';" ^
  "  Invoke-WebRequest \"$base/FogBackup.exe\" -OutFile $tmp -TimeoutSec 600;" ^
  "  $sha = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLower();" ^
  "  if ($sha -ne $v.sha256) { Remove-Item $tmp; throw ('Hash differs from version.json (' + $sha + '): damaged file, nothing replaced.') }" ^
  "  Move-Item $tmp $dest -Force;" ^
  "  Set-Content -Path $dest -Stream Zone.Identifier -Value ('[ZoneTransfer]', 'ZoneId=1', ('HostUrl=' + $base + '/FogBackup.exe'));" ^
  "  Write-Host ('OK: FogBackup ' + $v.version + ' put on the Desktop (' + $dest + '), hash checked.') -ForegroundColor Green" ^
  "} catch {" ^
  "  if (Test-Path $tmp) { Remove-Item $tmp -ErrorAction SilentlyContinue }" ^
  "  Write-Host ('FAILED: ' + $_.Exception.Message) -ForegroundColor Red;" ^
  "  Write-Host 'This PC must be on the same local network as the FOG server.';" ^
  "  exit 1" ^
  "}"
echo.
pause
