param([switch]$CoreOnly, [switch]$MutedPlayback)

$ErrorActionPreference = 'Stop'
if ($CoreOnly -and $MutedPlayback) { throw 'Choose either -CoreOnly or -MutedPlayback.' }
$module = Split-Path -Parent $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent $module)
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$speech = Get-ChildItem -Path "$env:SystemRoot\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_*\System.Speech.dll" |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $speech) { throw 'System.Speech.dll not found.' }
$meta = Join-Path $env:SystemRoot 'System32\WinMetadata'
$refs = @(
    '/reference:System.dll,System.Core.dll,System.Drawing.dll,System.Runtime.dll,System.Runtime.InteropServices.WindowsRuntime.dll'
    "/reference:$meta\Windows.Foundation.winmd"
    "/reference:$meta\Windows.Media.winmd"
    "/reference:$meta\Windows.Storage.winmd"
    "/reference:$speech"
)
$sources = @(
    (Join-Path $root 'src\Contracts.cs')
    (Join-Path $root 'tests\TrackerTests.cs')
    (Join-Path $root 'tests\AudioTests.cs')
    (Join-Path $root 'parallel\speech\ReadingTracker.cs')
    (Join-Path $root 'parallel\speech\tests\SpeechTests.cs')
    (Join-Path $module 'LocalVoice.cs')
    (Join-Path $module 'WindowsSpeech.cs')
    (Join-Path $module 'WinRtSpeech.cs')
    (Join-Path $PSScriptRoot 'VoiceTests.cs')
)
$runner = Join-Path $PSScriptRoot ('VoiceTests-' + [Guid]::NewGuid().ToString('N') + '.exe')
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
try {
    $env:TEMP = $env:TMP = $PSScriptRoot
    & $compiler /nologo /noconfig /codepage:65001 /langversion:5 /warnaserror+ /optimize+ /target:exe /utf8output "/out:$runner" /main:SkydiveVoice.VoiceTests @refs @sources
    if ($LASTEXITCODE -ne 0) { throw 'Voice test compilation failed.' }
    if ($CoreOnly) { & $runner --core }
    elseif ($MutedPlayback) { & $runner --muted }
    else { & $runner }
    if ($LASTEXITCODE -ne 0) { throw 'Voice tests failed.' }
}
finally {
    $env:TEMP, $env:TMP = $oldTemp, $oldTmp
    if (Test-Path -LiteralPath $runner) { Remove-Item -LiteralPath $runner }
}
