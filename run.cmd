@echo off
setlocal
if exist "%~dp0SkydiveVoice.exe" goto launch
call "%~dp0build.cmd"
if errorlevel 1 (
  echo Build failed. Close any running copy of Skydive Voice and check README.md.
  pause
  exit /b 1
)
:launch
start "" "%~dp0SkydiveVoice.exe"
