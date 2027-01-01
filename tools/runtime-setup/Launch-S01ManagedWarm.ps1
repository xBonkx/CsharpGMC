[CmdletBinding()]
param(
    [string]$ManifestPath,
    [string]$ManifestSha256,
    [string]$ProfilePath,
    [string]$TraceDirectory
)

# Opt-in qualification of an already built ordinary runtime. There is deliberately
# no restore, build, install, update, profile export, permission grant or retry here.
# Run from PowerShell 7 with .NET 10+; dot-sourcing exposes pure guards to offline tests.
# The coordinator supplies a reviewed local JSON: SchemaVersion=1, RepoSha and
# BuildSourceSha (40 lowercase hex), ProfileSha256 (64 uppercase hex), Files
# [{Path:'relative/path',Sha256:'64 uppercase hex'}] for EVERY file in the existing
# Release output. Manifest SHA is held independently; do not self-approve a newly
# generated manifest at launch. Profiles and manifests remain outside Git.
# SchemaVersion=2 is separately reviewed local pair qualification: Peer(Pid,
# Host,StartUtcTicks,ExecutableSha256,ProfileSha256,Journal,CT,TrackingBegin,
# JournalObject), PairRunId (lowercase GUID N), and PairTraceDirectory bind
# one previously qualified live peer and one fresh trace/attempt. Schema 1
# remains exclusive. Remote peers need separately reviewed shared admission.
# Launch-S01Application.ps1 -ManagedWarm -ManagedManifestPath <path> -ManagedManifestSha256 <sha>
#   -ManagedProfilePath <this PC's approved runtime-launch.json> -ManagedTraceDirectory <empty local dir>
$ErrorActionPreference = 'Stop'
$script:ManagedCatalog = 'GmcSmetaPilot_Test_Home_20261224_153318'
$script:ManagedServer = 'WIN-PJILKU9M5U1'
$script:ManagedDatabaseId = 193
$script:ManagedDatabaseGuid = [Guid]'8e351f6a-2b90-4dc4-be79-558d3593a4b7'
$script:ManagedBuildRelative = 'src/GmcSmeta.App/bin/Release/net10.0-windows'
$script:ManagedRequiredFiles = @('GMC-Smeta-Next.exe','GMC-Smeta-Next.dll','GmcSmeta.Core.dll',
    'Microsoft.Data.SqlClient.dll','GMC-Smeta-Next.deps.json','GMC-Smeta-Next.runtimeconfig.json',
    'demo-capability.txt','s01-runtime-capability.txt')

