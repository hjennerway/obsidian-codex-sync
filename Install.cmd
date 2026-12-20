@echo off
setlocal
title Codex Vault Sync setup
echo Codex Vault Sync for Windows x64
echo.
echo Set up Codex on this PC with your own account before continuing.
echo Setup installs missing Obsidian and Syncthing packages via WinGet,
echo copies the app to your local Programs folder and adds a Start menu shortcut.
echo Quit any running copy of Codex Vault Sync before updating.
echo.
if not exist "%~dp0CodexVaultSync.exe" (
    echo Extract the entire ZIP before running this installer.
    goto :fail
)
pause
if exist "%LOCALAPPDATA%\Microsoft\WinGet\Links\syncthing.exe" goto :obsidian
where.exe syncthing.exe >nul 2>&1
if not errorlevel 1 goto :obsidian
winget install --id Syncthing.Syncthing --exact --scope user --source winget
if errorlevel 1 goto :fail

:obsidian
if exist "%LOCALAPPDATA%\Programs\Obsidian\Obsidian.exe" goto :app
if exist "%ProgramFiles%\Obsidian\Obsidian.exe" goto :app
winget install --id Obsidian.Obsidian --exact --scope user --source winget
if errorlevel 1 goto :fail

:app
set "VAULT_APP=%LOCALAPPDATA%\Programs\Codex Vault Sync"
if not exist "%VAULT_APP%" mkdir "%VAULT_APP%"
if errorlevel 1 goto :fail
copy /Y "%~dp0CodexVaultSync.exe" "%VAULT_APP%\CodexVaultSync.exe" >nul
if errorlevel 1 goto :fail
powershell.exe -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; $s=(New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Codex Vault Sync.lnk')); $s.TargetPath=(Join-Path $env:VAULT_APP 'CodexVaultSync.exe'); $s.WorkingDirectory=$env:VAULT_APP; $s.Save()"
if errorlevel 1 goto :fail
start "" "%VAULT_APP%\CodexVaultSync.exe"
exit /b 0

:fail
echo Setup could not finish. Check the message above and see README.md.
pause
exit /b 1

