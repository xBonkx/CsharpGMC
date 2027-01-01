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
$proof=[pscustomobject]@{ServerExact=$true;CatalogExact=$true;DatabaseId=193;DatabaseGuid=$script:ManagedDatabaseGuid
    DeploymentExact=$true;EpochExact=$true;ContractVersionExact=$true;GuardExact=$true;ServerSessionVisibility=$true
    Journal=293;CT=293;TrackingBegin=0;JournalObject=123;MissingPermissions=0;OwnSessions=0;OtherSessions=0;RepairPathAvailable=$false}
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
