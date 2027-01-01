$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Launch-S01ManagedWarm.ps1')
$passed=0
function Check([bool]$Condition,[string]$Name) {
    if (-not $Condition) { throw "FAIL: $Name" }
    $script:passed++
    Write-Output "PASS: $Name"
}
function MustHold([scriptblock]$Action,[string]$Name) {
    $caught=$false
    try { & $Action | Out-Null } catch { $caught=$true }
    Check $caught $Name
}
function Parse-TestJson([string]$Text) {
    $stream=[IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($Text))
    try { return (Read-ManagedJson $stream 65536) } finally { $stream.Dispose() }
}
Check (Test-ManagedEndpoint 'tcp:localhost,1433' 'WIN-PJILKU9M5U1') 'owner server localhost'
Check (-not (Test-ManagedEndpoint 'tcp:localhost,1433' 'OTHER-PC')) 'second PC localhost refused'
Check (Test-ManagedEndpoint 'tcp:192.168.101.13,1433' 'OTHER-PC') 'second PC explicit LAN endpoint'
Check (Test-ManagedEndpoint 'WIN-PJILKU9M5U1,1433' 'OTHER-PC') 'second PC exact server name'
Check (-not (Test-ManagedEndpoint 'tcp:192.168.101.14,1433' 'OTHER-PC')) 'different server refused'
Check (-not (Test-ManagedEndpoint '(localdb)\GmcSqlConcur_test' 'WIN-PJILKU9M5U1')) 'LocalDB refused'
$profileJson=([ordered]@{ConnectionString='SYNTHETIC NEVER CONNECT';Deployment=('d'*32);Epoch=('e'*32);ContractVersion=1}|ConvertTo-Json -Compress)
$profile=Read-ManagedProfile (Parse-TestJson $profileJson)
Check ($profile.Deployment -ceq ('d'*32) -and $profile.Epoch -ceq ('e'*32) -and $profile.ContractVersion -eq 1) 'exact stock v1 profile parsed'
# Actual legacy Home profile shape: historical WindowsIdentity is metadata only.
$legacyJson=([ordered]@{WindowsIdentity='OLD-PC\HistoricalAccount';Deployment=('d'*32);Epoch=('e'*32)
    ConnectionString='SYNTHETIC NEVER CONNECT'}|ConvertTo-Json -Compress)
$legacy=Read-ManagedProfile (Parse-TestJson $legacyJson)
Check ($legacy.ContractVersion -eq 1 -and $legacy.Deployment -ceq $profile.Deployment -and
    $legacy.Epoch -ceq $profile.Epoch -and $legacy.ConnectionString -ceq $profile.ConnectionString -and
    -not $legacy.PSObject.Properties['WindowsIdentity']) 'legacy historical identity not authority'
MustHold {Read-ManagedProfile (Parse-TestJson ($legacyJson.Replace('"WindowsIdentity":"OLD-PC\\HistoricalAccount"','"WindowsIdentity":1')))} 'legacy identity must be string'
MustHold {Read-ManagedProfile (Parse-TestJson ($legacyJson.Replace('"WindowsIdentity":"OLD-PC\\HistoricalAccount"','"WindowsIdentity":""')))} 'empty legacy identity refused'
MustHold {Read-ManagedProfile (Parse-TestJson ($legacyJson.Replace('"WindowsIdentity":"OLD-PC\\HistoricalAccount"','"WindowsIdentity":"A","WindowsIdentity":"B"')))} 'duplicate legacy identity refused'
MustHold {Read-ManagedProfile (Parse-TestJson ($profileJson.Replace('"ContractVersion":1','"ContractVersion":2')))} 'unreviewed runtime v2 refused'
MustHold {Read-ManagedProfile (Parse-TestJson ($profileJson.Replace('"ContractVersion":1','"ContractVersion":1,"ContractVersion":1')))} 'duplicate JSON property refused'
MustHold {Read-ManagedProfile (Parse-TestJson ($profileJson.Replace('"ContractVersion":1','"ContractVersion":1,"Unknown":1')))} 'unknown JSON property refused'
MustHold {Read-ManagedProfile (Parse-TestJson ($profileJson.Replace(('d'*32),('0'*32))))} 'empty deployment refused'
$builder=[pscustomobject]@{InitialCatalog=$script:ManagedCatalog;DataSource='tcp:192.168.101.13,1433'
    IntegratedSecurity=$true;UserID='';Password='';Encrypt='Mandatory';TrustServerCertificate=$false
    MultipleActiveResultSets=$false;UserInstance=$false;AttachDBFilename='';FailoverPartner=''
    PersistSecurityInfo=$false;ApplicationIntent='ReadWrite'}