function Refuse-ManagedWarm([string]$Reason) {
    throw [InvalidOperationException]::new("ManagedWarm:$Reason")
}
function Assert-ManagedLocalPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not [IO.Path]::IsPathFullyQualified($Path) -or
        $Path -notmatch '^[A-Za-z]:[\\/]') { Refuse-ManagedWarm 'LOCAL_ABSOLUTE_PATH_REQUIRED' }
    $full = [IO.Path]::GetFullPath($Path)
    if ($full.Substring(2).Contains(':')) { Refuse-ManagedWarm 'ALTERNATE_STREAM_REFUSED' }
    $item = $full
    while ($item) {
        if ([IO.File]::GetAttributes($item) -band [IO.FileAttributes]::ReparsePoint) {
            Refuse-ManagedWarm 'REPARSE_POINT_REFUSED'
        }
        $parent = [IO.Path]::GetDirectoryName($item)
        if (-not $parent -or $parent -eq $item) { break }
        $item = $parent
    }
    return $full
}
function Read-ManagedHash([IO.Stream]$Stream) {
    $Stream.Position = 0
    $value = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Stream))
    $Stream.Position = 0
    return $value
}
function Read-ManagedJson([IO.Stream]$Stream, [int]$MaxBytes) {
    if ($Stream.Length -lt 2 -or $Stream.Length -gt $MaxBytes) { Refuse-ManagedWarm 'JSON_SIZE_REFUSED' }
    $Stream.Position = 0
    $reader = [IO.StreamReader]::new($Stream, [Text.UTF8Encoding]::new($false,$true), $true, 1024, $true)
    try { $raw = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $Stream.Position = 0
    $document = [System.Text.Json.JsonDocument]::Parse($raw)
    try { return $document.RootElement.Clone() } finally { $document.Dispose() }
}
function Require-ManagedProperties($Element, [string[]]$Names, [string[]]$Optional=@()) {
    if ($Element.ValueKind -ne [System.Text.Json.JsonValueKind]::Object) {
        Refuse-ManagedWarm 'JSON_OBJECT_REQUIRED'
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($property in $Element.EnumerateObject()) {
        if ($property.Name -cnotin ($Names + $Optional) -or -not $seen.Add($property.Name)) {
            Refuse-ManagedWarm 'JSON_UNKNOWN_OR_DUPLICATE_PROPERTY'
        }
    }
    foreach ($name in $Names) {
        if (-not $seen.Contains($name)) { Refuse-ManagedWarm 'JSON_REQUIRED_PROPERTY_MISSING' }
    }
    return ,$seen
}
function Get-ManagedText($Element,[string]$Name) {
    $value = $Element.GetProperty($Name)
    if ($value.ValueKind -ne [System.Text.Json.JsonValueKind]::String) { Refuse-ManagedWarm 'JSON_STRING_REQUIRED' }
    $text = $value.GetString()
    if ([string]::IsNullOrWhiteSpace($text)) { Refuse-ManagedWarm 'JSON_EMPTY_STRING' }
    return $text
}
function Test-ManagedEndpoint([string]$DataSource,[string]$MachineName) {
    # Never substitute a second PC's localhost. Remote profiles are separately
    # authorized by the owner and must use the existing server's verified TLS.
    if ($DataSource -match '^(tcp:)?(WIN-PJILKU9M5U1|192\.168\.101\.13),1433$') { return $true }
    return ($MachineName -ieq $script:ManagedServer -and
        $DataSource -match '^(tcp:)?(localhost|127\.0\.0\.1|\.|\(local\))(,1433)?$')
}
function Assert-ManagedConnection($Builder,[string]$MachineName) {
    if ($Builder.InitialCatalog -cne $script:ManagedCatalog -or
        -not (Test-ManagedEndpoint $Builder.DataSource $MachineName) -or
        -not $Builder.IntegratedSecurity -or $Builder.UserID -or $Builder.Password -or
        $Builder.Encrypt.ToString() -notin @('True','Mandatory','Strict') -or
        $Builder.TrustServerCertificate -or $Builder.MultipleActiveResultSets -or
        $Builder.UserInstance -or $Builder.AttachDBFilename -or $Builder.FailoverPartner -or
        $Builder.PersistSecurityInfo -or $Builder.ApplicationIntent.ToString() -ne 'ReadWrite') {
        Refuse-ManagedWarm 'PROFILE_TARGET_OR_TRANSPORT_REFUSED'
    }
}
function Read-ManagedProfile($Element) {
    $properties = Require-ManagedProperties $Element @('ConnectionString','Deployment','Epoch') @('ContractVersion','WindowsIdentity')
    # The older stock Home launcher records its historical WindowsIdentity as
    # descriptive metadata. It grants no authority and is not the active caller.
    # The independently approved profile SHA, password-free integrated transport
    # and actual native principal/session pre/postflight are still mandatory.
    if ($properties.Contains('WindowsIdentity')) { $null=Get-ManagedText $Element 'WindowsIdentity' }
    $deployment = Get-ManagedText $Element 'Deployment'
    $epoch = Get-ManagedText $Element 'Epoch'
    $version = 1
    if ($properties.Contains('ContractVersion')) { $version = $Element.GetProperty('ContractVersion').GetInt32() }
    # This qualification has only proved the actual existing v1 binding.
    if ($deployment -cnotmatch '^[0-9a-f]{32}$' -or $deployment -ceq ('0'*32) -or
        $epoch -cnotmatch '^[0-9a-f]{32}$' -or $epoch -ceq ('0'*32) -or $version -ne 1) {
        Refuse-ManagedWarm 'UNREVIEWED_RUNTIME_GENERATION'
    }
    return [pscustomobject]@{ ConnectionString=(Get-ManagedText $Element 'ConnectionString')
        Deployment=$deployment; Epoch=$epoch; ContractVersion=$version }
}
function Read-ManagedManifest($Element) {
    $schema=$Element.GetProperty('SchemaVersion').GetInt32()
    $common=@('SchemaVersion','RepoSha','BuildSourceSha','ProfileSha256','Files')
    if ($schema -eq 1) { $null = Require-ManagedProperties $Element $common }
    elseif ($schema -eq 2) { $null = Require-ManagedProperties $Element ($common+@('Peer','PairRunId','PairTraceDirectory')) }
    else { Refuse-ManagedWarm 'MANIFEST_SCHEMA_REFUSED' }
    $repo = Get-ManagedText $Element 'RepoSha'
    $build = Get-ManagedText $Element 'BuildSourceSha'
    $profile = Get-ManagedText $Element 'ProfileSha256'
    if ($repo -cnotmatch '^[0-9a-f]{40}$' -or $build -cnotmatch '^[0-9a-f]{40}$' -or
        $profile -cnotmatch '^[0-9A-F]{64}$') { Refuse-ManagedWarm 'MANIFEST_PIN_REFUSED' }
    $array = $Element.GetProperty('Files')
    if ($array.ValueKind -ne [System.Text.Json.JsonValueKind]::Array) { Refuse-ManagedWarm 'MANIFEST_FILES_REQUIRED' }
    $files = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ($array.GetArrayLength() -lt $script:ManagedRequiredFiles.Count -or $array.GetArrayLength() -gt 4096) {
        Refuse-ManagedWarm 'MANIFEST_FILE_COUNT_REFUSED'
    }
    foreach ($row in $array.EnumerateArray()) {
        $null = Require-ManagedProperties $row @('Path','Sha256')
        $relative = Get-ManagedText $row 'Path'
        $hash = Get-ManagedText $row 'Sha256'
        if ($relative.Length -gt 512 -or $relative -notmatch '^[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)*$' -or
            ($relative.Split('/') | Where-Object { $_ -in @('.','..') -or $_.EndsWith('.') }) -or
            $hash -cnotmatch '^[0-9A-F]{64}$' -or -not $files.TryAdd($relative,$hash)) {
            Refuse-ManagedWarm 'MANIFEST_UNSAFE_OR_DUPLICATE_FILE'
        }
    }
    foreach ($file in $script:ManagedRequiredFiles) {
        if (-not $files.ContainsKey($file)) { Refuse-ManagedWarm 'MANIFEST_REQUIRED_FILE_MISSING' }
    }
    $peer=$null; $runId=$null; $pairTrace=$null
    if ($schema -eq 2) {
        # The independently approved manifest names exactly the existing live
        # qualified local peer and its current checkpoint, not a bare PID/flag.
        $e=$Element.GetProperty('Peer')
        $null=Require-ManagedProperties $e @('Pid','Host','StartUtcTicks','ExecutableSha256','ProfileSha256',
            'Journal','CT','TrackingBegin','JournalObject')
        $peer=[pscustomobject]@{
            Pid=$e.GetProperty('Pid').GetInt32(); Host=(Get-ManagedText $e 'Host')
            StartUtcTicks=$e.GetProperty('StartUtcTicks').GetInt64()
            ExecutableSha256=(Get-ManagedText $e 'ExecutableSha256')
            ProfileSha256=(Get-ManagedText $e 'ProfileSha256')
            Journal=$e.GetProperty('Journal').GetInt64(); CT=$e.GetProperty('CT').GetInt64()
            TrackingBegin=$e.GetProperty('TrackingBegin').GetInt64()
            JournalObject=$e.GetProperty('JournalObject').GetInt32()
        }
        $runId=Get-ManagedText $Element 'PairRunId'
        $pairTrace=Get-ManagedText $Element 'PairTraceDirectory'
        if ($peer.Pid -le 0 -or $peer.StartUtcTicks -le 0 -or $peer.Host -notmatch '^[A-Za-z0-9][A-Za-z0-9-]{0,62}$' -or
            $peer.ExecutableSha256 -cne $files['GMC-Smeta-Next.exe'] -or $peer.ProfileSha256 -cne $profile -or
            $peer.Journal -lt 0 -or $peer.TrackingBegin -lt 0 -or $peer.CT -lt $peer.TrackingBegin -or $peer.JournalObject -le 0 -or
            $runId -cnotmatch '^[0-9a-f]{32}$' -or $runId -ceq ('0'*32) -or
            $pairTrace -notmatch '^[A-Za-z]:[\\/]') { Refuse-ManagedWarm 'PAIR_MANIFEST_PIN_REFUSED' }
    }
    return [pscustomobject]@{RepoSha=$repo;BuildSourceSha=$build;ProfileSha256=$profile;Files=$files
        Peer=$peer;PairRunId=$runId;PairTraceDirectory=$pairTrace}
}
function Assert-ManagedSourceParity([string]$Repo,$Manifest) {
    $head = & git -C $Repo rev-parse HEAD 2>$null
    if ($LASTEXITCODE -ne 0 -or $head -cne $Manifest.RepoSha) { Refuse-ManagedWarm 'REPO_PIN_MISMATCH' }
    # The entire product src and build configuration must still be identical;
    # Forge-only changes may reuse an explicitly pinned earlier build.
    $paths = @('src','Directory.Build.props','Directory.Build.targets','Directory.Packages.props',
        'global.json','NuGet.Config','nuget.config','Directory.Build.rsp')
    & git -C $Repo merge-base --is-ancestor $Manifest.BuildSourceSha $Manifest.RepoSha 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) { Refuse-ManagedWarm 'BUILD_SOURCE_NOT_ANCESTOR' }
    $dirty = @(& git -C $Repo status --porcelain --untracked-files=all -- $paths 2>$null)
    if ($LASTEXITCODE -ne 0 -or $dirty.Count -ne 0) { Refuse-ManagedWarm 'PRODUCT_SOURCE_DIRTY' }
    $changed = @(& git -C $Repo diff --name-only "$($Manifest.BuildSourceSha)..$($Manifest.RepoSha)" -- $paths 2>$null)
    if ($LASTEXITCODE -ne 0 -or $changed.Count -ne 0) { Refuse-ManagedWarm 'BUILD_SOURCE_STALE' }
}
function Assert-ManagedArtifactFiles([string]$Directory,$Manifest,$Handles) {
    $entries = @(Get-ChildItem -LiteralPath $Directory -Recurse -Force)
    if (@($entries | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
        Refuse-ManagedWarm 'ARTIFACT_REPARSE_POINT'
    }
    $files = @($entries | Where-Object { -not $_.PSIsContainer })
    if ($files.Count -ne $Manifest.Files.Count) { Refuse-ManagedWarm 'ARTIFACT_MEMBERSHIP_MISMATCH' }
    foreach ($file in $files) {
        $relative = [IO.Path]::GetRelativePath($Directory,$file.FullName).Replace('\','/')
        if (-not $Manifest.Files.ContainsKey($relative)) { Refuse-ManagedWarm 'ARTIFACT_UNLISTED_FILE' }
        $stream = [IO.File]::Open($file.FullName,'Open','Read','Read')
        $Handles.Add($stream)
        if ((Read-ManagedHash $stream) -cne $Manifest.Files[$relative]) { Refuse-ManagedWarm 'ARTIFACT_HASH_MISMATCH' }
    }
}
function Get-ManagedResolvedRelative([string]$Directory,$Manifest,[string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not [IO.Path]::IsPathFullyQualified($Path)) {
        Refuse-ManagedWarm 'RUNTIME_ASSET_MISSING'
    }
    $relative=[IO.Path]::GetRelativePath($Directory,[IO.Path]::GetFullPath($Path)).Replace('\','/')
    if ([IO.Path]::IsPathRooted($relative) -or $relative -eq '..' -or
        $relative.StartsWith('../',[StringComparison]::Ordinal) -or -not $Manifest.Files.ContainsKey($relative)) {
        Refuse-ManagedWarm 'RUNTIME_ASSET_OUTSIDE_VERIFIED_CLOSURE'
    }
    return $relative
}
function Assert-ManagedDriverAssets([string]$Directory,$Manifest,[string]$Client,[string]$Core,[string]$Sni,[string]$Architecture) {
    $arch=$Architecture.ToLowerInvariant()
    if ($arch -cnotin @('x64','x86','arm64')) { Refuse-ManagedWarm 'RUNTIME_ARCHITECTURE_UNSUPPORTED' }
    $clientRel=Get-ManagedResolvedRelative $Directory $Manifest $Client
    $coreRel=Get-ManagedResolvedRelative $Directory $Manifest $Core
    $sniRel=Get-ManagedResolvedRelative $Directory $Manifest $Sni
    # The generic root SqlClient facade is NOT the Windows implementation.
    if ($clientRel -cnotmatch ('^runtimes/win(?:-'+$arch+')?/lib/net[0-9]+\.[0-9]+/Microsoft\.Data\.SqlClient\.dll$') -or
        $coreRel -cne 'GmcSmeta.Core.dll' -or
        $sniRel -cne "runtimes/win-$arch/native/Microsoft.Data.SqlClient.SNI.dll") {
        Refuse-ManagedWarm 'RUNTIME_WINDOWS_ASSET_REFUSED'
    }
}
function Open-ManagedDriverContext([string]$Directory,$Manifest) {
    if (-not [Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([Runtime.InteropServices.OSPlatform]::Windows)) {
        Refuse-ManagedWarm 'RUNTIME_WINDOWS_REQUIRED'
    }
    # The ordinary application's already hash-pinned deps.json selects the
    # actual Windows runtime implementation and current process RID.
    $resolver=[Runtime.Loader.AssemblyDependencyResolver]::new((Join-Path $Directory 'GMC-Smeta-Next.dll'))
    $clientPath=$resolver.ResolveAssemblyToPath([Reflection.AssemblyName]::new('Microsoft.Data.SqlClient'))
    $corePath=$resolver.ResolveAssemblyToPath([Reflection.AssemblyName]::new('GmcSmeta.Core'))
    $sniPath=$resolver.ResolveUnmanagedDllToPath('Microsoft.Data.SqlClient.SNI.dll')
    $sniAlias=$resolver.ResolveUnmanagedDllToPath('Microsoft.Data.SqlClient.SNI')
    if ([string]::IsNullOrWhiteSpace($sniPath) -or $sniAlias -ine $sniPath) {
        Refuse-ManagedWarm 'RUNTIME_NATIVE_ASSET_AMBIGUOUS'
    }
    Assert-ManagedDriverAssets $Directory $Manifest $clientPath $corePath $sniPath ([Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString())
    $native=[IntPtr]::Zero
    try {
        $current=[Diagnostics.Process]::GetCurrentProcess()
        try {
            $loaded=@($current.Modules|Where-Object {$_.ModuleName -ieq 'Microsoft.Data.SqlClient.SNI.dll'})
            if ($loaded.Count -gt 1 -or ($loaded.Count -eq 1 -and $loaded[0].FileName -ine $sniPath)) {
                Refuse-ManagedWarm 'RUNTIME_FOREIGN_NATIVE_MODULE'
            }
        } finally { $current.Dispose() }
        # Bind the verified native implementation only within this process.
        # No global PATH, downloads, installs or searches outside the closure.
        $native=[Runtime.InteropServices.NativeLibrary]::Load($sniPath)
        $current=[Diagnostics.Process]::GetCurrentProcess()
        try {
            $loaded=@($current.Modules|Where-Object {$_.ModuleName -ieq 'Microsoft.Data.SqlClient.SNI.dll'})
            if ($native -eq [IntPtr]::Zero -or $loaded.Count -ne 1 -or $loaded[0].FileName -ine $sniPath) {
                Refuse-ManagedWarm 'RUNTIME_NATIVE_MODULE_MISMATCH'
            }
        } finally { $current.Dispose() }
        $client=[Reflection.Assembly]::LoadFrom($clientPath)
        if ($client.Location -ine $clientPath) { Refuse-ManagedWarm 'LOADED_NATIVE_ASSEMBLY_MISMATCH' }
        # The Windows provider's actual parameter/reader path needs its direct
        # Microsoft.SqlServer.Server reference even for integrated SELECT-only.
        # PowerShell does not inherit the ordinary application's deps load context.
        $references=@($client.GetReferencedAssemblies() | Where-Object {$_.Name -ceq 'Microsoft.SqlServer.Server'})
        if ($references.Count -ne 1) { Refuse-ManagedWarm 'RUNTIME_PARAMETER_REFERENCE_REFUSED' }
        $parameterPath=$resolver.ResolveAssemblyToPath($references[0])
        if ((Get-ManagedResolvedRelative $Directory $Manifest $parameterPath) -cne 'Microsoft.SqlServer.Server.dll' -or
            [Reflection.AssemblyName]::GetAssemblyName($parameterPath).FullName -cne $references[0].FullName) {
            Refuse-ManagedWarm 'RUNTIME_PARAMETER_ASSEMBLY_REFUSED'
        }
        $already=@([AppDomain]::CurrentDomain.GetAssemblies() | Where-Object {$_.GetName().Name -ceq 'Microsoft.SqlServer.Server'})
        if ($already.Count -gt 1 -or ($already.Count -eq 1 -and $already[0].Location -ine $parameterPath)) {
            Refuse-ManagedWarm 'RUNTIME_FOREIGN_PARAMETER_ASSEMBLY'
        }
        $parameterAssembly=[Reflection.Assembly]::LoadFrom($parameterPath)
        if ($parameterAssembly.Location -ine $parameterPath -or
            $parameterAssembly.GetName().FullName -cne $references[0].FullName) {
            Refuse-ManagedWarm 'RUNTIME_PARAMETER_ASSEMBLY_MISMATCH'
        }
        $core=[Reflection.Assembly]::LoadFrom($corePath)
        if ($client.Location -ine $clientPath -or $core.Location -ine $corePath) {
            Refuse-ManagedWarm 'LOADED_NATIVE_ASSEMBLY_MISMATCH'
        }
        return [pscustomobject]@{Client=$client;Core=$core;NativeHandle=$native}
    } catch {
        if ($native -ne [IntPtr]::Zero) { [Runtime.InteropServices.NativeLibrary]::Free($native) }
        throw
    }
}
function Read-ManagedCoreLiteral($Core,[string]$Type,[string]$Name) {
    $field = $Core.GetType($Type,$true).GetField($Name,[Reflection.BindingFlags]'Static,Public,NonPublic')
    if ($null -eq $field -or -not $field.IsLiteral) { Refuse-ManagedWarm 'NATIVE_GUARD_CONSTANT_MISSING' }
    $value = [string]$field.GetRawConstantValue()
    if ([string]::IsNullOrWhiteSpace($value)) { Refuse-ManagedWarm 'NATIVE_GUARD_CONSTANT_EMPTY' }
    return $value
}
function Set-ManagedGuardTransport($Builder) {
    # Microsoft.Data.SqlClient's PowerShell dictionary adapter requires the
    # canonical connection-string keywords, not CLR property spellings.
    # This is the independent guard's builder only, never the child profile.
    $Builder['Pooling']=$false
    $Builder['Connect Retry Count']=0
    $Builder['Connect Timeout']=10
}
function Read-ManagedNative($Profile,$Core,[int]$ExpectedPid,[int]$PeerPid=0) {
    if ($ExpectedPid -lt 0 -or $PeerPid -lt 0 -or ($PeerPid -gt 0 -and $PeerPid -eq $ExpectedPid)) {
        Refuse-ManagedWarm 'PAIR_DUPLICATE_OR_INVALID_PID'
    }
    # Reuse the exact current compiled admission and permission inventory, not
    # a hand-maintained approximation. This independent transaction is SELECT-only.
    $identity=Read-ManagedCoreLiteral $Core 'GmcSmeta.Core.Db.SqlRuntimeSecurity' 'IdentityPredicate'
    $active=Read-ManagedCoreLiteral $Core 'GmcSmeta.Core.Db.SqlRuntimeSecurity' 'ActiveDeploymentPredicate'
    $schema=Read-ManagedCoreLiteral $Core 'GmcSmeta.Core.Db.SqlWriteProtocolAdmission' 'Fixture32SchemaPredicate'
    $environment=Read-ManagedCoreLiteral $Core 'GmcSmeta.Core.Db.SqlWriteProtocolSchema' 'RuntimeEnvironmentPredicate'
    $tracking=Read-ManagedCoreLiteral $Core 'GmcSmeta.Core.Db.SqlWriteProtocolSchema' 'ActiveTrackingPredicate'
    $guard=Read-ManagedCoreLiteral $Core 'GmcSmeta.Core.Db.SqlWriteProtocolAdmission' 'CompleteGuardCoveragePredicate'
    $objects=Read-ManagedCoreLiteral $Core 'GmcSmeta.Core.Db.SqlRuntimeClientAccess' 'RequiredObjects'
    $builder=[Microsoft.Data.SqlClient.SqlConnectionStringBuilder]::new($Profile.ConnectionString)
    Assert-ManagedConnection $builder ([Environment]::MachineName)
    # Guard connection never leaves an idle SQL pool that could masquerade as a peer.
    Set-ManagedGuardTransport $builder
    $connection=[Microsoft.Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
    $tx=$null; $command=$null; $reader=$null
    try {
        $connection.Open()
        $tx=$connection.BeginTransaction([Data.IsolationLevel]::Snapshot)
        $command=$connection.CreateCommand()
        $command.Transaction=$tx; $command.CommandTimeout=10
        $command.CommandText=@"
SELECT CONVERT(nvarchar(128),@@SERVERNAME), DB_NAME(), DB_ID(), rs.database_guid,
 r.deployment_id,r.epoch,r.contract_version,p.epoch,p.protocol_version,
 CHANGE_TRACKING_CURRENT_VERSION(),ct.begin_version,ct.object_id,(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
 CASE WHEN ($identity) AND ($active) AND ($schema) AND ($environment) AND ($tracking) AND ($guard) THEN 1 ELSE 0 END,
 ISNULL(HAS_PERMS_BY_NAME(NULL,NULL,N'VIEW SERVER STATE'),0),
 CASE WHEN ISNULL(IS_ROLEMEMBER(N'gmc_s01_client'),0)=1 AND
  ISNULL(HAS_PERMS_BY_NAME(N'dbo.gmc_s01_ensure_access',N'OBJECT',N'EXECUTE'),0)=1 THEN 1 ELSE 0 END
FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id
JOIN sys.database_recovery_status rs ON rs.database_id=DB_ID()
JOIN sys.change_tracking_tables ct ON ct.object_id=p.journal_table_object_id AND ct.begin_version=p.journal_tracking_begin_version
WHERE r.id=1 AND ct.object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U');
SELECT COUNT_BIG(*) FROM (SELECT required.object_name, required.permission_name
FROM ($objects) required
WHERE ISNULL(HAS_PERMS_BY_NAME(required.object_name,N'OBJECT',required.permission_name),0)<>1
UNION ALL SELECT N'Database', N'VIEW DEFINITION'
WHERE ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),N'DATABASE',N'VIEW DEFINITION'),0)<>1) missing;
SELECT COUNT_BIG(CASE WHEN @appPid>0 AND host_process_id=@appPid
 AND host_name=@clientHost AND login_name=ORIGINAL_LOGIN() THEN 1 END),
 COUNT_BIG(CASE WHEN @peerPid>0 AND host_process_id=@peerPid
 AND host_name=@clientHost AND login_name=ORIGINAL_LOGIN() THEN 1 END),
 COUNT_BIG(CASE WHEN NOT ((@appPid>0 AND ISNULL(host_process_id,-1)=@appPid)
 OR (@peerPid>0 AND ISNULL(host_process_id,-1)=@peerPid))
 OR ISNULL(host_name,N'')<>@clientHost OR ISNULL(login_name,N'')<>ORIGINAL_LOGIN() THEN 1 END)
FROM sys.dm_exec_sessions WHERE is_user_process=1 AND database_id=DB_ID() AND session_id<>@@SPID;
"@
        $command.Parameters.Add('@nonce',[Data.SqlDbType]::NVarChar,40).Value=$Profile.Deployment
        $command.Parameters.Add('@appPid',[Data.SqlDbType]::Int).Value=$ExpectedPid
        $command.Parameters.Add('@peerPid',[Data.SqlDbType]::Int).Value=$PeerPid
        $command.Parameters.Add('@clientHost',[Data.SqlDbType]::NVarChar,128).Value=[Environment]::MachineName
        $reader=$command.ExecuteReader()
        if (-not $reader.Read()) { Refuse-ManagedWarm 'NATIVE_IDENTITY_MISSING' }
        $epoch=[Guid]::ParseExact($Profile.Epoch,'N')
        $proof=[pscustomobject]@{
            ServerExact=($reader.GetString(0) -ieq $script:ManagedServer)
            CatalogExact=($reader.GetString(1) -ceq $script:ManagedCatalog)
            DatabaseId=[int]$reader.GetValue(2); DatabaseGuid=[Guid]$reader.GetValue(3)
            DeploymentExact=($reader.GetString(4) -ceq $Profile.Deployment)
            EpochExact=($reader.GetGuid(5) -eq $epoch -and $reader.GetGuid(7) -eq $epoch)
            ContractVersionExact=([int]$reader.GetValue(6) -eq 1 -and [int]$reader.GetValue(8) -eq 2)
            CT=[long]$reader.GetValue(9); TrackingBegin=[long]$reader.GetValue(10)
            JournalObject=[int]$reader.GetValue(11); Journal=[long]$reader.GetValue(12)
            GuardExact=([int]$reader.GetValue(13) -eq 1)
            ServerSessionVisibility=([int]$reader.GetValue(14) -eq 1)
            RepairPathAvailable=([int]$reader.GetValue(15) -eq 1)
            MissingPermissions=-1; OwnSessions=-1; PeerSessions=-1; OtherSessions=-1
        }
        if ($reader.Read() -or -not $reader.NextResult() -or -not $reader.Read()) { Refuse-ManagedWarm 'NATIVE_PERMISSION_PROOF_MISSING' }
        $proof.MissingPermissions=[long]$reader.GetValue(0)
        if ($reader.Read() -or -not $reader.NextResult() -or -not $reader.Read()) { Refuse-ManagedWarm 'NATIVE_SESSION_PROOF_MISSING' }
        $proof.OwnSessions=[long]$reader.GetValue(0); $proof.PeerSessions=[long]$reader.GetValue(1); $proof.OtherSessions=[long]$reader.GetValue(2)
        if ($reader.Read() -or $reader.NextResult()) { Refuse-ManagedWarm 'NATIVE_AMBIGUOUS_PROOF' }
        $reader.Close(); $reader.Dispose(); $reader=$null
        $tx.Commit()
        Assert-ManagedNativeProof $proof $ExpectedPid $PeerPid
        return $proof
    } finally {
        if ($reader) {$reader.Dispose()}
        if ($command) {$command.Dispose()}
        if ($tx) {$tx.Dispose()}
        $connection.Dispose()
    }
}
function Assert-ManagedNativeProof($Proof,[int]$ExpectedPid,[int]$PeerPid=0) {
    if ($ExpectedPid -lt 0 -or $PeerPid -lt 0 -or ($PeerPid -gt 0 -and $PeerPid -eq $ExpectedPid)) {
        Refuse-ManagedWarm 'PAIR_DUPLICATE_OR_INVALID_PID'
    }
    if (-not ($Proof.ServerExact -and $Proof.CatalogExact -and $Proof.DeploymentExact -and
        $Proof.EpochExact -and $Proof.ContractVersionExact -and $Proof.GuardExact -and $Proof.ServerSessionVisibility) -or
        $Proof.DatabaseId -ne $script:ManagedDatabaseId -or $Proof.DatabaseGuid -ne $script:ManagedDatabaseGuid -or
        $Proof.MissingPermissions -ne 0 -or $Proof.OtherSessions -ne 0 -or
        $Proof.Journal -lt 0 -or $Proof.TrackingBegin -lt 0 -or $Proof.CT -lt $Proof.TrackingBegin -or
        $Proof.JournalObject -le 0 -or ($ExpectedPid -eq 0 -and $Proof.OwnSessions -ne 0) -or
        ($ExpectedPid -gt 0 -and $Proof.OwnSessions -lt 1) -or
        ($PeerPid -eq 0 -and $Proof.PeerSessions -ne 0) -or ($PeerPid -gt 0 -and $Proof.PeerSessions -lt 1)) {
        Refuse-ManagedWarm 'NATIVE_TARGET_GUARD_OR_SESSIONS_REFUSED'
    }
}
function Assert-ManagedUnchanged($Before,$After) {
    foreach ($name in @('Journal','CT','TrackingBegin','JournalObject','RepairPathAvailable')) {
        if ($Before.$name -ne $After.$name) { Refuse-ManagedWarm 'NATIVE_STARTUP_DRIFT' }
    }
}
function Get-ManagedLocalApps {
    return @(Get-CimInstance Win32_Process -Filter "Name='GMC-Smeta-Next.exe' OR Name='GmcSmeta.App.exe' OR Name='GmcSmeta.App.Checks.exe'")
}
function Assert-ManagedProcessSet($Processes,[int[]]$ExpectedPids) {
    $actual=@($Processes | ForEach-Object {[int]$_.ProcessId} | Sort-Object)
    $expected=@($ExpectedPids | Sort-Object)
    if (@($expected | Sort-Object -Unique).Count -ne $expected.Count -or
        @($actual | Sort-Object -Unique).Count -ne $actual.Count -or
        $actual.Count -ne $expected.Count -or ($actual -join ',') -cne ($expected -join ',')) {
        Refuse-ManagedWarm 'PAIR_UNEXPECTED_LOCAL_PROCESS'
    }
}
function Test-ManagedRuntimeArgv([string]$CommandLine,[string]$Exe,$Profile) {
    if ([string]::IsNullOrWhiteSpace($CommandLine)) { return $false }
    $path=[Regex]::Escape($Exe); $d=[Regex]::Escape($Profile.Deployment); $e=[Regex]::Escape($Profile.Epoch)
    # Exact executable and three stock arguments, no extra runtime/test mode.
    $pattern='^(?:"(?i:'+$path+')"|(?i:'+$path+'))\s+--s01-runtime\s+(?:"'+$d+'"|'+$d+')\s+(?:"'+$e+'"|'+$e+')\s*$'
    return $CommandLine -cmatch $pattern
}
function Read-ManagedProcessWitness($Cim) {
    $p=Get-Process -Id ([int]$Cim.ProcessId) -ErrorAction Stop
    try {
        $p.Refresh()
        if ($p.HasExited -or [string]::IsNullOrWhiteSpace($Cim.ExecutablePath) -or
            $p.MainModule.FileName -ine $Cim.ExecutablePath) { Refuse-ManagedWarm 'PAIR_PROCESS_IDENTITY_CHANGED' }
        return [pscustomobject]@{
            Pid=[int]$Cim.ProcessId; ExecutablePath=$Cim.ExecutablePath
            StartUtcTicks=$p.StartTime.ToUniversalTime().Ticks; CommandLine=$Cim.CommandLine
            WindowReady=($p.MainWindowHandle -ne [IntPtr]::Zero -and $p.Responding)
        }
    } finally { $p.Dispose() }
}
function Assert-ManagedPeerWitness($Peer,$Witness,[string]$Exe,$Profile,[string]$MachineName) {
    if ($Peer.Host -ine $MachineName -or $Peer.Pid -ne $Witness.Pid -or
        $Peer.StartUtcTicks -ne $Witness.StartUtcTicks -or $Witness.ExecutablePath -ine $Exe -or
        -not $Witness.WindowReady -or -not (Test-ManagedRuntimeArgv $Witness.CommandLine $Exe $Profile)) {
        Refuse-ManagedWarm 'PAIR_PEER_PROCESS_OR_ARGUMENTS_REFUSED'
    }
}
function Assert-ManagedPeerCheckpoint($Peer,$Proof) {
    foreach ($name in @('Journal','CT','TrackingBegin','JournalObject')) {
        if ($Peer.$name -ne $Proof.$name) { Refuse-ManagedWarm 'PAIR_REVIEWED_CHECKPOINT_DRIFT' }
    }
}
function New-ManagedPairMarker([string]$Trace,$Manifest,[string]$Sha) {
    # Trace path and fresh run identity are in the approved schema2 manifest.
    # Consume the attempt immediately before launch; never reuse on failure.
    if (@(Get-ChildItem -LiteralPath $Trace -Force).Count -ne 0) { Refuse-ManagedWarm 'PAIR_TRACE_ALREADY_USED' }
    $path=Join-Path $Trace 'managed-peer-one-shot.json'
    $file=[IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try {
        $json=[pscustomobject]@{RunId=$Manifest.PairRunId;PeerPid=$Manifest.Peer.Pid;ManifestSha256=$Sha;
            StartedUtc=[DateTime]::UtcNow.ToString('o')}|ConvertTo-Json -Compress
        $bytes=[Text.Encoding]::UTF8.GetBytes($json)
        $file.Write($bytes,0,$bytes.Length);$file.Flush($true)
    } finally { $file.Dispose() }
}
function New-ManagedStartInfo([string]$Exe,[string]$Directory,$Profile,[string]$Trace) {
    $start=[Diagnostics.ProcessStartInfo]::new($Exe)
    $start.UseShellExecute=$false; $start.WorkingDirectory=$Directory
    foreach ($name in @($start.Environment.Keys)) {
        if ($name -match '^(GMC_|DOTNET_STARTUP_HOOKS$|DOTNET_ADDITIONAL_DEPS$|DOTNET_SHARED_STORE$|CORECLR_ENABLE_PROFILING$|COR_ENABLE_PROFILING$)') {
            $null=$start.Environment.Remove($name)
        }
    }
    $start.Environment['GMC_SMETA_SQL_CONNECTION']=$Profile.ConnectionString
    $start.Environment['GMC_SMETA_STARTUP_TRACE_DIR']=$Trace
    $start.Environment['GMC_SMETA_PERF_RUN_ID']='managed-warm-runtime'
    $start.Environment['GMC_SMETA_PERF_CACHE']='warm'
    $start.ArgumentList.Add('--s01-runtime')
    $start.ArgumentList.Add($Profile.Deployment)
    $start.ArgumentList.Add($Profile.Epoch)
    return $start
}
function Wait-ManagedWorkspace($App,[string]$Trace) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        $App.Refresh()
        if ($App.HasExited) { Refuse-ManagedWarm 'RUNTIME_EXITED_BEFORE_WORKSPACE' }
        $files=@(Get-ChildItem -LiteralPath $Trace -File -Filter ("startup-"+$App.Id+"-*.csv"))
        if ($files.Count -gt 1) { Refuse-ManagedWarm 'AMBIGUOUS_STARTUP_TRACE' }
        if ($files.Count -eq 1 -and $App.MainWindowHandle -ne [IntPtr]::Zero -and $App.Responding) {
            try { $marks=@(Import-Csv -LiteralPath $files[0].FullName) } catch { Start-Sleep -Milliseconds 100; continue }
            $run=@($marks | Where-Object {$_.ProcessId -eq $App.Id -and $_.Phase -ceq 'app_run_begin'})
            $ready=@($marks | Where-Object {$_.ProcessId -eq $App.Id -and $_.Phase -ceq 'main_workspace_data_ready'})
            if ($run.Count -eq 1 -and $ready.Count -eq 1) { return $ready[0] }
        }
        Start-Sleep -Milliseconds 100
    } while ($timer.ElapsedMilliseconds -lt 45000)
    Refuse-ManagedWarm 'WORKSPACE_TIMEOUT'
}
function Invoke-ManagedWarm {
    if ($PSVersionTable.PSVersion.Major -lt 7 -or [Environment]::Version.Major -lt 10) {
        Refuse-ManagedWarm 'POWERSHELL_DOTNET_HOST_UNSUPPORTED'
    }
    if ($ManifestSha256 -cnotmatch '^[0-9A-F]{64}$') { Refuse-ManagedWarm 'REVIEWED_MANIFEST_SHA_REQUIRED' }
    $repo=Assert-ManagedLocalPath ([IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..')))
    $manifestFile=Assert-ManagedLocalPath $ManifestPath
    $profileFile=Assert-ManagedLocalPath $ProfilePath
    $trace=Assert-ManagedLocalPath $TraceDirectory
    foreach ($privatePath in @($manifestFile,$profileFile)) {
        if ($privatePath.StartsWith($repo.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase) -or $privatePath -ieq $repo) {
            Refuse-ManagedWarm 'PRIVATE_BINDINGS_MUST_BE_OUTSIDE_REPO'
        }
    }
    if ([IO.Path]::GetFileName($profileFile) -cne 'runtime-launch.json' -or
        -not [IO.Directory]::Exists($trace) -or @(Get-ChildItem -LiteralPath $trace -Force).Count -ne 0 -or
        $trace.StartsWith($repo.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase) -or
        $trace -ieq $repo) { Refuse-ManagedWarm 'PROFILE_OR_EMPTY_TRACE_PATH_REFUSED' }
    $handles=[Collections.Generic.List[IO.FileStream]]::new()
    $app=$null; $qualified=$false; $pairMutex=$null; $pairLocked=$false; $driver=$null
    try {
        $ms=[IO.File]::Open($manifestFile,'Open','Read','Read'); $handles.Add($ms)
        if ((Read-ManagedHash $ms) -cne $ManifestSha256) { Refuse-ManagedWarm 'MANIFEST_SHA_MISMATCH' }
        $manifest=Read-ManagedManifest (Read-ManagedJson $ms 2097152)
        Assert-ManagedSourceParity $repo $manifest
        $directory=Assert-ManagedLocalPath (Join-Path $repo $script:ManagedBuildRelative)
        Assert-ManagedArtifactFiles $directory $manifest $handles
        if (([IO.File]::ReadAllLines((Join-Path $directory 's01-runtime-capability.txt')) -join '|') -cne
            'GMC-S01-RUNTIME-1|schema=32|contracts=1,2') { Refuse-ManagedWarm 'ORDINARY_RUNTIME_CAPABILITY_REQUIRED' }
        $ps=[IO.File]::Open($profileFile,'Open','Read','Read'); $handles.Add($ps)
        if ((Read-ManagedHash $ps) -cne $manifest.ProfileSha256) { Refuse-ManagedWarm 'PROFILE_SHA_MISMATCH' }
        $profile=Read-ManagedProfile (Read-ManagedJson $ps 65536)
        $driver=Open-ManagedDriverContext $directory $manifest
        $core=$driver.Core
        Assert-ManagedConnection ([Microsoft.Data.SqlClient.SqlConnectionStringBuilder]::new($profile.ConnectionString)) ([Environment]::MachineName)
        $exe=Join-Path $directory 'GMC-Smeta-Next.exe'
        $peerPid=0
        if ($null -eq $manifest.Peer) {
            if (@(Get-ManagedLocalApps).Count) { Refuse-ManagedWarm 'EXISTING_LOCAL_APP_PROCESS' }
        } else {
            if ($manifest.Peer.Host -ine [Environment]::MachineName -or
                (Assert-ManagedLocalPath $manifest.PairTraceDirectory) -ine $trace) {
                Refuse-ManagedWarm 'PAIR_REMOTE_OR_TRACE_BINDING_REFUSED'
            }
            $peerPid=$manifest.Peer.Pid
            # One local coordinator may qualify a second process at a time.
            # Remote peer proof requires a reviewed shared lease; never infer it here.
            $pairMutex=[Threading.Mutex]::new($false,'Local\GmcSmetaManagedWarmPair193')
            try { $pairLocked=$pairMutex.WaitOne(0) }
            catch [Threading.AbandonedMutexException] { $pairLocked=$true; Refuse-ManagedWarm 'PAIR_ABANDONED_LAUNCH_LOCK' }
            if (-not $pairLocked) { Refuse-ManagedWarm 'PAIR_LAUNCH_ALREADY_IN_PROGRESS' }
            $processes=@(Get-ManagedLocalApps)
            Assert-ManagedProcessSet $processes @($peerPid)
            $peer=Read-ManagedProcessWitness $processes[0]
            Assert-ManagedPeerWitness $manifest.Peer $peer $exe $profile ([Environment]::MachineName)
        }
        $before=Read-ManagedNative $profile $core 0 $peerPid
        if ($peerPid -gt 0) { Assert-ManagedPeerCheckpoint $manifest.Peer $before }
        # The stock runtime's Ensure may independently request missing role grants
        # if rights change after this exact preflight. This helper never repairs;
        # it reports whether that stock path is available and refuses any drift.
        # This is not a guarantee against concurrent administrative permission changes.
        Assert-ManagedSourceParity $repo $manifest
        if ($peerPid -gt 0) {
            $processes=@(Get-ManagedLocalApps)
            Assert-ManagedProcessSet $processes @($peerPid)
            Assert-ManagedPeerWitness $manifest.Peer (Read-ManagedProcessWitness $processes[0]) $exe $profile ([Environment]::MachineName)
            New-ManagedPairMarker $trace $manifest $ManifestSha256
        }
        $start=New-ManagedStartInfo $exe $directory $profile $trace
        $startedUtc=[DateTime]::UtcNow
        $app=[Diagnostics.Process]::Start($start)
        if ($null -eq $app) { Refuse-ManagedWarm 'PROCESS_NOT_STARTED' }
        $ready=Wait-ManagedWorkspace $app $trace
        $app.Refresh()
        if ($app.HasExited -or $app.MainModule.FileName -ine $exe) { Refuse-ManagedWarm 'RUNTIME_PROCESS_MISMATCH' }
        if ($peerPid -gt 0) {
            $processes=@(Get-ManagedLocalApps)
            Assert-ManagedProcessSet $processes @($peerPid,$app.Id)
            $peerCim=@($processes|Where-Object {[int]$_.ProcessId -eq $peerPid})
            $newCim=@($processes|Where-Object {[int]$_.ProcessId -eq $app.Id})
            Assert-ManagedPeerWitness $manifest.Peer (Read-ManagedProcessWitness $peerCim[0]) $exe $profile ([Environment]::MachineName)
            $new=Read-ManagedProcessWitness $newCim[0]
            if ($new.ExecutablePath -ine $exe -or -not $new.WindowReady -or
                -not (Test-ManagedRuntimeArgv $new.CommandLine $exe $profile)) { Refuse-ManagedWarm 'PAIR_NEW_PROCESS_ARGUMENTS_REFUSED' }
        }
        $after=Read-ManagedNative $profile $core $app.Id $peerPid
        Assert-ManagedUnchanged $before $after
        if ($peerPid -gt 0) {
            Assert-ManagedPeerCheckpoint $manifest.Peer $after
            $processes=@(Get-ManagedLocalApps)
            Assert-ManagedProcessSet $processes @($peerPid,$app.Id)
            $peerCim=@($processes|Where-Object {[int]$_.ProcessId -eq $peerPid})
            Assert-ManagedPeerWitness $manifest.Peer (Read-ManagedProcessWitness $peerCim[0]) $exe $profile ([Environment]::MachineName)
        }
        $qualified=$true
        $result=[pscustomobject]@{Status='MANAGED_WARM_QUALIFIED';Pid=$app.Id;RepoSha=$manifest.RepoSha
            BuildSourceSha=$manifest.BuildSourceSha;ManifestSha256=$ManifestSha256
            DatabaseId=$after.DatabaseId;DatabaseGuid=$after.DatabaseGuid;Journal=$after.Journal;CT=$after.CT
            MissingPermissions=$after.MissingPermissions;OwnSessions=$after.OwnSessions;OtherSessions=$after.OtherSessions
            RepairPathAvailable=$after.RepairPathAvailable;StartedUtc=$startedUtc.ToString('o')
            WorkspaceReadyUtc=$ready.Utc;WorkspaceTraceElapsedMs=$ready.ElapsedMs;BusinessUiActions=0
            Scope='startup qualification only; not product acceptance or write permission'}
        if ($peerPid -gt 0) {
            $result.Status='MANAGED_WARM_PAIR_QUALIFIED'
            $result|Add-Member -NotePropertyName PeerPid -NotePropertyValue $peerPid
            $result|Add-Member -NotePropertyName PeerSessions -NotePropertyValue $after.PeerSessions
            $result|Add-Member -NotePropertyName PairRunId -NotePropertyValue $manifest.PairRunId
        }
        $result
    } finally {
        if ($driver) { [Runtime.InteropServices.NativeLibrary]::Free($driver.NativeHandle) }
        foreach ($handle in $handles) { $handle.Dispose() }
        if ($pairMutex) {
            if ($pairLocked) { $pairMutex.ReleaseMutex() }
            $pairMutex.Dispose()
        }
        if ($app) {
            if (-not $qualified -and -not $app.HasExited) {
                # Do not silently force-kill or retry a possibly live session.
                try { $null=$app.CloseMainWindow() } catch {}
                Write-Output ([pscustomobject]@{Status='HOLD_OWN_PROCESS_REVIEW';Pid=$app.Id})
            }
            $app.Dispose()
        }
    }
}
if ($MyInvocation.InvocationName -ne '.') {
    try { Invoke-ManagedWarm | ForEach-Object { $_ | ConvertTo-Json -Depth 4 -Compress }; exit 0 }
    catch {
        # Profile values, SQL/transport exception messages, and raw arguments are never logged.
        $message=$_.Exception.Message
        $reason=if ($message -cmatch '^ManagedWarm:[A-Z0-9_]+$') {$message.Substring(12)} else {$_.Exception.GetType().Name}
        Write-Output ([pscustomobject]@{Status='HOLD_MANAGED_WARM';Reason=$reason} | ConvertTo-Json -Compress)
        exit 1
    }
}
