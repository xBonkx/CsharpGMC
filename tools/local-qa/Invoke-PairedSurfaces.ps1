# Paired design acceptance: the real C# workspace and the real Python reference on their own
# demo databases, both on the isolated desktop (no focus change, no visible windows).
# Output: <Out>/wpf and <Out>/qt with one JSON + PNG per state, same schema.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^GmcSmetaPilot_[A-Za-z0-9_]+$')][string]$CSharpDatabase,
    [Parameter(Mandatory)][ValidatePattern('^GmcSmetaPilot_Demo_Python_[0-9a-f]{12}$')][string]$PythonDatabase,
    [Parameter(Mandatory)][string]$Reference,
    [Parameter(Mandatory)][string]$Out,
    [int[]]$Documents = @(3, 2, 4),
    [string]$Python = 'python'
)
$ErrorActionPreference = 'Stop'
$Out = [IO.Path]::GetFullPath($Out)
if ($Out -match '\s') { throw 'Use an output path without spaces.' }
$Reference = (Resolve-Path -LiteralPath $Reference).Path
if ($Reference -match '\s') { throw 'Use a reference checkout path without spaces.' }
New-Item -ItemType Directory -Force -Path $Out | Out-Null
# The C# side runs in its real --demo mode: DemoMode.ConfigureProcess isolates the profile itself.
$childEnvironment = @{
    GMC_PAIRED_DUMP_OUT = "$Out/wpf"
    GMC_PAIRED_DUMP_DOCUMENTS = ($Documents -join ',')
}
$launcher = Join-Path $PSScriptRoot 'Invoke-IsolatedWpf.ps1'
& $launcher -Mode "--demo $CSharpDatabase" -Log 'paired-wpf.log' -ChildEnvironment $childEnvironment -TimeoutSeconds 420
$wpfExit = $LASTEXITCODE
& $launcher -ExecutablePath (Get-Command $Python).Source `
    -Mode "tools/local-qa/paired_qt_reference.py --reference $Reference --demo $PythonDatabase --out $Out/qt" `
    -Log 'paired-qt.log' -TimeoutSeconds 420
$qtExit = $LASTEXITCODE
"WPF exit $wpfExit; Qt exit $qtExit"
if ($wpfExit -ne 0 -or $qtExit -ne 0) { exit 1 }
exit 0
