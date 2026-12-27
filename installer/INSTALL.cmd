@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File "%~dp0Install.ps1" -Mode Install %*
set "result=%errorlevel%"
echo.
if not "%result%"=="0" echo Installation stopped. Read the error above. No game was launched.
if not "%result%"=="0" echo If Windows blocked the files, verify the ZIP and check its Properties before extracting again.
pause
exit /b %result%
