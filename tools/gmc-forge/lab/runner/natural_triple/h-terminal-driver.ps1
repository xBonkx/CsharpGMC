# Fixed fresh-H independent J6 postflight. No caller session, operation, SQL, target or path.
param([Parameter(Mandatory=$true)][string]$ForgeGate,[Parameter(Mandatory=$true)][string]$GateToken)
$ErrorActionPreference='Stop'
try {
 $pin='__H_REVIEWED_COMMON_SHA__'; if($pin -cnotmatch '^[0-9a-f]{64}$'){throw 'H_COMMON_PIN_REVIEW_REQUIRED'}
 $common=Join-Path $PSScriptRoot 'h-driver-common.ps1'; $part=$common
 while($part){$item=Get-Item -LiteralPath $part -Force;if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'H_COMMON_REPARSE_REFUSED'};$parent=[IO.Path]::GetDirectoryName($part);if(!$parent -or $parent -eq $part){break};$part=$parent}
 $s=[IO.File]::Open($common,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read);$bootstrapDigest=[Security.Cryptography.SHA256]::Create()
 try {if($s.Length -gt 65536 -or [BitConverter]::ToString($bootstrapDigest.ComputeHash($s)).Replace('-','').ToLowerInvariant() -cne $pin){throw 'H_COMMON_PIN_CHANGED'}; . $common} finally {$bootstrapDigest.Dispose();$s.Dispose()}
 $p=HContext;$attempt=HAttempt $p;HVerifyGate $p 'native-terminal' '' $ForgeGate $GateToken $attempt
 HNeed ((HAttempt $p) -ceq $attempt) 'H_TERMINAL_ATTEMPT_CHANGED'
 $barrier=HSafePath $p.Barrier;HNeed ([IO.Directory]::Exists($barrier)) 'H_NATIVE_BARRIER_MISSING'
 $processFile=HSafePath (Join-Path $p.Run 'process-results.json');$processSha=HCurrentDigest $processFile;$results=HJson $processFile
 HNeed ($results.status -ceq 'PROCESS_EXITS_AND_MARKERS_MATCHED_NOT_ACCEPTED' -and $results.attemptSha256 -ceq $attempt -and $results.repoSha -ceq $p.RepoSha -and $results.case -ceq 'natural-twin-three' -and @($results.roles).Count -eq 3) 'H_ROLE_PROCESS_RESULTS_MISMATCH'
 $roles=@();$sessions=@();$operations=@();$appPids=@();$markerFiles=@();$logFacts=@();$receipts=[ordered]@{};$template=HRead (HFile $p.Template $p.TerminalTemplateSha)
 # The fixed terminal SQL compares native rows to this exact literal original39
 # image; independently bind that image to the reviewed fresh J0 prefix digest.
 $image=[regex]::Matches($template,'(?s)INSERT @original39 VALUES(.*?);')
 HNeed ($image.Count -eq 1) 'H_TERMINAL_ORIGINAL39_LITERAL_MISSING'
 $nativeRows=@([regex]::Matches($image[0].Groups[1].Value,"\(N'([A-Za-z0-9_]+)',([0-9]+),'([0-9A-Fa-f]{64})'\)")|ForEach-Object{$_.Groups[1].Value+'|'+$_.Groups[2].Value+'|'+$_.Groups[3].Value})
 HNeed ($nativeRows.Count -eq 39 -and (HHashText (($nativeRows -join "`r`n")+"`r`n")) -ceq $p.Original39Sha) 'H_TERMINAL_ORIGINAL39_LITERAL_DIGEST_MISMATCH'

 foreach($role in @('a','b','c')) {
  $rows=@($results.roles|Where-Object{$_.role -ceq $role});HNeed ($rows.Count -eq 1) 'H_ROLE_PROCESS_RESULT_NONUNIQUE';$row=$rows[0]
  HNeed ($row.exitCode -eq 0 -and $row.log -ceq "role-$role.log" -and $row.session -cmatch '^[0-9a-f]{32}$' -and $row.session -ne ('0'*32) -and $row.logSha256 -cmatch '^[0-9a-f]{64}$') 'H_ROLE_PROCESS_EXIT_OR_SESSION_REFUSED'
  $session=[string]$row.session;HNeed ($sessions -cnotcontains $session) 'H_ROLE_SESSIONS_NOT_DISTINCT';$sessions+= $session
  $log=HFile (Join-Path $p.Run $row.log) $row.logSha256;$logFacts+=,[ordered]@{file=$log;sha256=$row.logSha256}
  $lines=(HRead $log 16777216) -split '\r?\n'
  $roleMarker="FORGE_NATURAL_TWIN_TRIPLE role=$role exact_native_roots=True original_owner=True own2_each=True J6=True independent_full_native_postflight_required=True"
  $passMarker="PASS WPF_TRIPLE role=$role session=$session three_sessions=True peer_commits_before_A_ACK=True local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=6"
  HNeed (@($lines|Where-Object{$_ -clike 'FORGE_NATURAL_TWIN_TRIPLE *'}).Count -eq 1 -and @($lines|Where-Object{$_ -ceq $roleMarker}).Count -eq 1 -and @($lines|Where-Object{$_ -clike 'PASS WPF_TRIPLE *'}).Count -eq 1 -and @($lines|Where-Object{$_ -ceq $passMarker}).Count -eq 1) 'H_ROLE_TERMINAL_MARKERS_REFUSED'
  $marks=[ordered]@{};$digests=[ordered]@{}
  foreach($phase in @('claimed','ready','applied','inverse','restored')) {
   $file=HSafePath (Join-Path $barrier "$role-$phase");$sha=HCurrentDigest $file
   $marks[$phase]=HRead $file 128;$digests[$phase]=$sha
   HNeed ((HCurrentDigest $file) -ceq $sha) 'H_NATIVE_MARKER_CHANGED'
   $markerFiles+=,[ordered]@{file=$file;sha256=$sha}
  }
  $db=([Guid]$p.Guid).ToString('N');$claim=$marks.claimed
  HNeed ($claim -cmatch ('^'+$db+'\|([1-9][0-9]{0,9})\r\n\z')) 'H_NATIVE_CLAIM_MISMATCH';$pidText=$Matches[1];$actualPid=0
  HNeed ([int]::TryParse($pidText,[ref]$actualPid) -and $actualPid -gt 0 -and $appPids -notcontains $actualPid) 'H_NATIVE_PROCESS_PID_NOT_DISTINCT';$appPids+=$actualPid
  HNeed ($marks.ready -ceq ($session+'|'+$pidText+"|0`r`n")) 'H_NATIVE_READY_SESSION_MISMATCH'
  # The existing OwnedChild Job has completed. Refuse even a recycled PID rather than infer closure.
  HNeed ($null -eq (Get-Process -Id $actualPid -ErrorAction SilentlyContinue)) 'H_NATIVE_APP_PID_STILL_PRESENT'
  HNeed ($marks.applied -cmatch ('^'+$session+'\|([0-9a-f]{32})\r\n\z')) 'H_NATIVE_FORWARD_MARKER_MISMATCH';$forward=$Matches[1]
  HNeed ($marks.inverse -cmatch ('^'+$session+'\|([0-9a-f]{32})\r\n\z')) 'H_NATIVE_INVERSE_MARKER_MISMATCH';$inverse=$Matches[1]
  HNeed ($forward -ne ('0'*32) -and $inverse -ne ('0'*32) -and $forward -cne $inverse -and $operations -cnotcontains $forward -and $operations -cnotcontains $inverse -and $marks.restored -ceq $marks.applied) 'H_NATIVE_OPERATION_BINDING_MISMATCH'
  $operations+=@($forward,$inverse);$receipts[$session]=2
  $upper=$role.ToUpperInvariant()
  foreach($name in @('SESSION','FORWARD','INVERSE')) {
   $slot="__${upper}_${name}__"; $count=1; if($name -ceq 'SESSION'){$count=2;$v=$session}elseif($name -ceq 'FORWARD'){$v=$forward}else{$v=$inverse}
   HNeed ([regex]::Matches($template,[regex]::Escape($slot)).Count -eq $count) 'H_EXACT_TERMINAL_TEMPLATE_SLOT_MISMATCH'
   $template=$template.Replace($slot,[Guid]::ParseExact($v,'N').ToString('D'))
  }
  $roles+=,[ordered]@{Role=$role;ActualAppPid=$actualPid;Session=$session;ForwardOperation=$forward;InverseOperation=$inverse;LogSha256=$row.logSha256;MarkerHashes=$digests}
 }
 HNeed ($sessions.Count -eq 3 -and $operations.Count -eq 6 -and $template -notmatch '__[ABC]_(SESSION|FORWARD|INVERSE)__') 'H_INCOMPLETE_TERMINAL_BINDING'
 $bound=HSafePath (Join-Path $p.Run 'native-twin-terminal-j6-proof.bound.sql') $true
 $artifact=HSafePath (Join-Path $p.Run 'native-terminal-proof.log') $true
 $binding=HSafePath (Join-Path $p.Run 'terminal-j6-marker-binding.json') $true
 HNeed (!(Test-Path -LiteralPath $bound) -and !(Test-Path -LiteralPath $artifact) -and !(Test-Path -LiteralPath $binding)) 'H_TERMINAL_ARTIFACT_ALREADY_EXISTS'
 HNew $bound $template; $boundSha=HCurrentDigest $bound
 HNeed ($boundSha -ceq (HHashText $template) -and (HCurrentDigest $p.Template) -ceq $p.TerminalTemplateSha -and (HCurrentDigest $processFile) -ceq $processSha -and (HAttempt $p) -ceq $attempt) 'H_TERMINAL_INPUT_CHANGED'
 foreach($item in @($markerFiles)+@($logFacts)){HNeed ((HCurrentDigest $item.file) -ceq $item.sha256) 'H_MARKER_OR_LOG_CHANGED'}
 HNew $binding (([ordered]@{Status='ACTUAL_ROLE_MARKERS_BOUND_NOT_ACCEPTED';DatabaseGuid=$p.Guid;RepoSha=$p.RepoSha;AttemptSha256=$attempt;ProcessResultsSha256=$processSha;TemplateSha256=$p.TerminalTemplateSha;BoundSqlSha256=$boundSha;Roles=$roles;AllActualExit0=$true;TerminalAccepted=$false;BoundUtc=[DateTime]::UtcNow.ToString('o')}|ConvertTo-Json -Depth 8 -Compress)+"`n")
 $bindingSha=HCurrentDigest $binding
 # Only now call the independent fixed native read-only oracle with exactly six GUID slots bound.
 $lines=HSqlRead $p $bound
 HNew $artifact (($lines -join "`r`n")+"`r`n");$proof=HCurrentDigest $artifact
 HNeed (@($lines|Where-Object{$_ -ceq 'FORGE_NATURAL_TWIN_TRIPLE_TERMINAL_J6_PASS|1248|3|39|6|1|1'}).Count -eq 1 -and @($lines|Where-Object{$_ -ceq 'ORIGINAL39_COMPARE|39|0'}).Count -eq 1) 'H_ACTUAL_INDEPENDENT_J6_PROOF_MISSING'
 $audit=@($lines|Where-Object{$_ -clike 'AUDIT_J6_SCOPE_ORDER_VALUE_PASS|*'})
 $nativeReceipts=@($lines|Where-Object{$_ -clike 'TWIN_J6_RECEIPT|*'})
 HNeed ($audit.Count -eq 6 -and $nativeReceipts.Count -eq 6) 'H_NATIVE_J6_AUDIT_OR_RECEIPT_COUNT_MISMATCH'
 $auditIds=@();foreach($line in $audit){HNeed ($line -cmatch '^AUDIT_J6_SCOPE_ORDER_VALUE_PASS\|([ABC]_(FORWARD|INVERSE))\|([0-9]+)\|(57957|57973|58123)$') 'H_NATIVE_AUDIT_SHAPE_REFUSED';$id=$Matches[3];HNeed ($auditIds -cnotcontains $id -and [long]$id -gt 117193) 'H_NATIVE_AUDIT_ID_REFUSED';$auditIds+=$id}
 foreach($r in $roles){foreach($kind in @('forward','inverse')){
  $id=$r.ForwardOperation;if($kind -ceq 'inverse'){$id=$r.InverseOperation};$opD=[Guid]::ParseExact($id,'N').ToString('D');$sessD=[Guid]::ParseExact($r.Session,'N').ToString('D')
  $pattern='^TWIN_J6_RECEIPT\|'+$r.Role+'\|'+$kind+'\|'+$opD+'\|'+$sessD+'\|1\|1\|[1-9][0-9]*\|[1-9][0-9]*$'
  HNeed (@($nativeReceipts|Where-Object{$_ -imatch $pattern}).Count -eq 1) 'H_NATIVE_RECEIPT_SESSION_MISMATCH'
 }}
 HNeed ((HCurrentDigest $bound) -ceq $boundSha -and (HCurrentDigest $binding) -ceq $bindingSha -and (HCurrentDigest $p.Template) -ceq $p.TerminalTemplateSha -and (HCurrentDigest $processFile) -ceq $processSha -and (HAttempt $p) -ceq $attempt) 'H_TERMINAL_PROOF_BINDING_CHANGED'
 foreach($item in @($markerFiles)+@($logFacts)){HNeed ((HCurrentDigest $item.file) -ceq $item.sha256) 'H_MARKER_OR_LOG_CHANGED'}
 HNeed ((HCurrentDigest $artifact) -ceq $proof) 'H_NATIVE_ARTIFACT_CHANGED'
 # Actual independent SQL proof and exact markers, not counts alone.
 [Console]::WriteLine(([ordered]@{oracleSha256=$p.TerminalTemplateSha;identity=@($p.Guid,$p.Deployment,$p.Epoch);verifiedIdentity=$true;readOnly=$true;journalCount=6;proofSha256=$proof;gateVerified=$true;receiptsBySession=$receipts;positionAuditRows=6;originalNativeRestored=$true;foreignOriginalEqual=$true;metaUnchanged=$true;retainedProcurementExact=$true;unknownCommit=$false}|ConvertTo-Json -Depth 5 -Compress))
 exit 0
} catch {$reason=$_.Exception.Message;if($reason -cnotmatch '^H_[A-Z0-9_]{1,80}$'){$reason='H_NATIVE_TERMINAL_DRIVER_REFUSED'};[Console]::WriteLine($reason);exit 1}
