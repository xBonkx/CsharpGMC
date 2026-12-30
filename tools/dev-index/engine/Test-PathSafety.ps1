# Windows-only smoke: both ends of this junction are empty, expendable test directories.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$dll = Join-Path $PSScriptRoot 'bin/Release/net10.0/GmcSmeta.DevIndex.dll'
if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw 'Build the Release dev-index engine first.' }
$base = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'obj'))
$fixture = Join-Path $base ('path-test-' + [Guid]::NewGuid().ToString('N'))
$empty = Join-Path $fixture 'empty'
$link = Join-Path $fixture 'link'
try {
    [IO.Directory]::CreateDirectory($empty) | Out-Null
    New-Item -ItemType Junction -Path $link -Target $empty | Out-Null
    foreach ($case in @(
        @{ Repo=$link; Out=(Join-Path $fixture 'not-written.json') },
        @{ Repo=$empty; Out=(Join-Path $link 'not-written.json') }
    )) {
        $message = (& dotnet $dll build --repo $case.Repo --out $case.Out 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 1 -or $message -notmatch 'Reparse points' -or (Test-Path -LiteralPath $case.Out)) {
            throw "Expected a fail-closed reparse refusal: $message"
        }
    }
    'PASS: input and output junctions refused before Git or write.'
} finally {
    # Never recursively remove a junction or a computed directory.
    if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link,$false) }
    if ([IO.Directory]::Exists($empty)) { [IO.Directory]::Delete($empty,$false) }
    if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture,$false) }
}