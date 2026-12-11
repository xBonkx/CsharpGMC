$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'F61-PressureBudget.ps1')
$cases=@(
    @{T=16384;A=12000;R=512;E=512},
    @{T=8192;A=6000;R=512;E=400},
    @{T=4096;A=3500;R=256;E=160},
    @{T=4096;A=3343;R=256;E=0},
    @{T=8192;A=2000;R=256;E=0},
    @{T=8192;A=9000;R=256;E=0},
    @{T=16384;A=12000;R=513;E=0},
    @{T=16384;A=12000;R=31;E=16},
    @{T=0;A=0;R=256;E=0}
)
foreach ($c in $cases) {
    $actual=Get-F61PressureBudget $c.T $c.A $c.R
    if ($actual -ne $c.E) {throw "Budget mismatch: $actual vs $($c.E)"}
}
if (!(Test-F61PressureNextChunk 3344 0 16)) {throw 'Valid chunk denied'}
if (Test-F61PressureNextChunk 3343 0 16) {throw 'Low headroom admitted'}
if (Test-F61PressureNextChunk 9000 16 16) {throw 'Budget overrun'}
if (Test-F61PressureNextChunk 9000 0 528) {throw 'Cap overrun'}
if (Test-F61PressureNextChunk 9000 -16 256) {throw 'Negative allocation admitted'}
Write-Host 'PASS: 14 pure budget/admission cases; no memory allocated, no SQL.'
