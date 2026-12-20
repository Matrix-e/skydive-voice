param([switch]$CoreOnly)

$ErrorActionPreference = 'Stop'
$module = Split-Path -Parent $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent $module)
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$speech = Get-ChildItem -Path "$env:SystemRoot\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_*\System.Speech.dll" |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $speech) { throw 'System.Speech.dll not found.' }

$sources = @(
    (Join-Path $root 'src\Contracts.cs')
    (Join-Path $root 'tests\TrackerTests.cs')
    (Join-Path $root 'tests\AudioTests.cs')
    (Join-Path $module 'ReadingTracker.cs')
    (Join-Path $module 'WindowsSpeech.cs')
    (Join-Path $PSScriptRoot 'SpeechTests.cs')
)
$runner = Join-Path $PSScriptRoot ("SpeechTests-" + [Guid]::NewGuid().ToString('N') + ".exe")
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
try {
    $env:TEMP = $env:TMP = $PSScriptRoot
    & $compiler /nologo /noconfig /codepage:65001 /langversion:5 /warnaserror+ /optimize+ /target:exe /utf8output "/out:$runner" '/reference:System.dll,System.Core.dll,System.Drawing.dll' "/reference:$speech" @sources
    if ($LASTEXITCODE -ne 0) { throw 'Speech test compilation failed.' }
    if ($CoreOnly) { & $runner --core } else { & $runner }
    if ($LASTEXITCODE -ne 0) { throw 'Speech tests failed.' }
}
finally {
    $env:TEMP, $env:TMP = $oldTemp, $oldTmp
    if (Test-Path -LiteralPath $runner) { Remove-Item -LiteralPath $runner }
}
