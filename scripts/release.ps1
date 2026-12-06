# Reserve one Git tag for the merged commit; publish only a complete verified draft.
[CmdletBinding()]
param(
    [ValidateSet('prepare', 'publish')][string]$Action,
    [string]$Repository = $env:GITHUB_REPOSITORY,
    [string]$ReleaseTag = $env:RELEASE_TAG,
    [string]$Source = $env:SOURCE_SHA,
    [string]$Assets = $env:CLI_OUTPUT
)

. "$PSScriptRoot/version.ps1"
$script:releaseRids = @('osx-arm64', 'linux-x64', 'linux-arm64', 'win-arm64')

function Invoke-CliRelease {
    if (-not $Repository) { throw 'GITHUB_REPOSITORY is required for release operations.' }
    Assert-FullHistory
    Invoke-Git fetch origin --tags | Write-Host
    if ($Action -eq 'prepare') { Prepare-Release; return }
    if ($Action -ne 'publish') { throw 'Choose prepare or publish.' }
    if ((Invoke-Git rev-parse HEAD) -ne $Source) { throw 'Publish checkout does not match the prepared source SHA.' }
    Assert-ReleaseTag $ReleaseTag $Source
    Publish-Release
}

function Prepare-Release {
    $sourceSha = Read-MainPushSource
    if ((Invoke-Git rev-parse HEAD) -cne $sourceSha) { throw 'Checkout does not match the exact main push SHA.' }
    if (Invoke-Git status --porcelain) { throw 'Release preparation requires a clean checkout.' }
    Assert-MainAncestor $sourceSha
    $tags = @(Get-CliTags | Where-Object { (Invoke-Git rev-parse "refs/tags/$_^{commit}") -eq $sourceSha })
    if ($tags.Count -gt 1) { throw 'Multiple CLI version tags at this source SHA; reservation is ambiguous.' }
    $tag = $tags | Select-Object -First 1
    if (-not $tag) {
        $labels = @(Get-MergedPullRequest $sourceSha | ForEach-Object { $_.labels } | ForEach-Object { $_.name })
        if ($labels -contains 'release:major') { throw 'Major releases require a separate explicit operator request or approval; automatic X increments are disabled.' }
        $bump = 'minor'
        if ($labels -contains 'release:patch') { $bump = 'patch' }
        $tag = Get-NextCliTag $bump
        Invoke-Gh api "repos/$Repository/git/refs" --method POST -f "ref=refs/tags/$tag" -f "sha=$sourceSha" | Write-Host
        Invoke-Git fetch origin --tags | Write-Host
    }
    Assert-ReleaseTag $tag $sourceSha
    Write-Host "Prepared $tag at $sourceSha"
    if ($env:GITHUB_OUTPUT) {
        Add-Content $env:GITHUB_OUTPUT "tag=$tag" -Encoding utf8
        Add-Content $env:GITHUB_OUTPUT "source_sha=$sourceSha" -Encoding utf8
    }
}

function Publish-Release {
    if (-not $Assets) { throw 'CLI_OUTPUT must name the downloaded release asset directory.' }
    Assert-AssetSet $Assets
    $release = Find-Release $ReleaseTag
    if ($release -and -not $release.draft) {
        Assert-RemoteAssets $release
        Write-Host "Already published $ReleaseTag; immutable assets and latest remain unchanged."
        return
    }
    if (-not $release) {
        # Draft discovery can lag behind creation; retain the returned identity.
        $create = @('api', "repos/$Repository/releases", '--method', 'POST',
            '-f', "tag_name=$ReleaseTag", '-f', "target_commitish=$Source", '-f', "name=$ReleaseTag",
            '-F', 'draft=true', '-F', 'generate_release_notes=true')
        $release = Invoke-Gh @create | ConvertFrom-Json
    }
    if (-not $release.draft) { throw 'Asset replacement is permitted only for an unpublished draft.' }
    $files = @(Get-ExpectedAssetNames | ForEach-Object { Join-Path $Assets $_ })
    Invoke-Gh release upload $ReleaseTag --repo $Repository @files --clobber | Write-Host
    Assert-RemoteAssets (Get-Release $release.id)
    $latest = Test-LatestDescendant
    Invoke-Gh release edit $ReleaseTag --repo $Repository --draft=false "--latest=$($latest.ToString().ToLowerInvariant())" | Write-Host
    $published = Get-Release $release.id
    if ($published.draft) { throw 'Release remained draft after publication.' }
    Write-Host "Published $ReleaseTag at $Source (latest=$latest)."
}

