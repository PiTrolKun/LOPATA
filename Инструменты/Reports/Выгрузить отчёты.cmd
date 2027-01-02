@echo off
chcp 65001 >nul
pwsh.exe -NoProfile -File "%~dp0Owner.ps1"
if errorlevel 1 pause