Assert-ManagedConnection $builder 'OTHER-PC'
Check $true 'approved remote password-free TLS target'
# Microsoft.Data.SqlClient is a DbConnectionStringBuilder dictionary in PowerShell.
# Use canonical spaced SQL keywords; never change the child runtime profile.
$guardKeywords=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
Set-ManagedGuardTransport $guardKeywords
Check ($guardKeywords.Count -eq 3 -and $guardKeywords['Pooling'] -eq $false -and
    $guardKeywords['Connect Retry Count'] -eq 0 -and $guardKeywords['Connect Timeout'] -eq 10 -and
    -not $guardKeywords.ContainsKey('ConnectTimeout')) 'canonical independent guard transport keywords'
$builder.InitialCatalog='another-db'
MustHold {Assert-ManagedConnection $builder 'OTHER-PC'} 'all other catalogs refused'
$builder.InitialCatalog=$script:ManagedCatalog; $builder.TrustServerCertificate=$true
MustHold {Assert-ManagedConnection $builder 'OTHER-PC'} 'certificate trust downgrade refused'
$builder.TrustServerCertificate=$false; $builder.Password='synthetic'
MustHold {Assert-ManagedConnection $builder 'OTHER-PC'} 'password refused'
$builder.Password='';$builder.IntegratedSecurity=$false
MustHold {Assert-ManagedConnection $builder 'OTHER-PC'} 'non-Windows login refused'
$builder.IntegratedSecurity=$true;$builder.DataSource='tcp:localhost,1433'
MustHold {Assert-ManagedConnection $builder 'OTHER-PC'} 'wrong machine local profile refused'
$builder.DataSource='tcp:192.168.101.13,1433';$builder.Encrypt='False'
MustHold {Assert-ManagedConnection $builder 'OTHER-PC'} 'unencrypted profile refused'

$payload=[ordered]@{SchemaVersion=1;RepoSha=('a'*40);BuildSourceSha=('b'*40)
    ProfileSha256=('C'*64);Files=@($script:ManagedRequiredFiles|ForEach-Object{@{Path=$_;Sha256=('D'*64)}})}
function Read-TestManifest { return Read-ManagedManifest (Parse-TestJson ($payload|ConvertTo-Json -Depth 5 -Compress)) }
$manifest=Read-TestManifest
Check ($manifest.Files.Count -eq $script:ManagedRequiredFiles.Count -and $manifest.RepoSha -ceq ('a'*40)) 'exact manifest closure fields'
$original=$payload.Files
$payload.Files=@($original)+@(@{Path='../foreign.exe';Sha256=('D'*64)})
MustHold {Read-TestManifest} 'manifest traversal refused'
$payload.Files=@($original)+@(@{Path='gmc-smeta-next.exe';Sha256=('D'*64)})
MustHold {Read-TestManifest} 'case-insensitive duplicate artifact refused'
$payload.Files=@($original|Select-Object -Skip 1)
MustHold {Read-TestManifest} 'required artifact absent refused'
$payload.Files=$original
$payload.RepoSha='main'
MustHold {Read-TestManifest} 'moving branch instead of exact SHA refused'
$payload.RepoSha=('a'*40);$payload.ProfileSha256='C'
MustHold {Read-TestManifest} 'unbound profile refused'
$payload.ProfileSha256=('C'*64)
# Runtime path decisions must use the exact approved closure and actual Windows RID.
$assetRoot='C:\synthetic\release'
$paths=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($rel in @('runtimes/win/lib/net9.0/Microsoft.Data.SqlClient.dll','runtimes/win-x64/native/Microsoft.Data.SqlClient.SNI.dll',
    'runtimes/win-x86/native/Microsoft.Data.SqlClient.SNI.dll','runtimes/unix/lib/net9.0/Microsoft.Data.SqlClient.dll',
    'Microsoft.Data.SqlClient.dll','GmcSmeta.Core.dll')) {$paths.Add($rel,('A'*64))}
