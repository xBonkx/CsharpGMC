param([ValidateSet('OptimizedReadyToRun','DeferredShell')][string]$Variant='OptimizedReadyToRun')
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$output=Join-Path $root 'Builds\ReadyToRun'
$log=Join-Path $root 'Results\Optimization\readytorun-build.log'
& dotnet publish (Join-Path $root 'Source\Optimized\src\GmcSmeta.App\GmcSmeta.App.csproj') -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true -p:RuntimeFrameworkVersion=10.0.12 -p:RestorePackagesPath="$root\.packages" -o $output --nologo *> $log
if($LASTEXITCODE -ne 0){Get-Content -LiteralPath $log -Tail 15;throw 'ReadyToRun build failed'}
$package=Join-Path $root "Benchmarks\$Variant"
New-Item -ItemType Directory -Path $package -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $root 'Benchmarks\Optimized') -Force | Where-Object {$_.Name -ne 'outputs' -and $_.Name -notlike 'F61-Results-*' -and $_.Name -notlike 'F61-Series-*'} | Copy-Item -Destination $package -Recurse
Copy-Item -LiteralPath "$output\GMC-Smeta-Next.dll","$output\GmcSmeta.Core.dll" -Destination "$package\app"
$meta=Get-Content -LiteralPath "$package\f61-portable.json" -Raw | ConvertFrom-Json
$meta.WorkingTree=@('LAB experimental: exact sliced DocumentColumnFit; background FIFO Undo receipts; ReadyToRun precompiled product DLLs for runtime 10.0.12; same diagnostic harness/runtime/SQL guards')
if($Variant -eq 'DeferredShell'){$meta.WorkingTree+= 'Object page markup deferred until first use; original names and event handlers retained'}
$meta | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$package\f61-portable.json" -Encoding utf8
$manifest=Get-Content -LiteralPath "$package\files.json" -Raw | ConvertFrom-Json
foreach($entry in $manifest){$entry.Sha256=(Get-FileHash -LiteralPath (Join-Path $package $entry.Path)).Hash}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$package\files.json" -Encoding utf8
Get-Item -LiteralPath "$output\GMC-Smeta-Next.dll","$output\GmcSmeta.Core.dll" | Select-Object Name,Length
