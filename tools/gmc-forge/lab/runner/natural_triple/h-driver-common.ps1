# Fixed fresh-H-only driver functions. Do not execute this draft.
# Parent wrapper pins this file's exact SHA256 before dot-sourcing.
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2
$script:H = [ordered]@{
 Reviewed=$false
 Repo='__REVIEWED_REPO__'
 Fixture='__REVIEWED_FIXTURE__'
 Run='__REVIEWED_RUN__'
 Preflight='__REVIEWED_PREFLIGHT__'
 RepoSha='__REVIEWED_REPOSHA__'
 Database='__REVIEWED_DATABASE__'
 Guid='__REVIEWED_GUID__'
 Deployment='__REVIEWED_DEPLOYMENT__'
 Epoch='__REVIEWED_EPOCH__'
 ApprovedSha='__REVIEWED_APPROVEDSHA__'
 ManifestSha='__REVIEWED_MANIFESTSHA__'
 PreflightSha='__REVIEWED_PREFLIGHTSHA__'
 AppSha='__REVIEWED_APPSHA__'
 DllSha='__REVIEWED_DLLSHA__'
 CoreSha='__REVIEWED_CORESHA__'
 LauncherSha='__REVIEWED_LAUNCHERSHA__'
 ClearSha='__REVIEWED_CLEARSHA__'
 PortableSha='__REVIEWED_PORTABLESHA__'
 WinpsSha='__REVIEWED_WINPSSHA__'
 CmdSha='__REVIEWED_CMDSHA__'
 Sqlcmd='__REVIEWED_SQLCMD__'
 SqlcmdSha='__REVIEWED_SQLCMDSHA__'
 J0SqlSha='__REVIEWED_J0SQLSHA__'
 J0LogSha='__REVIEWED_J0LOGSHA__'
 Original39Sha='__REVIEWED_ORIGINAL39SHA__'
 TerminalTemplateSha='__REVIEWED_TERMINALTEMPLATESHA__'
}
function HNeed([bool]$Condition,[string]$Code) {
 if(!$Condition){throw [InvalidOperationException]::new($Code)}
}
function HSafePath([string]$Path,[bool]$Missing=$false) {
 HNeed ($Path -match '^[A-Za-z]:\\[A-Za-z0-9_ .\\-]+$') 'H_UNSAFE_PATH'
 $full=[IO.Path]::GetFullPath($Path).TrimEnd('\')
 HNeed ($full -ieq $Path.TrimEnd('\') -and $full.Length -gt 3) 'H_NONCANONICAL_PATH'
 $part=$full; $first=$true
 while($part) {
  if(![IO.File]::Exists($part) -and ![IO.Directory]::Exists($part)) {
   HNeed ($first -and $Missing -and $null -eq (Get-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue)) 'H_PATH_MISSING'
  } else {
   $item=Get-Item -LiteralPath $part -Force
   HNeed (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'H_REPARSE_PATH'
  }
  $first=$false; $parent=[IO.Path]::GetDirectoryName($part); if(!$parent -or $parent -eq $part){break}; $part=$parent
 }
 return $full
}
function HRawDigest([string]$Path) {
 # Bootstrap only: authenticate existing shared portable_digest before importing it.
 $path=HSafePath $Path
 $s=[IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
 $sha=[Security.Cryptography.SHA256]::Create()
 try { HNeed ($s.Length -gt 0 -and $s.Length -le 268435456) 'H_DIGEST_LIMIT'; return [BitConverter]::ToString($sha.ComputeHash($s)).Replace('-','').ToLowerInvariant() }
 finally { $sha.Dispose(); $s.Dispose() }
}
function HCurrentDigest([string]$Path) {
 $portable=Join-Path $script:H.Repo 'tools\gmc-forge\lab\runner\portable_digest.ps1'
 $portable=HSafePath $portable
 $lock=[IO.File]::Open($portable,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
 try {
  HNeed ((HRawDigest $portable) -ceq $script:H.PortableSha) 'H_PORTABLE_DIGEST_CHANGED'
  . $portable
  return (Get-ForgePortableRoleSha256 (HSafePath $Path))
 } finally {$lock.Dispose()}
}
function HFile([string]$Path,[string]$Expected) {
 $full=HSafePath $Path
 HNeed ((HCurrentDigest $full) -ceq $Expected) 'H_PINNED_FILE_CHANGED'
 return $full
}
function HRead([string]$Path,[int]$Limit=65536,[bool]$AllowEmpty=$false) {
 $full=HSafePath $Path
 $s=[IO.File]::Open($full,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
 try {
  HNeed (($AllowEmpty -or $s.Length -gt 0) -and $s.Length -le $Limit) 'H_METADATA_LIMIT'
  $r=[IO.StreamReader]::new($s,[Text.UTF8Encoding]::new($false,$true),$false,4096,$true)
  try {return $r.ReadToEnd()} finally {$r.Dispose()}
 } finally {$s.Dispose()}
}
function HJson([string]$Path,[int]$Limit=65536) {
 $text=HRead $Path $Limit; if($text[0] -eq [char]0xFEFF){$text=$text.Substring(1)}
 return ($text|ConvertFrom-Json)
}
function HNew([string]$Path,[string]$Text,[int]$Limit=65536) {
 $full=HSafePath $Path $true
 HNeed (!(Test-Path -LiteralPath $full)) 'H_ARTIFACT_ALREADY_EXISTS'
 $b=[Text.UTF8Encoding]::new($false,$true).GetBytes($Text)
 HNeed ($b.Length -gt 0 -and $b.Length -le $Limit) 'H_ARTIFACT_LIMIT'
 $s=[IO.File]::Open($full,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
 try {$s.Write($b,0,$b.Length);$s.Flush($true)} finally {$s.Dispose()}
}
function HHashText([string]$Text) {
 $sha=[Security.Cryptography.SHA256]::Create()
 try{return [BitConverter]::ToString($sha.ComputeHash([Text.UTF8Encoding]::new($false,$true).GetBytes($Text))).Replace('-','').ToLowerInvariant()}
 finally{$sha.Dispose()}
}
function HContext {
 HNeed ($script:H.Reviewed -eq $true) 'H_EXACT_REVIEWED_PINS_REQUIRED'
 $p=$script:H
 foreach($k in @('ApprovedSha','ManifestSha','PreflightSha','AppSha','DllSha','CoreSha','LauncherSha','ClearSha','PortableSha','WinpsSha','CmdSha','SqlcmdSha','J0SqlSha','J0LogSha','Original39Sha','TerminalTemplateSha')) {
  HNeed ($p[$k] -cmatch '^[0-9a-f]{64}$') 'H_UNREVIEWED_SHA_PIN'
 }
 HNeed ($p.RepoSha -cmatch '^[0-9a-f]{40}$' -and $p.Deployment -cmatch '^[0-9a-f]{32}$' -and $p.Deployment -ne ('0'*32)) 'H_UNREVIEWED_IDENTITY_PIN'
 $epoch=[Guid]::Empty; HNeed ([Guid]::TryParseExact($p.Epoch,'D',[ref]$epoch) -and $epoch -ne [Guid]::Empty -and $epoch.ToString('D') -ceq $p.Epoch) 'H_UNREVIEWED_EPOCH'
 $repo=HSafePath $p.Repo; $fixture=HSafePath $p.Fixture; $run=HSafePath $p.Run $true; $pre=HSafePath $p.Preflight
 HNeed ($fixture -ieq $PSScriptRoot -and [IO.Path]::GetDirectoryName($run) -ieq $fixture -and [IO.Path]::GetFileName($run) -cmatch '^forge-run-[0-9a-f]{32}$' -and [IO.Path]::GetDirectoryName($pre) -ieq $fixture -and [IO.Path]::GetFileName($pre) -cmatch '^forge-launcher-preflight-[A-Za-z0-9_-]+$') 'H_EXACT_FIXTURE_PATHS_REQUIRED'
 HNeed (!$fixture.StartsWith($repo+'\',[StringComparison]::OrdinalIgnoreCase) -and !$repo.StartsWith($fixture+'\',[StringComparison]::OrdinalIgnoreCase) -and $repo -ine $fixture) 'H_FIXTURE_MUST_BE_EXTERNAL'
 $p['App']=HFile (Join-Path $repo 'tests\GmcSmeta.App.Checks\bin\Release\net10.0-windows\GmcSmeta.App.Checks.exe') $p.AppSha
 $p['Dll']=HFile ([IO.Path]::ChangeExtension($p.App,'dll')) $p.DllSha
 $p['Core']=HFile (Join-Path ([IO.Path]::GetDirectoryName($p.App)) 'GmcSmeta.Core.dll') $p.CoreSha
 $p['Launcher']=HFile (Join-Path $repo 'tools\local-qa\Invoke-IsolatedWpf.ps1') $p.LauncherSha
 $p['Clear']=HFile (Join-Path $repo 'tools\local-qa\Clear-ReleaseAcceptanceEnvironment.ps1') $p.ClearSha
 $p['Approved']=HFile (Join-Path $fixture 'approved-target.json') $p.ApprovedSha
 $p['Manifest']=HFile (Join-Path $fixture 'forge-lab-manifest.json') $p.ManifestSha
 $p['PreflightFile']=HFile (Join-Path $pre 'preflight-result.json') $p.PreflightSha
 $p['J0Sql']=HFile (Join-Path $fixture 'native-twin-installed-j0-proof.sql') $p.J0SqlSha
 $p['J0Log']=HFile (Join-Path $fixture 'native-twin-installed-j0-proof.log') $p.J0LogSha
 $p['Template']=HFile (Join-Path $fixture 'native-twin-terminal-j6-proof.template.sql') $p.TerminalTemplateSha
 $p['Sqlcmd']=HFile $p.Sqlcmd $p.SqlcmdSha
 $system=[Environment]::GetFolderPath([Environment+SpecialFolder]::System)
 $winps=HFile (Join-Path $system 'WindowsPowerShell\v1.0\powershell.exe') $p.WinpsSha
 $p['Cmd']=HFile (Join-Path $system 'cmd.exe') $p.CmdSha
 HNeed ($PSVersionTable.PSEdition -eq 'Desktop' -and $PSVersionTable.PSVersion.Major -eq 5 -and $PSVersionTable.PSVersion.Minor -eq 1 -and [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName -ieq $winps) 'H_FIXED_WINPS_REQUIRED'
 $p['Barrier']=Join-Path ([Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)) ('GMC_S01_Dot_20261225\forgeNaturalTwinTripleWpf-barriers-'+([Guid]$p.Guid).ToString('N'))
 return $p
}
function HVerifyGate($P,[string]$Purpose,[string]$Role,[string]$ForgeGate,[string]$GateToken,[string]$AttemptSha) {
 HNeed ($GateToken -cmatch '^[0-9a-f]{32}$' -and $GateToken -ne ('0'*32)) 'H_GATE_TOKEN_INVALID'
 $suffix=[IO.Path]::GetFileName($P.Run)
 switch -CaseSensitive ($Purpose) {
  'harmless' { HNeed ($Role -cmatch '^[abc]$' -and !$AttemptSha) 'H_GATE_ROLE_INVALID'; $expect=Join-Path $P.Fixture "forge-harmless-gate-$suffix-$Role.json" }
  'native-j0' { HNeed (!$Role -and !$AttemptSha) 'H_GATE_NATIVE_INVALID'; $expect=Join-Path $P.Fixture "forge-native-j0-gate-$suffix.json" }
  'role' { HNeed ($Role -cmatch '^[abc]$' -and $AttemptSha -cmatch '^[0-9a-f]{64}$') 'H_GATE_ROLE_INVALID'; $expect=Join-Path $P.Run "role-$Role-gate.json" }
  'native-terminal' { HNeed (!$Role -and $AttemptSha -cmatch '^[0-9a-f]{64}$') 'H_GATE_NATIVE_INVALID'; $expect=Join-Path $P.Run 'native-terminal-gate.json' }
  default {throw 'H_GATE_PURPOSE_INVALID'}
 }
 HNeed ((HSafePath $ForgeGate $true) -ieq $expect) 'H_GATE_PATH_MISMATCH'
 # Exact sorted compact Python machine.write_new JSON plus LF. Avoid duplicate/extra JSON keys.
 $roleValue=$null; if($Role){$roleValue=$Role}; $attemptValue=$null; if($AttemptSha){$attemptValue=$AttemptSha}
 $expected=([ordered]@{attemptSha256=$attemptValue;case='natural-twin-three';gateToken=$GateToken;manifestSha256=$P.ManifestSha;protocol='forge-reviewed-gated-winps-v1';purpose=$Purpose;repoSha=$P.RepoSha;role=$roleValue}|ConvertTo-Json -Compress)+"`n"
 $deadline=[Diagnostics.Stopwatch]::StartNew(); $matched=$false
 while($deadline.ElapsedMilliseconds -lt 6000) {
  if([IO.File]::Exists($expect)) {
   $text=$null
   try {$text=[string](HRead $expect 4096 $true)} catch [IO.IOException] {Start-Sleep -Milliseconds 30;continue}
   if($text -ceq $expected){$matched=$true;break}
   # Partial write may briefly exist; never accept an arbitrary or extra key.
   HNeed ($text.Length -lt $expected.Length -and $expected.StartsWith($text,[StringComparison]::Ordinal)) 'H_GATE_CONTENT_MISMATCH'
  }
  Start-Sleep -Milliseconds 30
 }
 HNeed $matched 'H_GATE_NOT_PUBLISHED'
}
function HPristine($P) {
 foreach($path in @((Join-Path $P.Fixture 'forge-lab-attempt.json'),$P.Run,$P.Barrier)){
  $null=HSafePath $path $true
  HNeed ($null -eq (Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue)) 'H_ATTEMPT_OR_NATIVE_CLAIM_EXISTS'
 }
}
function HRoleTargets($Targets) {
 $positions=@(57957,57973,58123);$roles=@('a','b','c')
 HNeed (@($Targets).Count -eq 3) 'H_ROLE_TARGETS_MISMATCH'
 for($i=0;$i -lt 3;$i++){
  HNeed (@($Targets[$i].PSObject.Properties).Count -eq 4 -and $Targets[$i].role -ceq $roles[$i] -and $Targets[$i].documentId -eq 20066 -and $Targets[$i].ownerId -eq 10016 -and $Targets[$i].positionId -eq $positions[$i]) 'H_ROLE_TARGETS_MISMATCH'
 }
}
function HAttempt($P) {
 $path=Join-Path $P.Fixture 'forge-lab-attempt.json'; $sha=HCurrentDigest $path
 $a=HJson $path; $projection=HJson (Join-Path $P.Run 'run-attempt.json')
 HNeed ($a.case -ceq 'natural-twin-three' -and $a.repoSha -ceq $P.RepoSha -and $a.manifestSha256 -ceq $P.ManifestSha -and $a.preflightResultSha256 -ceq $P.PreflightSha -and $a.approvedTargetSha256 -ceq $P.ApprovedSha -and ($a.identityGuidDeploymentEpoch -join '|') -ceq ($P.Guid+'|'+$P.Deployment+'|'+$P.Epoch) -and ($a.roles -join ',') -ceq 'a,b,c' -and $a.runDirectoryName -ceq [IO.Path]::GetFileName($P.Run) -and $a.once -eq $true -and $a.synthetic -eq $false) 'H_OUTER_ATTEMPT_MISMATCH'
 HNeed ($projection.OuterAttemptSha256 -ceq $sha -and $projection.ManifestSha256 -ceq $P.ManifestSha -and $projection.RepoSha -ceq $P.RepoSha -and $projection.DatabaseGuid -ceq $P.Guid -and $projection.DeploymentId -ceq $P.Deployment -and $projection.Epoch -ceq $P.Epoch -and $projection.PreflightSha256 -ceq $P.PreflightSha -and $projection.Case -ceq 'natural-twin-three' -and ($projection.Roles -join ',') -ceq 'a,b,c') 'H_RUN_ATTEMPT_MISMATCH'
 HRoleTargets $a.roleTargets; HRoleTargets $projection.RoleTargets
 HNeed ($a.nativeJ0Sha256 -ceq $P.J0LogSha -and $a.liveNativeJ0Sha256 -ceq $P.J0LogSha -and
         (HCurrentDigest (Join-Path $P.Fixture 'h-live-j0-proof.log')) -ceq $a.liveNativeJ0Sha256 -and
         $a.nativeOracleSha256 -ceq $P.J0SqlSha -and $a.terminalOracleSha256 -ceq $P.TerminalTemplateSha -and
         $a.exactWrapperSha256 -ceq (HCurrentDigest (Join-Path $P.Fixture 'h-role.ps1')) -and
         $a.recipePinSha256 -cmatch '^[0-9a-f]{64}$' -and $a.reviewedApprovalSha256 -cmatch '^[0-9a-f]{64}$') 'H_ATTEMPT_NATIVE_OR_WRAPPER_PROOF_MISMATCH'
 HNeed (@($a.harmlessRoleProofs.PSObject.Properties).Count -eq 3 -and $a.harmlessRoleProofs.a -cmatch '^[0-9a-f]{64}$' -and $a.harmlessRoleProofs.b -cmatch '^[0-9a-f]{64}$' -and $a.harmlessRoleProofs.c -cmatch '^[0-9a-f]{64}$' -and @($a.harmlessRoleProofs.a,$a.harmlessRoleProofs.b,$a.harmlessRoleProofs.c|Sort-Object -Unique).Count -eq 3) 'H_HARMLESS_ROLE_PROOFS_MISMATCH'
 HNeed ((HCurrentDigest $path) -ceq $sha) 'H_OUTER_ATTEMPT_CHANGED_WHILE_READING'
 return $sha
}
function HLocalTarget($P) {
 $m=HJson $P.Approved
 HNeed ($m.Database -ceq $P.Database -and $m.DatabaseGuid -ieq $P.Guid -and $m.Server -ceq $env:COMPUTERNAME -and ![string]::IsNullOrWhiteSpace($m.ConnectionString)) 'H_APPROVED_LOCAL_TARGET_MISMATCH'
 $builder=[Data.SqlClient.SqlConnectionStringBuilder]::new($m.ConnectionString)
 HNeed ($builder.DataSource -ceq 'localhost' -and $builder.InitialCatalog -ceq $P.Database -and $builder.IntegratedSecurity -and !$builder.UserID -and !$builder.Password) 'H_LOCAL_INTEGRATED_CONNECTION_REQUIRED'
 return [string]$m.ConnectionString
}
function HSqlRead($P,[string]$Oracle) {
 # Private fixed driver call only. No caller executable, connection string, query,
 # target, SQLCMD variable or arbitrary path. H.sql contains the actual native identity guard.
 HNeed ($Oracle -ieq $P.J0Sql -or $Oracle -ieq (Join-Path $P.Run 'native-twin-terminal-j6-proof.bound.sql')) 'H_ORACLE_PATH_REFUSED'
 $null=HLocalTarget $P
 . $P.Clear
 HNeed (@([Environment]::GetEnvironmentVariables('Process').Keys|Where-Object{[string]$_ -like 'GMC_*'}).Count -eq 0) 'H_PROCESS_ENV_NOT_CLEARED'
 foreach($k in @([Environment]::GetEnvironmentVariables('Process').Keys|Where-Object{[string]$_ -match '^(SQLCMD|OSQL)' })){[Environment]::SetEnvironmentVariable([string]$k,$null,'Process')}
 $oracleLock=[IO.File]::Open((HSafePath $Oracle),[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
 try { $lines=@(& $P.Sqlcmd -X1 -S 'localhost' -E -C -b -r1 -l5 -t120 -d $P.Database -W -h -1 -s '|' -i $Oracle 2>$null); $rc=$LASTEXITCODE } finally {$oracleLock.Dispose()}
 HNeed ($rc -eq 0 -and $lines.Count -gt 0 -and $lines.Count -lt 300) 'H_NATIVE_READONLY_PROOF_FAILED'
 HNeed (@($lines|Where-Object{$_ -notmatch '^[\x20-\x7e]*$'}).Count -eq 0) 'H_NATIVE_PROOF_NONASCII'
 return ,$lines
}