$assetManifest=[pscustomobject]@{Files=$paths}
$winClient=Join-Path $assetRoot 'runtimes/win/lib/net9.0/Microsoft.Data.SqlClient.dll'
$coreAsset=Join-Path $assetRoot 'GmcSmeta.Core.dll'
$winSni=Join-Path $assetRoot 'runtimes/win-x64/native/Microsoft.Data.SqlClient.SNI.dll'
Assert-ManagedDriverAssets $assetRoot $assetManifest $winClient $coreAsset $winSni 'X64'
Check $true 'exact Windows implementation and x64 native SNI in pinned closure'
MustHold {Assert-ManagedDriverAssets $assetRoot $assetManifest (Join-Path $assetRoot 'Microsoft.Data.SqlClient.dll') $coreAsset $winSni 'X64'} 'generic SqlClient facade refused'
MustHold {Assert-ManagedDriverAssets $assetRoot $assetManifest (Join-Path $assetRoot 'runtimes/unix/lib/net9.0/Microsoft.Data.SqlClient.dll') $coreAsset $winSni 'X64'} 'Unix provider refused on Windows'
MustHold {Assert-ManagedDriverAssets $assetRoot $assetManifest $winClient $coreAsset (Join-Path $assetRoot 'runtimes/win-x86/native/Microsoft.Data.SqlClient.SNI.dll') 'X64'} 'wrong RID SNI refused'
MustHold {Assert-ManagedDriverAssets $assetRoot $assetManifest 'C:\foreign\Microsoft.Data.SqlClient.dll' $coreAsset $winSni 'X64'} 'provider outside full artifact closure refused'
$paths.Remove('runtimes/win-x64/native/Microsoft.Data.SqlClient.SNI.dll')|Out-Null
MustHold {Assert-ManagedDriverAssets $assetRoot $assetManifest $winClient $coreAsset $winSni 'X64'} 'unpinned native asset refused'
$parameterAsset=Join-Path $assetRoot 'Microsoft.SqlServer.Server.dll'
MustHold {Get-ManagedResolvedRelative $assetRoot $assetManifest $parameterAsset} 'unpinned SqlClient parameter dependency refused'
$paths.Add('Microsoft.SqlServer.Server.dll',('A'*64))
Check ((Get-ManagedResolvedRelative $assetRoot $assetManifest $parameterAsset) -ceq 'Microsoft.SqlServer.Server.dll') 'exact parameter dependency in full artifact pin'
$proof=[pscustomobject]@{ServerExact=$true;CatalogExact=$true;DatabaseId=193;DatabaseGuid=$script:ManagedDatabaseGuid
    DeploymentExact=$true;EpochExact=$true;ContractVersionExact=$true;GuardExact=$true;ServerSessionVisibility=$true
    Journal=293;CT=293;TrackingBegin=0;JournalObject=123;MissingPermissions=0;OwnSessions=0;PeerSessions=0;OtherSessions=0;RepairPathAvailable=$false}
