param([Parameter(Mandatory=$true)][string]$Launcher,[switch]$RunProbe)
$ErrorActionPreference='Stop'
if($PSVersionTable.PSVersion.Major -ne 5){throw 'Run with Windows PowerShell 5.1'}
$tokens=$null;$errors=$null
[void][System.Management.Automation.Language.Parser]::ParseFile($Launcher,[ref]$tokens,[ref]$errors)
if($errors.Count){Write-Output ('FAIL PS5 parser: '+$errors.Count+' errors');exit 1}
Write-Output 'PASS Windows PowerShell 5.1 parser'
& $Launcher -Report
if(-not $?) {exit 1}
Write-Output 'PASS Windows PowerShell 5.1 report'
if($RunProbe){& $Launcher -CheckOnly;if(-not $?){exit 1};Write-Output 'PASS Windows PowerShell 5.1 startup probe'}
