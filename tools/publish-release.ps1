# Локальная публикация релиза C# в GitHub Releases.
# Нужна, когда GitHub Actions недоступен (лимит/оплата), но .NET 10 SDK есть.
# Ничего не пишет в SQL Server и не меняет рабочее дерево git, кроме создания тега.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,          # 0.1.0
    [string]$Repository = 'xBonkx/CsharpGMC',
    [string]$Notes,
    [string]$OfficeRuntimeBinding = $env:GMC_SMETA_OFFICE_RUNTIME_BINDING_PATH,
    [switch]$SkipTests,
    [switch]$Draft,
    [switch]$NewReleaseOnly
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$tag = if ($Version.StartsWith('v')) { $Version } else { "v$Version" }
$Version = $tag.TrimStart('v')

function Step([string]$text) { Write-Host $text -ForegroundColor Cyan }
function Fail([string]$text) { Write-Host $text -ForegroundColor Red; exit 1 }

function Get-GitHubToken {
    foreach ($name in 'GMC_SMETA_TOKEN', 'GITHUB_TOKEN', 'GH_TOKEN') {
        $value = [Environment]::GetEnvironmentVariable($name)
        if (-not [string]::IsNullOrWhiteSpace($value)) { return $value.Trim() }
    }
    if (Get-Command gh -ErrorAction SilentlyContinue) {
        $ghToken = & gh auth token --hostname github.com 2>$null
        if ($LASTEXITCODE -eq 0 -and $ghToken) { return "$ghToken".Trim() }
    }
    try {
        $input = "protocol=https`nhost=github.com`n`n"
        $output = $input | git credential fill 2>$null
        foreach ($line in ($output -split "`n")) {
            if ($line -match '^password=(.+)$') { return $Matches[1].Trim() }
        }
    } catch { }
    return $null
}

function Invoke-Api {
    param([string]$Method, [string]$Uri, $Body)
    $headers = @{
        Authorization          = "Bearer $script:token"
        'User-Agent'           = 'GMC-Smeta-Release'
        Accept                 = 'application/vnd.github+json'
        'X-GitHub-Api-Version' = '2022-11-28'
    }
    $parameters = @{ Method = $Method; Uri = $Uri; Headers = $headers; TimeoutSec = 120 }
    if ($null -ne $Body) {
        $parameters.Body = ($Body | ConvertTo-Json -Depth 5)
        $parameters.ContentType = 'application/json; charset=utf-8'
    }
    return Invoke-RestMethod @parameters
}

function Upload-Asset([long]$releaseId, [string]$file) {
    $name = [IO.Path]::GetFileName($file)
    $existing = Invoke-Api -Method Get -Uri "https://api.github.com/repos/$Repository/releases/$releaseId/assets?per_page=100"
    foreach ($asset in @($existing)) {
        if ($asset.name -eq $name) {
            Write-Host "  заменяю вложение $name"
            Invoke-Api -Method Delete -Uri "https://api.github.com/repos/$Repository/releases/assets/$($asset.id)" | Out-Null
        }
    }
    $size = [math]::Round((Get-Item -LiteralPath $file).Length / 1MB, 1)
    Write-Host "  загружаю $name ($size МБ)…"
    $url = "https://uploads.github.com/repos/$Repository/releases/$releaseId/assets?name=$([uri]::EscapeDataString($name))"
    $result = Invoke-WebRequest -UseBasicParsing -Method Post -Uri $url -InFile $file `
        -Headers @{ Authorization = "Bearer $script:token"; 'User-Agent' = 'GMC-Smeta-Release' } `
        -ContentType 'application/octet-stream' -TimeoutSec 900
    if ([int]$result.StatusCode -ne 201) {
        throw "GitHub не принял $name (HTTP $($result.StatusCode))."
    }
}