Assert-ManagedNativeProof $proof 0
Check $true 'nonzero journal baseline admitted'
$proof.DatabaseGuid=[Guid]::NewGuid()
MustHold {Assert-ManagedNativeProof $proof 0} 'native different GUID refused'
$proof.DatabaseGuid=$script:ManagedDatabaseGuid;$proof.DatabaseId=194
MustHold {Assert-ManagedNativeProof $proof 0} 'native different DB ID refused'
$proof.DatabaseId=193;$proof.MissingPermissions=1
MustHold {Assert-ManagedNativeProof $proof 0} 'missing permission HOLD instead of repair'
$proof.MissingPermissions=0;$proof.OtherSessions=1
MustHold {Assert-ManagedNativeProof $proof 0} 'unknown other SQL session refused'
$proof.OtherSessions=0
MustHold {Assert-ManagedNativeProof $proof 123} 'post-launch own SQL session required'
$proof.OwnSessions=1;Assert-ManagedNativeProof $proof 123
Check $true 'exact own post-launch session admitted'
$before=$proof.PSObject.Copy()
Assert-ManagedUnchanged $before $proof
Check $true 'unchanged native journal/tracking baseline admitted'
$proof.CT++
MustHold {Assert-ManagedUnchanged $before $proof} 'post-launch CT drift refused'
$proof.CT--;$proof.Journal++
MustHold {Assert-ManagedUnchanged $before $proof} 'post-launch journal drift refused'
$proof.Journal--;$proof.RepairPathAvailable=$true
MustHold {Assert-ManagedUnchanged $before $proof} 'permission repair availability drift refused'
$proof.RepairPathAvailable=$false
# Pair opt-in is a complete independently pinned schema, never an extra flag on v1.
$payload['Peer']=[ordered]@{Pid=123;Host='WIN-PJILKU9M5U1';StartUtcTicks=638000000000000000
    ExecutableSha256=('D'*64);ProfileSha256=('C'*64);Journal=293;CT=293;TrackingBegin=0;JournalObject=123}
$payload['PairRunId']=('a'*32);$payload['PairTraceDirectory']='C:\synthetic\pair-trace'
MustHold {Read-TestManifest} 'schema1 cannot silently opt into a peer'
$payload.SchemaVersion=2
$pairManifest=Read-TestManifest
Check ($pairManifest.Peer.Pid -eq 123 -and $pairManifest.PairRunId -ceq ('a'*32)) 'reviewed explicit peer manifest parsed'
$payload.Peer.Pid=0
MustHold {Read-TestManifest} 'empty peer PID refused'
$payload.Peer.Pid=123;$payload.Peer.ExecutableSha256=('E'*64)
MustHold {Read-TestManifest} 'other peer executable hash refused'
$payload.Peer.ExecutableSha256=('D'*64);$payload.Peer.ProfileSha256=('E'*64)
MustHold {Read-TestManifest} 'other peer profile hash refused'
$payload.Peer.ProfileSha256=('C'*64);$payload.Peer.CT=-1
MustHold {Read-TestManifest} 'invalid peer checkpoint refused'
$payload.Peer.CT=293;$payload.PairRunId=('0'*32)
MustHold {Read-TestManifest} 'empty one-shot run id refused'
$payload.PairRunId=('a'*32);$payload.PairTraceDirectory='relative\trace'
MustHold {Read-TestManifest} 'unbound pair trace refused'
$payload.PairTraceDirectory='C:\synthetic\pair-trace'
$pairManifest=Read-TestManifest
$payload.SchemaVersion=1;$payload.Remove('Peer');$payload.Remove('PairRunId');$payload.Remove('PairTraceDirectory')

$exe='C:\Existing Warm\GMC-Smeta-Next.exe'
$witness=[pscustomobject]@{Pid=123;StartUtcTicks=638000000000000000;ExecutablePath=$exe;WindowReady=$true
    CommandLine=('"'+$exe+'" --s01-runtime '+$profile.Deployment+' '+$profile.Epoch)}
