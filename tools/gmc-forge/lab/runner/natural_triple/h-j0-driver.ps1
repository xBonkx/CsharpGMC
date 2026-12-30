# Fixed fresh-H independent prelaunch J0; pending reviewed common SHA.
param([Parameter(Mandatory=$true)][string]$ForgeGate,[Parameter(Mandatory=$true)][string]$GateToken)
$ErrorActionPreference='Stop'
try {
 $pin='__H_REVIEWED_COMMON_SHA__'; if($pin -cnotmatch '^[0-9a-f]{64}$'){throw 'H_COMMON_PIN_REVIEW_REQUIRED'}
 $common=Join-Path $PSScriptRoot 'h-driver-common.ps1'; $part=$common
 while($part){$item=Get-Item -LiteralPath $part -Force;if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'H_COMMON_REPARSE_REFUSED'};$parent=[IO.Path]::GetDirectoryName($part);if(!$parent -or $parent -eq $part){break};$part=$parent}
 $s=[IO.File]::Open($common,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read);$bootstrapDigest=[Security.Cryptography.SHA256]::Create()
 try {if($s.Length -gt 65536 -or [BitConverter]::ToString($bootstrapDigest.ComputeHash($s)).Replace('-','').ToLowerInvariant() -cne $pin){throw 'H_COMMON_PIN_CHANGED'}; . $common} finally {$bootstrapDigest.Dispose();$s.Dispose()}
 $p=HContext;HPristine $p;HVerifyGate $p 'native-j0' '' $ForgeGate $GateToken '';HPristine $p
 $artifact=HSafePath (Join-Path $p.Fixture 'h-live-j0-proof.log') $true
 HNeed (!(Test-Path -LiteralPath $artifact)) 'H_LIVE_J0_ALREADY_EXISTS'
 $null=HFile $p.J0Sql $p.J0SqlSha
 $lines=HSqlRead $p $p.J0Sql
 $text=($lines -join "`r`n")+"`r`n";HPristine $p;HNew $artifact $text
 $marker='FORGE_NATURAL_TWIN_TRIPLE_INSTALLED_J0_PASS|1248|3|39|0|1|1'
 HNeed (@($lines|Where-Object{$_ -ceq $marker}).Count -eq 1) 'H_ACTUAL_J0_MARKER_MISSING'
 $original=@($lines|Where-Object{$_ -cmatch '^[a-zA-Z0-9_]+\|[0-9]+\|[0-9A-Fa-f]{64}$'})
 HNeed ($original.Count -eq 39 -and @($original|ForEach-Object{($_ -split '\|')[0]}|Sort-Object -Unique).Count -eq 39) 'H_ORIGINAL39_SHAPE_MISMATCH'
 HNeed ((HHashText (($original -join "`r`n")+"`r`n")) -ceq $p.Original39Sha) 'H_ORIGINAL39_DIGEST_MISMATCH'
 # Exact whole canonical proof equals independently reviewed initial J0 log.
 HNeed ((HHashText $text) -ceq $p.J0LogSha) 'H_ACTUAL_J0_CANONICAL_LOG_MISMATCH'
 HPristine $p
 $proof=HCurrentDigest $artifact;HNeed ($proof -ceq $p.J0LogSha) 'H_LIVE_J0_ARTIFACT_CHANGED'
 $observed=[IO.File]::GetLastWriteTimeUtc($artifact).ToString('yyyy-MM-ddTHH:mm:ssZ',[Globalization.CultureInfo]::InvariantCulture)
 [Console]::WriteLine(([ordered]@{oracleSha256=$p.J0SqlSha;identity=@($p.Guid,$p.Deployment,$p.Epoch);verifiedIdentity=$true;readOnly=$true;journalCount=0;proofSha256=$proof;gateVerified=$true;runtimeReady=$true;originalNativeSha256=$p.Original39Sha;observedAtUtc=$observed}|ConvertTo-Json -Compress))
 exit 0
} catch {$reason=$_.Exception.Message;if($reason -cnotmatch '^H_[A-Z0-9_]{1,80}$'){$reason='H_NATIVE_J0_DRIVER_REFUSED'};[Console]::WriteLine($reason);exit 1}