if (-not (Test-Path (Join-Path $repoRoot 'GmcSmeta.slnx'))) {
    Fail "Не найден репозиторий: $repoRoot"
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Fail 'Не найден dotnet — нужен .NET 10 SDK.'
}
if ([string]::IsNullOrWhiteSpace($OfficeRuntimeBinding) -or !(Test-Path -LiteralPath $OfficeRuntimeBinding -PathType Leaf)) {
    Fail 'Нужен экспорт утверждённой привязки S-01: -OfficeRuntimeBinding <путь> (один раз для выпуска).'
}
$OfficeRuntimeBinding = (Resolve-Path -LiteralPath $OfficeRuntimeBinding).Path
if ($tag -notmatch '^v\d+\.\d+\.\d+$') {
    Fail "Версия должна быть вида 0.1.0 (тег $tag не подходит)."
}

# All local releases must use the same safe, immutable draft-first route.
$NewReleaseOnly = $true
if ($SkipTests -and -not $Draft) { Fail 'Публичный выпуск без тестов запрещён.' }
# Always check the SQL contract before requesting credentials or building.
$schemaVersion = & (Join-Path $PSScriptRoot 'sql-migrations/Test-ReleaseSchema.ps1') -RepositoryRoot $repoRoot
$script:token = Get-GitHubToken
if (-not $script:token) {
    Fail 'Не найден токен GitHub: задайте GMC_SMETA_TOKEN или сохраните учётные данные git для github.com.'
}

