param(
    [ValidateSet('GLM', 'GLM-Control')][string]$Source = 'GLM',
    # Targeted xUnit classes only (filter by simple name); never the full suite here.
    [string[]]$Classes = @(
        'EstimateReloadSchedulingSourceTests',
        'SummaryViewSourceTests',
        'MaterialsWriteLifecycleTests',
        'EstimateMutationGateCompletionSourceTests',
        'EstimateMutationGuardFeedbackSourceTests',
        'MaterialsWriteLifecycleTests',
        'ConcurrentCell',
        # Step 3: cost-tab readback after a confirmed write (evidence rule and source guards).
        'CostTabIndependentReadback',
        'EmbeddedCostReadbackProjectionSourceTests',
        'CellWriteBaselineTests',
        'LocalUndoTests',
        'CostTabRevisionPolicyTests',
        'UndoManagerTests',
        'SqlRevisionTraceSourceTests',
        # Step 4a: the writer skips the locked whole-document read only for a fresh image.
        'KnownDocumentImage',
        'MaterialsSnapshotProjection',
        'StartupReadLeaseTests',
        'EagerWorkspaceStartupSourceTests',
        'WorkspaceLifecyclePolicyTests',
        'NavigationReadCancellationTests',
        'StartupTraceCoverageTests',
        'TotalsPublishedBaselineSourceTests',
        'AcceptedCostNavigationSourceTests',
        'PendingCostResumeSourceTests'
    )
)
# Builds Core + Core.Tests of a lab working copy and runs only the named test classes.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root "Source\$Source\tests\GmcSmeta.Core.Tests\GmcSmeta.Core.Tests.csproj"
$packages = Join-Path $root '.packages'
$results = Join-Path $root 'Results\GLM'
$log = Join-Path $results "$Source-targeted-tests.log"
$filter = ($Classes | Select-Object -Unique | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
New-Item -ItemType Directory -Path $results -Force | Out-Null
# A rebuilt project emits compiler warnings on stderr; under Stop, PowerShell 5.1 would turn
# the first such line into a terminating error and cut the run before the summary.
$ErrorActionPreference = 'Continue'
& dotnet test $project -c Release --nologo "-p:RestorePackagesPath=$packages" --filter $filter --logger 'console;verbosity=normal' *> $log
$code = $LASTEXITCODE
$ErrorActionPreference = 'Stop'
Get-Content -LiteralPath $log -Tail 12
Write-Output ("ExitCode: " + $code + "  Log: " + $log)
if ($code -ne 0) { throw 'Targeted tests failed' }
