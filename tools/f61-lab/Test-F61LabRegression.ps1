param()
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$classes = @(
    'CostTabIndependentReadback','KnownDocumentImage','MaterialsSnapshotProjection',
    'StartupReadLease','EagerWorkspaceStartup','TotalsPublishedBaseline',
    'PendingCostResume','AcceptedCostNavigation','EstimateCachePolicy',
    'WorkspaceNavigationPolicy','EstimateEditorPolicy','CostTabRevisionPolicy',
    'NavigationReadCancellation','SparseAndNavigation','WriteRetentionEvidence',
    'EstimateReloadScheduling','LocalUndo','ConcurrentCell','CellWriteBaseline'
)
$filter = ($classes | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
& dotnet test (Join-Path $repo 'tests/GmcSmeta.Core.Tests/GmcSmeta.Core.Tests.csproj') -c Release --nologo --filter $filter --logger 'console;verbosity=minimal'
if ($LASTEXITCODE -ne 0) { throw 'BUG-F61 targeted regression failed' }