Assert-ManagedPeerWitness $pairManifest.Peer $witness $exe $profile 'WIN-PJILKU9M5U1'
Check $true 'exact local peer process start/path/stock argv'
MustHold {Assert-ManagedPeerWitness $pairManifest.Peer $witness $exe $profile 'OTHER-PC'} 'remote peer cannot use local proof'
$witness.StartUtcTicks++
MustHold {Assert-ManagedPeerWitness $pairManifest.Peer $witness $exe $profile 'WIN-PJILKU9M5U1'} 'PID reuse refused'
$witness.StartUtcTicks--;$witness.CommandLine+=' --legacy'
MustHold {Assert-ManagedPeerWitness $pairManifest.Peer $witness $exe $profile 'WIN-PJILKU9M5U1'} 'additional runtime args refused'
$witness.CommandLine=('"'+$exe+'" --s01-runtime '+$profile.Deployment+' '+$profile.Epoch)
$witness.ExecutablePath='C:\foreign\GMC-Smeta-Next.exe'
MustHold {Assert-ManagedPeerWitness $pairManifest.Peer $witness $exe $profile 'WIN-PJILKU9M5U1'} 'different peer executable path refused'
$witness.ExecutablePath=$exe;$witness.WindowReady=$false
MustHold {Assert-ManagedPeerWitness $pairManifest.Peer $witness $exe $profile 'WIN-PJILKU9M5U1'} 'unready peer window refused'
$witness.WindowReady=$true
Assert-ManagedProcessSet @([pscustomobject]@{ProcessId=123}) @(123)
Check $true 'one precise existing local peer'
Assert-ManagedProcessSet @([pscustomobject]@{ProcessId=456},[pscustomobject]@{ProcessId=123}) @(123,456)
Check $true 'exact two local PIDs independent order'
MustHold {Assert-ManagedProcessSet @([pscustomobject]@{ProcessId=123},[pscustomobject]@{ProcessId=456},[pscustomobject]@{ProcessId=789}) @(123,456)} 'third local app refused'
MustHold {Assert-ManagedProcessSet @([pscustomobject]@{ProcessId=123},[pscustomobject]@{ProcessId=789}) @(123,456)} 'foreign substituted local process refused'
MustHold {Assert-ManagedProcessSet @([pscustomobject]@{ProcessId=123},[pscustomobject]@{ProcessId=123}) @(123,123)} 'duplicate PID pair refused'
$proof.OwnSessions=0;$proof.PeerSessions=1
Assert-ManagedNativeProof $proof 0 123
Assert-ManagedPeerCheckpoint $pairManifest.Peer $proof
Check $true 'native preflight only exact reviewed peer and baseline'
MustHold {Assert-ManagedNativeProof $proof 0} 'schema1 still refuses any native peer'
$proof.OwnSessions=1
Assert-ManagedNativeProof $proof 456 123
Check $true 'native postflight both precise PID sessions'
$proof.PeerSessions=0
MustHold {Assert-ManagedNativeProof $proof 456 123} 'native missing peer refused'
$proof.PeerSessions=1;$proof.OtherSessions=1
MustHold {Assert-ManagedNativeProof $proof 456 123} 'native third/foreign session refused'
$proof.OtherSessions=0
MustHold {Assert-ManagedNativeProof $proof 123 123} 'same native PID not two clients'
$proof.CT++
MustHold {Assert-ManagedPeerCheckpoint $pairManifest.Peer $proof} 'reviewed peer baseline drift refused'
$proof.CT--
$proof.PeerSessions=0

