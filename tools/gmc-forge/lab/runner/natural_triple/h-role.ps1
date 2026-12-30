# Fixed fresh-H triple role; pending reviewed common SHA. No arbitrary executable/env/mode.
param([Parameter(Mandatory=$true)][ValidateSet('a','b','c')][string]$Role,[switch]$Preflight,[string]$AttemptSha,
      [Parameter(Mandatory=$true)][string]$ForgeGate,[Parameter(Mandatory=$true)][string]$GateToken)
$ErrorActionPreference='Stop'
try {
 $pin='__H_REVIEWED_COMMON_SHA__'; if($pin -cnotmatch '^[0-9a-f]{64}$'){throw 'H_COMMON_PIN_REVIEW_REQUIRED'}
 $common=Join-Path $PSScriptRoot 'h-driver-common.ps1'; $part=$common
 while($part){$item=Get-Item -LiteralPath $part -Force;if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'H_COMMON_REPARSE_REFUSED'};$parent=[IO.Path]::GetDirectoryName($part);if(!$parent -or $parent -eq $part){break};$part=$parent}
 $s=[IO.File]::Open($common,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read);$bootstrapDigest=[Security.Cryptography.SHA256]::Create()
 try {if($s.Length -gt 65536 -or [BitConverter]::ToString($bootstrapDigest.ComputeHash($s)).Replace('-','').ToLowerInvariant() -cne $pin){throw 'H_COMMON_PIN_CHANGED'}; . $common} finally {$bootstrapDigest.Dispose();$s.Dispose()}
 $p=HContext
 HNeed ($Role -cmatch '^[abc]$') 'H_ROLE_REFUSED'
 if($Preflight){HNeed (!$AttemptSha) 'H_HARMLESS_ATTEMPT_REFUSED'; HPristine $p; HVerifyGate $p 'harmless' $Role $ForgeGate $GateToken ''; HPristine $p}
 else {HNeed ($AttemptSha -ceq (HAttempt $p)) 'H_ATTEMPT_SHA_MISMATCH'; HVerifyGate $p 'role' $Role $ForgeGate $GateToken $AttemptSha; HNeed ($AttemptSha -ceq (HAttempt $p)) 'H_ATTEMPT_CHANGED'}
 # Gate already verified. Only exact reviewed target is parsed (never output).
 $connection=HLocalTarget $p
 . $p.Clear
 HNeed (@([Environment]::GetEnvironmentVariables('Process').Keys|Where-Object{[string]$_ -like 'GMC_*'}).Count -eq 0) 'H_PROCESS_ENV_NOT_CLEARED'
 [Environment]::SetEnvironmentVariable('ComSpec',$p.Cmd,'Process')
 $trace=Join-Path $p.Run "trace-$Role"
 $child=@{GMC_SMETA_SQL_CONNECTION=$connection;GMC_INPUT_DISPOSABLE_COPY='YES';GMC_INPUT_DATABASE_GUID=$p.Guid;
  GMC_COST_DEPLOYMENT=$p.Deployment;GMC_COST_EPOCH=$p.Epoch;GMC_COST_DOCUMENT='20066';GMC_FINANCIAL_ROOT_CONCURRENT_WPF='1';
  GMC_FINANCIAL_ROOT_CONCURRENT_WPF_TWIN3_NATURAL='1';GMC_FINANCIAL_ROOT_CONCURRENT_POSITIONS='57957,57973,58123';
  GMC_ORDINARY_WPF_ROLE=$Role;GMC_SMETA_NO_UPDATE='1';GMC_SMETA_AUTO_RESTART='0';GMC_SMETA_TEST_DIAGNOSTICS_DIR=$trace;GMC_SMETA_TEST_DIAGNOSTICS_SHA=$p.RepoSha}
 if($Preflight){[Console]::WriteLine("FORGE_REVIEWED_ROLE_HARMLESS_PASS role=$Role portable_sha=True child_env_ready=True gate_verified=True no_app=True no_sql=True");exit 0}
 $claim=HJson (Join-Path $p.Run "role-$Role-start.json")
 HNeed (@($claim.PSObject.Properties).Count -eq 2 -and $claim.role -ceq $Role -and $claim.attemptSha256 -ceq $AttemptSha) 'H_ROLE_START_CLAIM_MISMATCH'
 $trace=HSafePath $trace; HNeed ([IO.Directory]::Exists($trace)) 'H_ROLE_TRACE_DIR_MISSING'
 $nativeClaim=Join-Path $p.Barrier "$Role-claimed"
 HNeed (!(Test-Path -LiteralPath $nativeClaim)) 'H_NATIVE_ROLE_ALREADY_CLAIMED'
 $log=HSafePath (Join-Path $p.Run "role-$Role.log") $true
 HNeed (!(Test-Path -LiteralPath $log)) 'H_ROLE_LOG_ALREADY_EXISTS'
 $output=HSafePath (Join-Path $p.Repo 'outputs')
 HNeed ([IO.Directory]::Exists($output) -and [IO.Path]::GetPathRoot($output) -ieq [IO.Path]::GetPathRoot($log)) 'H_LOG_ROUTE_REFUSED'
 $from=[Uri]($output.TrimEnd('\')+'\');$to=[Uri]$log
 $relative=[Uri]::UnescapeDataString($from.MakeRelativeUri($to).ToString()).Replace('/','\')
 HNeed ([IO.Path]::GetFullPath((Join-Path $output $relative)) -ieq $log) 'H_LOG_ROUTE_MISMATCH'
 # Recheck exact relevant bytes immediately before existing isolated desktop launch.
 $null=HFile $p.App $p.AppSha;$null=HFile $p.Dll $p.DllSha;$null=HFile $p.Core $p.CoreSha;$null=HFile $p.Launcher $p.LauncherSha
 HNeed ($AttemptSha -ceq (HAttempt $p)) 'H_ATTEMPT_CHANGED'
 & $p.Launcher -Mode '--runtime-financial-root-series-concurrent-check' -Log $relative -ExecutablePath $p.App -ChildEnvironment $child -TimeoutSeconds 230 | Out-Null
 exit $LASTEXITCODE
} catch { $reason=$_.Exception.Message;if($reason -cnotmatch '^H_[A-Z0-9_]{1,80}$'){$reason='H_ROLE_DRIVER_REFUSED'};[Console]::WriteLine($reason); exit 1 }
