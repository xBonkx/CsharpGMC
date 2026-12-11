# Small fix for the exact original portable diagnostic; no installation or SQL.
param([Parameter(Mandatory=$true)][string]$BasePackage,[Parameter(Mandatory=$true)][string]$PublishedPilot,[Parameter(Mandatory=$true)][string]$OutputZip)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$stage=Join-Path $repo ('outputs/f61-fix-'+[guid]::NewGuid().ToString('N').Substring(0,8))
$fix=Join-Path $stage 'F61-Fix';New-Item -ItemType Directory -Path $fix -Force|Out-Null
foreach($name in @('Apply.cmd','Apply-F61Fix.ps1')){Copy-Item -LiteralPath (Join-Path $repo ('tools/f61-portable-fix/'+$name)) -Destination $fix}
$files=@()
foreach($relative in @('app/GmcSmeta.Core.dll','app/GmcSmeta.Pilot.E2E.dll','app/GmcSmeta.Pilot.E2E.exe','Run-F61.ps1','Report-F61.ps1','README.txt')) {
    $source=if($relative -like 'app/*'){Join-Path $PublishedPilot (Split-Path $relative -Leaf)}else{Join-Path $repo ('tools/f61-portable/'+$relative)}
    $dest=Join-Path $fix ('payload/'+$relative);New-Item -ItemType Directory -Force -Path (Split-Path $dest -Parent)|Out-Null
    if($relative -match '\.(ps1|txt)$'){[IO.File]::WriteAllText($dest,[IO.File]::ReadAllText($source),(New-Object Text.UTF8Encoding($true)))}else{Copy-Item -LiteralPath $source -Destination $dest}
    $files+=@{Path=$relative.Replace('/','\');Sha256=(Get-FileHash -LiteralPath $dest).Hash}
}
@{FormatVersion=1;BaseSource='52312930';BaseManifestSha256=(Get-FileHash -LiteralPath (Join-Path $BasePackage 'files.json')).Hash;Files=$files}|ConvertTo-Json -Depth 4|Set-Content (Join-Path $fix 'patch.json') -Encoding utf8
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage,[IO.Path]::GetFullPath($OutputZip),[IO.Compression.CompressionLevel]::Optimal,$false)
@{Archive=[IO.Path]::GetFullPath($OutputZip);Bytes=(Get-Item -LiteralPath $OutputZip).Length;Sha256=(Get-FileHash -LiteralPath $OutputZip).Hash;Stage=$stage}|ConvertTo-Json|Write-Output
