@echo off
setlocal
if /i "%~1"=="--modules" goto modules
call "%~dp0build.cmd" test
if errorlevel 1 exit /b 1
"%~dp0build\Tests.exe" %*
exit /b %errorlevel%

:modules
set "SV_MODULES=both"
call "%~dp0build.cmd" modules
if errorlevel 1 exit /b 1
"%~dp0build\ModuleTests.exe"
exit /b %errorlevel%
