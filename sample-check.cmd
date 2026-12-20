@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "SV_MODULES=both"
call test.cmd --check-sample
set "result=%errorlevel%"
pause
exit /b %result%
