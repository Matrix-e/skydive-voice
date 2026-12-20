@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "META=%SystemRoot%\System32\WinMetadata"
set "TEMP=%CD%\tests"
set "TMP=%TEMP%"
set "EXE=tests\OcrTests-%RANDOM%-%RANDOM%.exe"
if exist "%EXE%" exit /b 1
"%CSC%" /nologo /noconfig /codepage:65001 /langversion:5 /warnaserror+ /optimize+ ^
  /reference:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Runtime.dll ^
  /reference:"%META%\Windows.Foundation.winmd" /reference:"%META%\Windows.Media.winmd" ^
  /reference:"%META%\Windows.Graphics.winmd" /reference:"%META%\Windows.Globalization.winmd" ^
  /reference:"%META%\Windows.Storage.winmd" ^
  /out:"%EXE%" /target:exe ..\..\src\Contracts.cs WindowsOcr.cs tests\OcrTests.cs
if errorlevel 1 exit /b 1
"%EXE%" %*
set "RESULT=%errorlevel%"
del /q "%EXE%"
exit /b %RESULT%
