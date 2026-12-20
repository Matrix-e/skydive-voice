param(
    [ValidateSet('all','checks','captions','fonts','report')]
    [string]$Suite = 'all',
    [switch]$Detail
)
$ErrorActionPreference = 'Stop'
$csc = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (!(Test-Path -LiteralPath $csc)) { $csc = "$env:SystemRoot\Microsoft.NET\Framework\v4.0.30319\csc.exe" }
$meta = "$env:SystemRoot\System32\WinMetadata"
$options = @('/nologo','/noconfig','/codepage:65001','/langversion:5','/warnaserror+','/optimize+',
    '/reference:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Runtime.dll')
$options += @('Foundation','Media','Graphics','Globalization','Storage') | ForEach-Object {
    "/reference:$meta\Windows.$_.winmd"
}
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
Push-Location -LiteralPath $PSScriptRoot
$id = [Guid]::NewGuid().ToString('N')
$baseline = "tests\$id.cs"
$exe = "tests\$id.exe"
try {
    $env:TEMP = (Resolve-Path -LiteralPath tests).Path
    $env:TMP = $env:TEMP
    # Compile the read-only host implementation under a different name for paired comparisons.
    $source = Get-Content -LiteralPath ..\..\src\SmallTextOcr.cs -Encoding UTF8 -Raw
    $source.Replace('SmallTextOcr','BaselineSmallTextOcr') | Set-Content -LiteralPath $baseline -Encoding UTF8
    & $csc @options "/out:$exe" ..\..\src\Contracts.cs ..\ocr\WindowsOcr.cs $baseline SmallTextOcr.cs tests\Benchmark.cs
    if ($LASTEXITCODE) { throw 'Compile failed' }
    & ".\$exe" $Suite $Detail.IsPresent
    if ($LASTEXITCODE) { throw 'OCR regression failed' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
    if (Test-Path -LiteralPath $baseline) { Remove-Item -LiteralPath $baseline }
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    Pop-Location
}