function Read-MainPushSource {
    if (-not $env:GITHUB_EVENT_PATH) { throw 'GITHUB_EVENT_PATH must identify the main push event.' }
    $event = Get-Content $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
    if ($env:GITHUB_EVENT_NAME -cne 'push' -or $event.ref -cne 'refs/heads/main' -or
        $event.forced -ne $false -or $event.deleted -ne $false -or $event.repository.full_name -cne $Repository) {
        throw 'Only a non-forced push to this repository main may reserve a release.'
    }
    if ($event.after -cnotmatch '^[0-9a-f]{40}$' -or $event.after -cne $env:GITHUB_SHA) {
        throw 'The push SHA must match the GitHub workflow SHA.'
    }
    return $event.after
}

function Get-MergedPullRequest {
    param([string]$Commit)
    $pages = Invoke-Gh api "repos/$Repository/commits/$Commit/pulls" --paginate --slurp | ConvertFrom-Json
    $matches = @($pages | ForEach-Object { $_ } | Where-Object {
        $_.merge_commit_sha -ceq $Commit -and $_.merged_at -and
        $_.base.ref -ceq 'main' -and $_.base.repo.full_name -ceq $Repository
    })
    if ($matches.Count -ne 1) { throw 'Release source must match exactly one merged PR into this repository main.' }
    return $matches[0]
}

function Assert-MainAncestor {
    param([string]$Commit)
    & git -C $script:repositoryRoot merge-base --is-ancestor $Commit origin/main
    if ($LASTEXITCODE -ne 0) { throw 'Release source is not on fetched origin/main.' }
}

function Get-ExpectedAssetNames {
    foreach ($runtime in $script:releaseRids) { "forge-$runtime.zip"; "forge-$runtime.zip.sha256" }
}

function Assert-AssetSet {
    param([string]$Directory)
    $expected = @(Get-ExpectedAssetNames | Sort-Object)
    $actual = @(Get-ChildItem $Directory -File -Filter '*.zip*' | Select-Object -ExpandProperty Name | Sort-Object)
    if (($actual -join ',') -ne ($expected -join ',')) { throw 'Release requires exactly four platform ZIPs and their four checksums.' }
    foreach ($runtime in $script:releaseRids) {
        $name = "forge-$runtime.zip"
        $checksum = (Get-Content (Join-Path $Directory "$name.sha256") -Raw).Trim()
        $hash = (Get-FileHash (Join-Path $Directory $name) -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($checksum -cne "$hash  $name") { throw "Checksum mismatch for $name." }
    }
}

function Assert-RemoteAssets {
    param($Release)
    $expected = @(Get-ExpectedAssetNames | Sort-Object)
    $actual = @($Release.assets | ForEach-Object { $_.name } | Sort-Object)
    if (($actual -join ',') -ne ($expected -join ',')) { throw 'Remote release asset set is incomplete or unexpected.' }
    $temporary = Join-Path ([IO.Path]::GetTempPath()) "forge-release-$([guid]::NewGuid())"
    New-Item -ItemType Directory $temporary | Out-Null
    try {
        Invoke-Gh release download $ReleaseTag --repo $Repository --pattern 'forge-*.zip*' --dir $temporary | Write-Host
        Assert-AssetSet $temporary
    } finally { Remove-Item $temporary -Recurse -Force }
}

function Find-Release {
    param([string]$Tag)
    $pages = Invoke-Gh api "repos/$Repository/releases?per_page=100" --paginate --slurp | ConvertFrom-Json
    return $pages | ForEach-Object { $_ } | Where-Object { $_.tag_name -ceq $Tag } | Select-Object -First 1
}

function Get-Release {
    param([long]$Id)
    return Invoke-Gh api "repos/$Repository/releases/$Id" | ConvertFrom-Json
}

function Test-LatestDescendant {
    $latest = Invoke-Gh api "repos/$Repository/releases/latest" | ConvertFrom-Json
    $latestSource = Invoke-Git rev-parse "refs/tags/$($latest.tag_name)^{commit}"
    & git -C $script:repositoryRoot merge-base --is-ancestor $latestSource $Source
    $code = $LASTEXITCODE
    if ($code -gt 1) { throw 'Cannot compare current latest release ancestry.' }
    return $code -eq 0
}

function Invoke-Gh {
    $output = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "gh operation failed ($LASTEXITCODE)." }
    return ($output -join "`n").Trim()
}

Invoke-CliRelease
