param(
    # Ordered variants for one alternating block, e.g. GlmStep1,Baseline,GlmStep1,Baseline.
    [Parameter(Mandatory = $true)][string]$Sequence,
    # Label of the block: pass 1 of the comparison.
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9._-]{1,24}$')][string]$Block,
    [ValidateRange(1, 3)][int]$Repeats = 3,
    # Fixed settling pause between series so every variant sees the same conditions.
    [ValidateRange(0, 120)][int]$PauseSeconds = 15
)
# Runs whole F61 home series one after another through Run-GlmPerformance.ps1 and stops at the
# first series that is not COMPLETE with data PASS, cleanup and no leftover pilot database.
# All series of the block are measured in the same session; no build or profiler runs here.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$logs = Join-Path $root "Results\GLM\runs\_logs\$Block"
New-Item -ItemType Directory -Path $logs -Force | Out-Null
Add-Type -Namespace Glm -Name NativeMethods -MemberDefinition '[DllImport("kernel32.dll", SetLastError = true)] public static extern uint SetThreadExecutionState(uint esFlags);'
# ES_CONTINUOUS | ES_SYSTEM_REQUIRED on this script's own thread: no idle sleep for the whole block.
$previousState = [Glm.NativeMethods]::SetThreadExecutionState([uint32]2147483649)
$index = 0
try {
    foreach ($variant in ($Sequence -split ',' | ForEach-Object Trim | Where-Object { $_ })) {
        $index++
        $load = Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'" | Select-Object -ExpandProperty PercentProcessorTime
        $free = [math]::Round((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1MB, 2)
        Write-Output ('[{0}] {1} #{2}: host cpu={3}% freeMem={4}GB' -f $Block, $variant, $index, $load, $free)
        $log = Join-Path $logs ('{0:00}-{1}-{2}.log' -f $index, $variant, [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ'))
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'Run-GlmPerformance.ps1') -Variant $variant -Repeats $Repeats -Tag $Block *> $log
        $code = $LASTEXITCODE
        $lines = @(Get-Content -LiteralPath $log | Where-Object { $_ -match ' step \d+: |: status=|Leftover|Original hosts|Hosts changed|Series did not|Exception|rejected' })
        $lines | ForEach-Object { Write-Output ('    ' + $_.Trim()) }
        [pscustomobject]@{ Block = $Block; Index = $index; Variant = $variant; ExitCode = $code; HostCpuPercent = $load; FreeMemoryGb = $free
            Log = $log; FinishedUtc = [DateTime]::UtcNow.ToString('O') } | ConvertTo-Json -Compress |
            Add-Content -LiteralPath (Join-Path $logs 'block.jsonl') -Encoding utf8
        if ($code -ne 0) { throw ('Series failed; block stopped before the next variant. Log: ' + $log) }
        if ($PauseSeconds -gt 0) { Start-Sleep -Seconds $PauseSeconds }
    }
    Write-Output ('Block ' + $Block + ' finished: ' + $index + ' series.')
}
finally {
    # ES_CONTINUOUS alone: this thread's request is released; the power plan itself was never changed.
    [void][Glm.NativeMethods]::SetThreadExecutionState([uint32]2147483648)
}
