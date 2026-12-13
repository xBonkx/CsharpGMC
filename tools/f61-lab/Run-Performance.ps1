param([ValidateSet('Baseline','Optimized','OptimizedReadyToRun','DeferredShell','CpuProfile')][string]$Variant='Baseline',[ValidateRange(1,3)][int]$Repeats=3,[switch]$DetailedTrace)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$package=Join-Path $root "Benchmarks\$Variant"
$destination=Join-Path $root ('Results\Optimization\'+$Variant+'-'+[DateTime]::UtcNow.ToString('yyyyMMddTHHmmssZ'))
New-Item -ItemType Directory -Path $destination | Out-Null
$state=Get-Content -LiteralPath (Join-Path $root 'Manual\fixture.json') -Raw | ConvertFrom-Json
if(!$state.Cleaned){throw 'Existing manual fixture not cleaned; performance run rejected'}
$hostsPath='C:\Windows\System32\drivers\etc\hosts'
$original=[IO.File]::ReadAllBytes($hostsPath)
$temporary=[byte[]]($original+[Text.Encoding]::ASCII.GetBytes("`r`n192.168.101.13 WIN-PJILKU9M5U1 # temporary F61 performance comparison`r`n"))
[IO.File]::WriteAllBytes((Join-Path $destination 'hosts-original.bin'),$original)
[IO.File]::WriteAllBytes($hostsPath,$temporary)
try {
    Clear-DnsClientCache
    $env:GMC_F61_NET_PASSWORD=(Get-Content -LiteralPath (Join-Path $root 'Private\runner-password.txt') -Raw).Trim()
    $env:GMC_SMETA_NO_UPDATE='1'
    $before=@(Get-ChildItem -LiteralPath $package -Filter 'F61-Series-*.zip' | ForEach-Object Name)
    & (Join-Path $package 'Run-F61HomeSeries.ps1') -HomeServer WIN-PJILKU9M5U1 -HomePort 14333 -SqlLogin -Repeats $Repeats -DetailedTrace:$DetailedTrace
} finally {
    $env:GMC_F61_NET_PASSWORD=$null
    Get-ChildItem -LiteralPath $package -Filter 'F61-Series-*.zip' | Where-Object {$_.Name -notin $before} | Copy-Item -Destination $destination
    $last=Get-ChildItem -LiteralPath (Join-Path $package 'outputs') -Directory -Filter 'f61-series-*' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if($last){Copy-Item -LiteralPath $last.FullName -Destination $destination -Recurse}
    if($Variant -eq 'CpuProfile'){Get-ChildItem -LiteralPath "$package\outputs" -Filter 'cpu-*.nettrace' | Copy-Item -Destination $destination}
    if([Convert]::ToBase64String([IO.File]::ReadAllBytes($hostsPath)) -eq [Convert]::ToBase64String($temporary)){
        [IO.File]::WriteAllBytes($hostsPath,$original);Clear-DnsClientCache;Write-Output 'Original hosts restored'
    }else{throw 'Hosts changed concurrently; preserved for review'}
    Write-Output ('Performance artifacts: '+$destination)
}