$head = (git -C $repoRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $head -notmatch '^[0-9a-f]{40}$') { Fail 'Не удалось определить HEAD.' }
if ($NewReleaseOnly) {
    if ($Repository -ne 'xBonkx/CsharpGMC') { Fail 'Неверный репозиторий.' }
    if (git -C $repoRoot status --porcelain) { Fail 'Рабочая копия изменена.' }
    if ((git -C $repoRoot branch --show-current).Trim() -ne 'main') { Fail 'Выпуск только из main.' }
    if ((git -C $repoRoot rev-parse origin/main).Trim() -ne $head) { Fail 'HEAD отличается от origin/main.' }
    $remoteMain = git -C $repoRoot ls-remote origin refs/heads/main
    if ($LASTEXITCODE -ne 0 -or (($remoteMain -split '\s+')[0]) -ne $head) { Fail 'Серверный main изменился. Обновите исходники.' }
    $remoteTags = git -C $repoRoot ls-remote --tags origin "refs/tags/$tag"
    if ($LASTEXITCODE -ne 0) { Fail 'Не удалось проверить теги GitHub.' }
    if ($remoteTags -or (git -C $repoRoot tag -l $tag)) { Fail "Тег $tag уже существует." }
    # Check for drafts as well as published releases; never overwrite one.
    $page = 1
    do {
        $existing = @(Invoke-Api -Method Get -Uri "https://api.github.com/repos/$Repository/releases?per_page=100&page=$page")
        if ($existing | Where-Object { $_.tag_name -eq $tag }) { Fail "Релиз $tag уже существует (возможно черновик)." }
        $page++
    } while ($existing.Count -eq 100)
}
$work = Join-Path ([IO.Path]::GetTempPath()) ("gmc-release-" + $tag + "-" + [guid]::NewGuid().ToString('N'))
$out = Join-Path $work 'release'
New-Item -ItemType Directory -Path $out -Force | Out-Null
try {
    Push-Location $repoRoot
    Step "1/6  Сборка решения (Release)…"
    & dotnet build 'GmcSmeta.slnx' -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { Fail 'Сборка решения не удалась.' }

    if (-not $SkipTests) {
        Step '2/6  Офлайн-тесты (кроме сверок с локальной db\base.db)…'
        $filter = @(
            'FullyQualifiedName!~NavigationParityTests.AllThreeTrees_MatchActualPythonWidgets'
            'FullyQualifiedName!~ActsTests.ActBrowser_MatchesActualPythonRowsSourcesAndFilteredFooter'
            'FullyQualifiedName!~EstimateDisplayTests.DisplayStatistics_MatchPythonOnAll34Documents'
            'FullyQualifiedName!~WorkspaceTests.ObjectCardsAndTotals_MatchActualPythonPage'
            'FullyQualifiedName!~FinanceTests.Finance_MatchesPythonForEveryDocument'
        ) -join '&'
        & dotnet test 'tests\GmcSmeta.Core.Tests\GmcSmeta.Core.Tests.csproj' `
            -c Release --no-build --nologo --filter $filter
        if ($LASTEXITCODE -ne 0) { Fail 'Тесты не прошли — релиз не публикуется.' }
    } else {
        Step '2/6  Тесты пропущены (-SkipTests).'
    }

    Step "3–5/6  Единый автономный пакет и маленькие запускающие EXE…"
    & (Join-Path $PSScriptRoot 'Build-ReleasePackage.ps1') -Version $Version -SchemaVersion $schemaVersion `
        -WorkDirectory (Join-Path $work 'build') -OutputDirectory $out -OfficeRuntimeBinding $OfficeRuntimeBinding
    & (Join-Path $PSScriptRoot 'local-qa/Test-SingleReleasePackage.ps1') -PackageDirectory $out -OfficeRuntimeBinding $OfficeRuntimeBinding

}
finally {
    Pop-Location
}

Step "6/6  Публикация релиза $tag на GitHub…"
if ($NewReleaseOnly) {
    if ((git -C $repoRoot rev-parse HEAD).Trim() -ne $head -or (git -C $repoRoot status --porcelain)) {
        Fail 'Исходники изменились во время сборки. Релиз не опубликован.'
    }
    $body = if ($Notes) { $Notes } else { "ГМЦ-Смета C# $Version. Коммит: $head" }
    # Create an unpublished release first. GitHub creates the tag at target_commitish
    # on publishing. No public release is visible while files are uploading.
    $release = Invoke-Api -Method Post -Uri "https://api.github.com/repos/$Repository/releases" -Body @{
        tag_name = $tag
        target_commitish = $head
        name = "ГМЦ-Смета C# $tag"
        body = $body
        draft = $true
        prerelease = $false
    }
    try {
        foreach ($file in (Get-ChildItem $out -File | Sort-Object Name)) {
            Upload-Asset -releaseId $release.id -file $file.FullName
        }
        $assets = @(Invoke-Api -Method Get -Uri "https://api.github.com/repos/$Repository/releases/$($release.id)/assets?per_page=100")
        foreach ($file in (Get-ChildItem $out -File)) {
            $match = @($assets | Where-Object { $_.name -eq $file.Name -and $_.size -eq $file.Length -and $_.state -eq 'uploaded' })
            if ($match.Count -ne 1) { throw "Не подтверждена загрузка $($file.Name)." }
        }
        $remoteTags = git -C $repoRoot ls-remote --tags origin "refs/tags/$tag"
        if ($LASTEXITCODE -ne 0 -or $remoteTags) { throw "Тег $tag появился во время сборки." }
        if (-not $Draft) {
            if ((git -C $repoRoot rev-parse HEAD).Trim() -ne $head -or (git -C $repoRoot status --porcelain)) { throw 'Исходники изменились перед публикацией.' }
            $remoteMain = git -C $repoRoot ls-remote origin refs/heads/main
            if ($LASTEXITCODE -ne 0 -or (($remoteMain -split '\s+')[0]) -ne $head) { throw 'Серверный main изменился перед публикацией.' }
            $confirmedSchema = & (Join-Path $PSScriptRoot 'sql-migrations/Test-ReleaseSchema.ps1') -RepositoryRoot $repoRoot
            if ($confirmedSchema -ne $schemaVersion) { throw 'SQL-контракт изменился перед публикацией.' }
            $release = Invoke-Api -Method Patch -Uri "https://api.github.com/repos/$Repository/releases/$($release.id)" -Body @{
                draft = $false
                make_latest = 'true'
            }
            if ($release.draft) { throw 'GitHub не подтвердил публикацию.' }
        }
        Write-Host "Готово: $($release.html_url)"
        $resolvedWork = [IO.Path]::GetFullPath($work)
        $releaseTemp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
        if (!$resolvedWork.StartsWith($releaseTemp, [StringComparison]::OrdinalIgnoreCase) -or
            [IO.Path]::GetFileName($resolvedWork) -notlike 'gmc-release-v*') { throw 'Unsafe release cleanup path.' }
        Remove-Item -LiteralPath $resolvedWork -Recurse -Force -ErrorAction SilentlyContinue
        exit 0
    } catch {
        Write-Host "Выпуск не подтверждён. Проверьте черновик на GitHub: $($release.html_url)"
        Write-Host "Локальные артефакты: $out"
        throw
    }
}
