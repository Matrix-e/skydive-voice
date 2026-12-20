@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "SPEECH="
for /d %%D in ("%SystemRoot%\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_*") do if exist "%%~fD\System.Speech.dll" set "SPEECH=%%~fD\System.Speech.dll"
if not exist "%CSC%" goto missing
if not defined SPEECH goto missing
set "META=%SystemRoot%\System32\WinMetadata"
if not exist "%META%\Windows.Media.winmd" goto missing
if not exist build mkdir build
set "TEMP=%CD%\build"
set "TMP=%TEMP%"
if not defined SV_MODULES set "SV_MODULES=both"
if /i not "%SV_MODULES%"=="both" if /i not "%SV_MODULES%"=="baseline" if /i not "%SV_MODULES%"=="ocr" if /i not "%SV_MODULES%"=="speech" (
  echo SV_MODULES must be both, baseline, ocr or speech.
  exit /b 1
)
set "OCR=src\WindowsOcr.cs"
set "VERIFY=src\SmallTextOcr.cs"
set "VOICE=parallel\speech-next\LocalVoice.cs parallel\speech-next\WindowsSpeech.cs parallel\speech-next\WinRtSpeech.cs"
set "TRACKER=src\ReadingTracker.cs"
if /i "%SV_MODULES%"=="ocr" (
  set "OCR=parallel\ocr\WindowsOcr.cs"
  set "VERIFY=parallel\ocr-next\SmallTextOcr.cs"
)
if /i "%SV_MODULES%"=="speech" set "TRACKER=parallel\speech\ReadingTracker.cs"
if /i "%SV_MODULES%"=="both" (
  set "OCR=parallel\ocr\WindowsOcr.cs"
  set "VERIFY=parallel\ocr-next\SmallTextOcr.cs"
  set "TRACKER=parallel\speech\ReadingTracker.cs"
)
set "HOST=src\Contracts.cs src\Program.cs src\KokoroSpeech.cs src\OverlaySource.cs src\CaptionPixels.cs src\CaptionOcr.cs src\WindowCapture.cs src\OverlayReader.cs src\VoiceStore.cs src\VoiceWindow.cs src\VoiceWindow.Layout.cs %VERIFY%"
set "LEGACY=src\ScreenReader.cs src\MainWindow.cs src\RegionPicker.cs src\RegionStore.cs"
set "TARGET=/target:winexe /out:SkydiveVoice.exe"
if /i "%~1"=="check" set "TARGET=/target:winexe /out:build\SkydiveVoice.check.exe"
set "TESTREFS="
if /i "%~1"=="test" set TESTREFS=/define:TEST_CAPTURE /reference:System.Numerics.dll,System.Numerics.Vectors.dll,System.Runtime.Numerics.dll,System.Runtime.WindowsRuntime.dll /reference:"%META%\Windows.UI.winmd" /reference:"%META%\Windows.System.winmd"
if /i "%~1"=="test" set "TARGET=/target:exe /out:build\Tests.exe /main:SkydiveVoice.Tests %LEGACY% tests\*.cs"
if /i "%~1"=="modules" set "TARGET=/target:exe /out:build\ModuleTests.exe /main:SkydiveVoice.Tests /define:MODULES %LEGACY% tests\*.cs parallel\ocr\tests\OcrTests.cs parallel\speech\tests\SpeechTests.cs parallel\speech-next\tests\VoiceTests.cs"
"%CSC%" /nologo /noconfig /codepage:65001 /langversion:5 /warnaserror+ /optimize+ ^
  /reference:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Runtime.dll,System.Runtime.InteropServices.WindowsRuntime.dll ^
  /reference:"%META%\Windows.Foundation.winmd" /reference:"%META%\Windows.Media.winmd" ^
  /reference:"%META%\Windows.Graphics.winmd" /reference:"%META%\Windows.Globalization.winmd" ^
  /reference:"%META%\Windows.Storage.winmd" /reference:"%SPEECH%" ^
  /win32manifest:src\app.manifest %TESTREFS% %TARGET% %HOST% %OCR% %VOICE% %TRACKER%
exit /b %errorlevel%

:missing
echo Missing local .NET Framework C# compiler, System.Speech or WinMetadata. See README.md.
exit /b 1
