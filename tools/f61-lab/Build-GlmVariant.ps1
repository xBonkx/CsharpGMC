param(
    # Variant = benchmark package name under Benchmarks\ and build folder under Builds\.
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9]{3,24}$')][string]$Variant,
    # Source folder under Source\ (working copies only; Baseline is immutable and is never built here).
    [ValidateSet('GLM', 'GLM-Control')][string]$Source = 'GLM',
    # One-line description stored in the package metadata (f61-portable.json WorkingTree).
    [Parameter(Mandatory = $true)][string]$Note,
    # Re-assemble the package from Builds\<Variant> without compiling again.
    [switch]$SkipBuild
)
# Builds the product DLLs of a lab working copy and assembles a benchmark package
# from the untouched Baseline package: same diagnostic harness, runtime, SQL guards.
# Only app\GMC-Smeta-Next.dll, app\GmcSmeta.Core.dll and the package metadata differ.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$output = Join-Path $root "Builds\$Variant"
$package = Join-Path $root "Benchmarks\$Variant"
$results = Join-Path $root 'Results\GLM'
$log = Join-Path $results "$Variant-build.log"
$project = Join-Path $root "Source\$Source\src\GmcSmeta.App\GmcSmeta.App.csproj"
$packages = Join-Path $root '.packages'
New-Item -ItemType Directory -Path $results -Force | Out-Null
if ($SkipBuild) {
    if (!(Test-Path -LiteralPath $output)) { throw "Nothing to package: $output" }
} else {
    if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
    # Same configuration as the product build (dotnet build -c Release); no ReadyToRun, no trimming.
    & dotnet build $project -c Release --nologo "-p:RestorePackagesPath=$packages" -o $output *> $log
    if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 25; throw 'Lab variant build failed' }
}
$built = @('GMC-Smeta-Next.dll', 'GmcSmeta.Core.dll')
foreach ($name in $built) { if (!(Test-Path -LiteralPath (Join-Path $output $name))) { throw "Missing $name" } }
# Existing outputs\ and result archives of this variant are kept; harness files are overwritten
# from the Baseline package, so the variant never carries a stale harness file.
New-Item -ItemType Directory -Path $package -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $root 'Benchmarks\Baseline') -Force |
    Where-Object { $_.Name -ne 'outputs' -and $_.Name -notlike 'F61-Results-*' -and $_.Name -notlike 'F61-Series-*' } |
    Copy-Item -Destination $package -Recurse -Force
Copy-Item -LiteralPath (Join-Path $output 'GMC-Smeta-Next.dll'), (Join-Path $output 'GmcSmeta.Core.dll') -Destination (Join-Path $package 'app')
$metaPath = Join-Path $package 'f61-portable.json'
$meta = Get-Content -LiteralPath (Join-Path $root 'Benchmarks\Baseline\f61-portable.json') -Raw | ConvertFrom-Json
$meta.WorkingTree = @($meta.WorkingTree) + @('LAB experiment ' + $Variant + ': ' + $Note)
$meta | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $metaPath -Encoding utf8
$manifestPath = Join-Path $package 'files.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
# The metadata file is part of the manifest too; refresh every file this script touches.
$changed = @('app\GMC-Smeta-Next.dll', 'app\GmcSmeta.Core.dll', 'f61-portable.json')
foreach ($entry in $manifest) {
    if ($changed -contains $entry.Path) {
        $entry.Sha256 = (Get-FileHash -LiteralPath (Join-Path $package $entry.Path) -Algorithm SHA256).Hash
    }
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding utf8
# Same verification as Run-F61.ps1: the harness must accept the package as is.
$prefix = [IO.Path]::GetFullPath($package).TrimEnd('\') + '\'
foreach ($entry in (Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json)) {
    $path = [IO.Path]::GetFullPath((Join-Path $package $entry.Path))
    if (!$path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -or
        !(Test-Path -LiteralPath $path -PathType Leaf) -or
        (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.Sha256) {
        throw ('Package verification failed for ' + $entry.Path)
    }
}
# The harness and runtime must stay byte-identical to the Baseline package.
foreach ($name in @('app\GmcSmeta.App.Checks.dll', 'Run-F61.ps1', 'Run-F61HomeSeries.ps1', 'tools\local-qa\Invoke-IsolatedWpf.ps1')) {
    $a = Join-Path $package $name; $b = Join-Path $root "Benchmarks\Baseline\$name"
    if ((Get-FileHash -LiteralPath $a).Hash -ne (Get-FileHash -LiteralPath $b).Hash) { throw "Harness differs: $name" }
}
Get-Item -LiteralPath (Join-Path $package 'app\GMC-Smeta-Next.dll'), (Join-Path $package 'app\GmcSmeta.Core.dll') |
    ForEach-Object { [pscustomobject]@{ Name = $_.Name; Length = $_.Length; Sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash } } |
    Format-Table -AutoSize
Write-Output ('Package: ' + $package)
Write-Output ('Build log: ' + $log)
