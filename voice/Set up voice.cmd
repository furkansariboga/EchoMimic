@echo off
rem Only the player who hosts needs this. It installs the local voice program.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0voice\setup.ps1"
pause
