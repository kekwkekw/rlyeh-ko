@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1" -Mode VerifyPackage
set "result=%errorlevel%"
if not "%result%"=="0" echo If Windows blocked the files, verify the ZIP and check its Properties before extracting again.
pause
exit /b %result%
