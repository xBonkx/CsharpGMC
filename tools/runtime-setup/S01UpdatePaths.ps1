# Shared version-directory and atomic-pointer rules for the home updater and launcher.
# No SQL, credentials, database installation or forced application restart.
function Get-S01FileHash([string]$Path) {
    # Avoid dependence on module autoloading in a cmd -> Windows PowerShell host.
    $stream=[IO.File]::OpenRead($Path)
    $hash=[Security.Cryptography.SHA256]::Create()
    try {return [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','')}
    finally {$hash.Dispose();$stream.Dispose()}
}

function Read-S01Json([string]$Path) {
    $stream=[IO.File]::Open($Path,'Open','Read',([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    $reader=New-Object IO.StreamReader($stream)
    try {return ($reader.ReadToEnd() | ConvertFrom-Json)} finally {$reader.Dispose()}
}

function Write-S01AtomicJson([string]$Path,$Value) {
    $temporary=$Path+'.'+[Guid]::NewGuid().ToString('N')+'.tmp'
    [IO.File]::WriteAllText($temporary,($Value|ConvertTo-Json -Depth 6),(New-Object Text.UTF8Encoding($false)))
    # Same-volume rename/replace: a reader sees the previous or complete new pointer.
    if([IO.File]::Exists($Path)){[IO.File]::Replace($temporary,$Path,[System.Management.Automation.Language.NullString]::Value)}
    else {[IO.File]::Move($temporary,$Path)}
}

function Assert-S01NotRedirected([string]$Path) {
    if(([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'Redirected application paths are not supported.'
    }
}

function New-S01BuildManifest([string]$Directory,[string]$Commit,[string]$Version) {
    if($Commit -cnotmatch '^[0-9a-f]{40}$' -or $Version -notmatch '^\d+\.\d+\.\d+$') {
        throw 'Exact source commit and release version required.'
    }
    $manifest=[ordered]@{FormatVersion=1;Flavor='ordinary';Strict=$false;Commit=$Commit;Version=$Version;BuiltUtc=[DateTime]::UtcNow.ToString('o')}
    foreach($name in @('GmcSmeta.App.exe','GMC-Smeta-Next.dll','GmcSmeta.Core.dll')) {
        $file=Join-Path $Directory $name
        Assert-S01NotRedirected $file
        $manifest[$name]=Get-S01FileHash $file
    }
    foreach($name in @('GMC-Smeta-Next.deps.json','GMC-Smeta-Next.runtimeconfig.json')) {
        if(-not[IO.File]::Exists((Join-Path $Directory $name))){throw 'Incomplete application publish output.'}
    }
    Write-S01AtomicJson (Join-Path $Directory 'gmc-s01-build.json') $manifest
    return [pscustomobject]$manifest
}

function Get-S01Build([string]$InstallRoot,[string]$Directory) {
    $root=[IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
    $versions=Join-Path $root 'versions'
    $directory=[IO.Path]::GetFullPath($Directory).TrimEnd('\')
    if(-not [string]::Equals([IO.Path]::GetDirectoryName($directory),$versions,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Application must be in a direct version directory of this installation.'
    }
    foreach($path in @($root,$versions,$directory,(Join-Path $directory 'gmc-s01-build.json'))) {Assert-S01NotRedirected $path}
    $manifest=Read-S01Json (Join-Path $directory 'gmc-s01-build.json')
    if($manifest.FormatVersion -ne 1 -or $manifest.Flavor -cne 'ordinary' -or
        $manifest.Strict -isnot [bool] -or $manifest.Strict -ne $false -or
        $manifest.Commit -cnotmatch '^[0-9a-f]{40}$' -or $manifest.Version -notmatch '^\d+\.\d+\.\d+$') {
        throw 'Invalid or non-ordinary S-01 build manifest.'
    }
    foreach($name in @('GmcSmeta.App.exe','GMC-Smeta-Next.dll','GmcSmeta.Core.dll')) {
        $file=Join-Path $directory $name
        Assert-S01NotRedirected $file
        if($manifest.$name -cnotmatch '^[0-9A-F]{64}$' -or
            (Get-S01FileHash $file) -cne $manifest.$name) {
            throw 'S-01 application build integrity check failed.'
        }
    }
    foreach($name in @('GMC-Smeta-Next.deps.json','GMC-Smeta-Next.runtimeconfig.json')) {
        $file=Join-Path $directory $name
        if(-not[IO.File]::Exists($file)){throw 'Incomplete application publish output.'}
        Assert-S01NotRedirected $file
    }
    return [pscustomobject]@{FormatVersion=1;Directory=$directory;Exe=(Join-Path $directory 'GmcSmeta.App.exe');Commit=$manifest.Commit;Version=$manifest.Version}
}

function Get-S01Current([string]$InstallRoot) {
    $path=Join-Path $InstallRoot 'current-app.json'
    Assert-S01NotRedirected $path
    $pointer=Read-S01Json $path
    if($pointer.FormatVersion -ne 1){throw 'Unsupported S-01 application pointer.'}
    $build=Get-S01Build -InstallRoot $InstallRoot -Directory $pointer.Directory
    if($pointer.Commit -cne $build.Commit -or $pointer.Version -cne $build.Version -or $pointer.Exe -cne $build.Exe) {
        throw 'S-01 pointer does not match the complete verified build.'
    }
    return $build
}

function Publish-S01Current([string]$InstallRoot,[string]$Directory) {
    $publication=Enter-S01PublicationLock -InstallRoot $InstallRoot -Writer
    try {
    $build=Get-S01Build -InstallRoot $InstallRoot -Directory $Directory
    $current=Join-Path $InstallRoot 'current-app.json'
    if([IO.File]::Exists($current)) {
        $previous=Get-S01Current -InstallRoot $InstallRoot
        Write-S01AtomicJson (Join-Path $InstallRoot 'previous-app.json') $previous
    }
    Write-S01AtomicJson $current $build
    Remove-S01UnusedVersionsCore -InstallRoot $InstallRoot
    return $build
    } finally {$publication.Dispose()}
}

function Enter-S01PublicationLock([string]$InstallRoot,[switch]$Writer) {
    $path=Join-Path $InstallRoot 'publish.lock'
    for($attempt=0;$attempt -lt 50;$attempt++) {
        try {
            if($Writer){return [IO.File]::Open($path,'OpenOrCreate','ReadWrite','None')}
            return [IO.File]::Open($path,'Open','Read','Read')
        } catch [IO.IOException] {
            if($attempt -eq 49){throw}
            # Only wait for a competing launch/publication, never for a running app.
            Start-Sleep -Milliseconds 100
        }
    }
}

function Remove-S01OwnedDirectory([string]$InstallRoot,[string]$Directory) {
    $root=[IO.Path]::GetFullPath($InstallRoot).TrimEnd('\')
    $path=[IO.Path]::GetFullPath($Directory).TrimEnd('\')
    $parent=[IO.Path]::GetDirectoryName($path)
    $isVersion=[string]::Equals($parent,(Join-Path $root 'versions'),[StringComparison]::OrdinalIgnoreCase) -and
        [IO.File]::Exists((Join-Path $path 'gmc-s01-build.json'))
    $isWork=[string]::Equals($parent,(Join-Path $root 'builds'),[StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($path) -cmatch '^\d{8}_\d{6}_[0-9a-f]{8}$'
    $isLegacy=[string]::Equals($path,(Join-Path $root 'app'),[StringComparison]::OrdinalIgnoreCase)
    if(-not($isVersion -or $isWork -or $isLegacy)){throw 'Refusing deletion outside owned S01 version/build directories.'}
    # Check the resolved absolute boundary and refuse all nested junctions/symlinks.
    # Delete in this PowerShell process only, never pass enumerated paths to cmd.
    $pending=New-Object 'Collections.Generic.Stack[IO.FileSystemInfo]'
    $pending.Push((Get-Item -LiteralPath $path -Force))
    while($pending.Count -gt 0) {
        $item=$pending.Pop()
        if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Redirected cleanup path refused.'}
        if($item -is [IO.DirectoryInfo]) {
            foreach($child in $item.GetFileSystemInfos()){$pending.Push($child)}
        }
    }
    Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
}

function Remove-S01UnusedVersionsCore([string]$InstallRoot) {
    $current=Get-S01Current -InstallRoot $InstallRoot
    $active=New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $running=Join-Path $InstallRoot 'state\running'
    if(Test-Path -LiteralPath $running) {
        foreach($file in Get-ChildItem -LiteralPath $running -File -Filter '*.json') {
            $pin=Read-S01Json $file.FullName
            if(Get-Process -Id ([int]$pin.Pid) -ErrorAction SilentlyContinue) {
                [void]$active.Add([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($pin.Exe)))
            } else {Remove-Item -LiteralPath $file.FullName -Force}
        }
    }
    $candidates=@(Get-ChildItem -LiteralPath (Join-Path $InstallRoot 'versions') -Directory)
    $legacy=Join-Path $InstallRoot 'app'
    # The initial fixed-path launcher must be replaced before its baseline can go.
    if((Test-Path -LiteralPath $legacy) -and (Test-Path -LiteralPath (Join-Path $InstallRoot 'versioned-launcher-ready'))) {
        $candidates+=Get-Item -LiteralPath $legacy
    }
    foreach($candidate in $candidates) {
        if([string]::Equals($candidate.FullName,$current.Directory,[StringComparison]::OrdinalIgnoreCase) -or
            $active.Contains($candidate.FullName)){continue}
        $handles=New-Object 'Collections.Generic.List[IDisposable]'
        $busy=$false
        try {
            foreach($name in @('GmcSmeta.App.exe','GMC-Smeta-Next.dll','GmcSmeta.Core.dll')) {
                $binary=Join-Path $candidate.FullName $name
                if([IO.File]::Exists($binary)){$handles.Add([IO.File]::Open($binary,'Open','Read','None'))}
            }
        } catch [IO.IOException] {$busy=$true}
        finally {foreach($handle in $handles){$handle.Dispose()}}
        if($busy){continue}
        try {Remove-S01OwnedDirectory -InstallRoot $InstallRoot -Directory $candidate.FullName}
        catch {Write-Warning ('Old S01 directory retained for a later cleanup: '+$candidate.Name)}
    }
    $previousPath=Join-Path $InstallRoot 'previous-app.json'
    if([IO.File]::Exists($previousPath)) {
        $previous=Read-S01Json $previousPath
        if(-not[IO.Directory]::Exists($previous.Directory)){Remove-Item -LiteralPath $previousPath -Force}
    }
}

function Invoke-S01Cleanup([string]$InstallRoot) {
    $publication=Enter-S01PublicationLock -InstallRoot $InstallRoot -Writer
    try {Remove-S01UnusedVersionsCore -InstallRoot $InstallRoot} finally {$publication.Dispose()}
}

function Remove-S01OldBuildWork([string]$InstallRoot) {
    $builds=Join-Path $InstallRoot 'builds'
    if(-not(Test-Path -LiteralPath $builds)){return}
    foreach($directory in Get-ChildItem -LiteralPath $builds -Directory) {
        try {Remove-S01OwnedDirectory -InstallRoot $InstallRoot -Directory $directory.FullName}
        catch {Write-Warning ('Temporary S01 build directory retained: '+$directory.Name)}
    }
}
