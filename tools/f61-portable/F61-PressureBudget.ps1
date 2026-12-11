# Pure admission rule, values in MiB.
function Get-F61PressureBudget {
    param([long]$TotalMb,[long]$AvailableMb,[int]$RequestedMb)
    if ($TotalMb -le 0 -or $AvailableMb -le 0 -or $AvailableMb -gt $TotalMb -or
        $RequestedMb -lt 16 -or $RequestedMb -gt 512) {return 0}
    $limit = [Math]::Min([Math]::Min($RequestedMb,[Math]::Floor($TotalMb * 0.05)), $AvailableMb - 3328)
    if ($limit -lt 16) {return 0}
    return [int](16 * [Math]::Floor($limit / 16))
}
function Test-F61PressureNextChunk {
    param([long]$AvailableMb,[int]$AllocatedMb,[int]$BudgetMb)
    return ($AvailableMb -ge 3344 -and $AllocatedMb -ge 0 -and
        $AllocatedMb + 16 -le $BudgetMb -and $BudgetMb -le 512)
}