$root=Join-Path ([IO.Path]::GetTempPath()) ('GmcManagedWarmTest_'+[Guid]::NewGuid().ToString('N'))
$files=[Collections.Generic.List[IO.FileStream]]::new()
$dummyNames=@($script:ManagedRequiredFiles)+@('unexpected.tmp')
try {
    [void][IO.Directory]::CreateDirectory($root)
    foreach ($name in $script:ManagedRequiredFiles) {
        # Tiny text placeholders only, never product binaries/databases or launches.
        [IO.File]::WriteAllText((Join-Path $root $name),'synthetic placeholder')
    }
    $placeholderHash=(Get-FileHash -LiteralPath (Join-Path $root $script:ManagedRequiredFiles[0])).Hash
    $payload.Files=@($script:ManagedRequiredFiles|ForEach-Object{@{Path=$_;Sha256=$placeholderHash}})
    $manifest=Read-TestManifest
    Assert-ManagedArtifactFiles $root $manifest $files
    Check $true 'all exact artifact files hashed without copying'
    foreach ($handle in $files) {$handle.Dispose()};$files.Clear()
    # The marker is a tiny trace receipt, not a program copy. CreateNew and
    # nonempty trace refuse an actual pair attempt's reuse even after exit.
    $pairDir=Join-Path $root 'pair-trace-test'
    [void][IO.Directory]::CreateDirectory($pairDir)
    try {
        New-ManagedPairMarker $pairDir $pairManifest ('F'*64)
        $marker=Join-Path $pairDir 'managed-peer-one-shot.json'
        Check ([IO.File]::Exists($marker)) 'pair launch one-shot receipt retained'
        MustHold {New-ManagedPairMarker $pairDir $pairManifest ('F'*64)} 'pair trace cannot be reused'
    } finally {
        if ([IO.File]::Exists((Join-Path $pairDir 'managed-peer-one-shot.json'))) {
            Remove-Item -LiteralPath (Join-Path $pairDir 'managed-peer-one-shot.json')
        }
        if ([IO.Directory]::Exists($pairDir)) { Remove-Item -LiteralPath $pairDir }
    }
    [IO.File]::WriteAllText((Join-Path $root 'unexpected.tmp'),'unexpected')
    MustHold {Assert-ManagedArtifactFiles $root $manifest $files} 'extra artifact refused'
    Remove-Item -LiteralPath (Join-Path $root 'unexpected.tmp')
    [IO.File]::WriteAllText((Join-Path $root $script:ManagedRequiredFiles[0]),'changed')
    MustHold {Assert-ManagedArtifactFiles $root $manifest $files} 'stale artifact hash refused'
} finally {
    foreach ($handle in $files) {$handle.Dispose()}
    $absolute=[IO.Path]::GetFullPath($root);$temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
    if ($absolute.StartsWith($temp,[StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($absolute) -cmatch '^GmcManagedWarmTest_[0-9a-f]{32}$') {
        foreach ($name in $dummyNames) {
            $file=Join-Path $absolute $name
            if ([IO.File]::Exists($file)) { Remove-Item -LiteralPath $file }
        }
        if ([IO.Directory]::Exists($absolute)) { Remove-Item -LiteralPath $absolute }
    }
}
$old=$env:GMC_SMETA_DEMO
try {
    $env:GMC_SMETA_DEMO='synthetic inherited mode'
    $start=New-ManagedStartInfo 'C:\synthetic\GMC-Smeta-Next.exe' 'C:\synthetic' $profile 'C:\synthetic\trace'
    Check ($start.ArgumentList.Count -eq 3 -and $start.ArgumentList[0] -ceq '--s01-runtime' -and
        $start.ArgumentList[1] -ceq ('d'*32) -and $start.ArgumentList[2] -ceq ('e'*32)) 'exact ordinary runtime arguments only'
    Check (-not $start.Environment.ContainsKey('GMC_SMETA_DEMO') -and
        $start.Environment['GMC_SMETA_SQL_CONNECTION'] -ceq $profile.ConnectionString -and
        $env:GMC_SMETA_DEMO -ceq 'synthetic inherited mode') 'child-only binding with legacy/demo removed'
} finally {$env:GMC_SMETA_DEMO=$old}
$launch=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Launch-S01Application.ps1') -Raw
Check ($launch.IndexOf("ParameterSetName -eq 'ManagedWarm'") -ge 0 -and
    $launch.IndexOf("ParameterSetName -eq 'ManagedWarm'") -lt $launch.IndexOf("Get-S01Current")) 'managed mode before stock publication path'
$hostExe=(Get-Process -Id $PID).Path
$wrapper=Join-Path $PSScriptRoot 'Launch-S01Application.ps1'
$hold=& $hostExe -NoProfile -File $wrapper -ManagedWarm -ManagedManifestPath 'C:\invalid-never-used\manifest.json' -ManagedManifestSha256 'invalid' -ManagedProfilePath 'C:\invalid-never-used\runtime-launch.json' -ManagedTraceDirectory 'C:\invalid-never-used\trace'
$exitCode=$LASTEXITCODE
Check ($exitCode -eq 1 -and ($hold|Out-String) -match 'REVIEWED_MANIFEST_SHA_REQUIRED') 'actual wrapper HOLD before path, profile, SQL or process'
Write-Output "MANAGED_WARM_OFFLINE_PASS=$passed; PRODUCT_SQL=0; PRODUCT_PROCESS=0"
