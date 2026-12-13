$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$rows=@()
foreach($variant in @('Baseline','Optimized','OptimizedReadyToRun','DeferredShell')) {
    $package=Join-Path $root "Benchmarks\$variant"
    $series=Get-ChildItem -LiteralPath "$package\outputs" -Directory -Filter 'f61-series-*' | Sort-Object LastWriteTime -Descending | Where-Object {
        $candidate=Join-Path $_.FullName 'series.json'
        if(Test-Path -LiteralPath $candidate){$c=Get-Content -LiteralPath $candidate -Raw | ConvertFrom-Json; !$c.DetailedTrace -and $c.Status -eq 'COMPLETE' -and $c.AcceptedRuns -eq 3}
    } | Select-Object -First 1
    $file=Join-Path $series.FullName 'series.json'
    if(!(Test-Path -LiteralPath $file)){continue}
    $result=Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    foreach($step in @($result.Steps | Where-Object Mode -eq 'Test')) {
        $rows+=[pscustomobject]@{Variant=$variant;Run=$step.Step-1;Data=$step.DataStatus;Cleaned=$step.Cleaned;QueueMaxMs=$step.QueueMaxMs;OpeningGapMaxMs=$step.OpeningGapMaxMs;EditGapMaxMs=$step.EditGapMaxMs;AdmissionMaxMs=$step.AdmissionMaxMs;SqlPingMaxMs=$step.SqlPingMaxMs;Series=$series.Name}
    }
}
$rows | Export-Csv -LiteralPath (Join-Path $root 'Results\Optimization\comparison.csv') -NoTypeInformation -Encoding utf8
$rows | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'Results\Optimization\comparison.json') -Encoding utf8
$rows | Format-Table Variant,Run,Data,Cleaned,QueueMaxMs,OpeningGapMaxMs,EditGapMaxMs,AdmissionMaxMs
