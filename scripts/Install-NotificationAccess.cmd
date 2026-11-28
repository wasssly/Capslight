@echo off
rem Запуск Install-NotificationAccess.ps1 двойным щелчком (политика скриптов обходится только для этого запуска).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-NotificationAccess.ps1"
echo.
pause
