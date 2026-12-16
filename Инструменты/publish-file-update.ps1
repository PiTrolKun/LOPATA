param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [string]$MiniInstallerDirectory,
    [string]$LopatometDemoExe,
    [switch]$Publish,
    [switch]$ResumeDraft
)
$ErrorActionPreference = 'Stop'
$repo = 'PiTrolKun/LOPATA'
. (Join-Path $PSScriptRoot 'ReleaseNotesLinks.ps1')
function Invoke-UpdateGitHub {
    param([string[]]$Arguments)
    $result = & gh @Arguments
    if ($LASTEXITCODE -ne 0) { throw "GitHub command failed: $($Arguments[0])" }
    return $result
}
$folder = (Resolve-Path -LiteralPath $PackageDirectory).Path
$receipt = Get-Content -LiteralPath (Join-Path $folder 'file-update.build.json') -Raw | ConvertFrom-Json
if ($receipt.standBuild) { throw 'An isolated stand bundle must never be published.' }
$manifestPath = Join-Path $folder 'lopata-files.json'
if ($receipt.schemaVersion -ne 1 -or $receipt.sourceDirty -ne $false -or
    $receipt.version -notmatch '^\d+\.\d+\.\d+(-beta)?$' -or $receipt.sourceCommit -notmatch '^[a-f0-9]{40}$' -or
    (Get-FileHash -LiteralPath $manifestPath).Hash.ToLowerInvariant() -ne $receipt.manifestSha256) {
    throw 'A file update must come from clean committed sources and an unchanged signed build.'
}
$bundle = & (Join-Path $PSScriptRoot 'get-update-bundle.ps1') -ManifestPath $manifestPath -Version $receipt.version -SourceCommit $receipt.sourceCommit
foreach ($required in @('Updater/LOPATA.Updater.exe', 'Licenses/installer.txt', 'Licenses/installer-receipt.json', 'Installer/bootstrap-v1.txt')) {
    if (@($bundle.Manifest.files | Where-Object { $_.root -eq 'app' -and $_.path -eq $required }).Count -ne 1) {
        throw "The release cannot support a fresh mini installation: $required"
    }
}
$assets = @($bundle.Assets)
$engineAssets = & (Join-Path $PSScriptRoot 'get-engine-set-release-assets.ps1') -PackageDirectory $folder `
    -Receipt $receipt -TransitionManifest $bundle.Manifest
$assets = @($assets + @($engineAssets.Assets) | Sort-Object -Unique)
$reusedPackages = @(@($bundle.Reused) + @($engineAssets.Reused) | Sort-Object url -Unique)
if ($MiniInstallerDirectory) {
    $miniFolder = (Resolve-Path -LiteralPath $MiniInstallerDirectory).Path
    $mini = Get-Content -LiteralPath (Join-Path $miniFolder 'mini-installer.build.json') -Raw | ConvertFrom-Json
    $miniExe = Get-Item -LiteralPath (Join-Path $miniFolder 'LOPATA_Setup.exe')
    if ($mini.schemaVersion -ne 1 -or $mini.bootstrapProtocol -ne 1 -or $mini.standBuild -ne $false -or
        $mini.sourceDirty -ne $false -or $mini.sourceCommit -ne $receipt.sourceCommit -or
        $mini.fileName -ne $miniExe.Name -or $mini.size -ne $miniExe.Length -or $miniExe.Length -gt 10000000 -or
        $mini.sha256 -ne (Get-FileHash -LiteralPath $miniExe.FullName).Hash.ToLowerInvariant()) {
        throw 'The mini installer must be a verified clean production build from the release source commit.'
    }
    $assets += $miniExe.FullName
    $assets += Join-Path $miniFolder 'mini-installer.build.json'
}
if ($LopatometDemoExe) {
    $demo = Get-Item -LiteralPath (Resolve-Path -LiteralPath $LopatometDemoExe).Path
    $demoName = 'LOPATA-Lopatomet-Demo.exe'
    $entries = @($bundle.Manifest.files | Where-Object { $_.root -eq 'app' -and $_.path -eq "Examples/ThrowingGames/$demoName" })
    if ($demo.PSIsContainer -or $demo.Name -cne $demoName -or $entries.Count -ne 1 -or
        $demo.Length -ne $entries[0].size -or
        (Get-FileHash -LiteralPath $demo.FullName).Hash.ToLowerInvariant() -ne $entries[0].sha256) {
        throw 'The demo attachment must be the same executable as the signed application payload.'
    }
    $assets += $demo.FullName
}
$version = $receipt.version; $tag = "v$version"
$notes = @($bundle.Manifest.notes | Where-Object version -eq $version)
if ($notes.Count -ne 1) { throw 'Current release notes are missing.' }
$releaseNotes = Convert-ReleaseTaskLinks -Text $notes[0].text -Repository $repo -Tag $tag
if ($releaseNotes.Text -cne $notes[0].text) {
    throw 'Текст подписанного обновления содержит некорректную ссылку «Принятое ТЗ». Подготовьте манифест с адресом по тегу выпуска.'
}
$notesPath = Join-Path $folder 'release-notes.md'
[IO.File]::WriteAllText($notesPath, $releaseNotes.Text, [Text.UTF8Encoding]::new($false))
$releases = Invoke-UpdateGitHub @('api', "repos/$repo/releases?per_page=100", '--paginate', '--slurp') |
    Out-String | ConvertFrom-Json | ForEach-Object { $_ } | ForEach-Object { $_ }
$existing = $releases | Where-Object tag_name -eq $tag | Select-Object -First 1
if ($existing -and (!$ResumeDraft -or !$existing.draft)) { throw 'The version already exists; only an explicitly resumed draft may be continued.' }
if ($ResumeDraft -and (!$existing -or $existing.target_commitish -ne $receipt.sourceCommit)) { throw 'The draft does not match the source commit.' }
Write-Host "File update ${version}: $($assets.Count) assets; source $($receipt.sourceCommit)"
if (!$Publish) { Write-Host 'Preview only. No GitHub changes.'; return }
$commit = Invoke-UpdateGitHub @('api', "repos/$repo/commits/$($receipt.sourceCommit)", '--jq', '.sha')
if ($commit -ne $receipt.sourceCommit) { throw 'The exact source commit must be available on GitHub.' }
$linkChecks = @{
    Repository = $repo; Tag = $tag; SourceCommit = $receipt.sourceCommit; Links = $releaseNotes.Links
    GitHub = { param([string[]]$Arguments) Invoke-UpdateGitHub $Arguments }
}
Assert-ReleaseTaskTargets @linkChecks
$verifiedReleases = @{}
foreach ($package in $reusedPackages) {
    $oldTag = ([uri]$package.url).Segments[-2].TrimEnd('/')
    if (!$verifiedReleases.ContainsKey($oldTag)) {
        $verifiedReleases[$oldTag] = Invoke-UpdateGitHub @('api', "repos/$repo/releases/tags/$oldTag") | Out-String | ConvertFrom-Json
    }
    $release = $verifiedReleases[$oldTag]
    $asset = @($release.assets | Where-Object name -eq $package.id)
    if ($release.draft -or $asset.Count -ne 1 -or $asset[0].size -ne $package.size -or $asset[0].digest -ne "sha256:$($package.sha256)") {
        throw "Referenced package is unavailable: $($package.id)"
    }
}
if (!$existing) {
    $create = @('release', 'create', $tag, '--repo', $repo, '--target', $receipt.sourceCommit,
        '--title', "LOPATA $version", '--notes-file', $notesPath, '--draft')
    if ($version.EndsWith('-beta')) { $create += '--prerelease' }
    Invoke-UpdateGitHub $create
}
$id = Invoke-UpdateGitHub @('release', 'view', $tag, '--repo', $repo, '--json', 'databaseId', '--jq', '.databaseId')
if ($id -notmatch '^\d+$') { throw 'Cannot identify the draft.' }
$draft = Invoke-UpdateGitHub @('api', "repos/$repo/releases/$id") | Out-String | ConvertFrom-Json
foreach ($path in $assets) {
    $name = [IO.Path]::GetFileName($path)
    $asset = @($draft.assets | Where-Object name -eq $name)
    if ($asset.Count) {
        if ($asset.Count -ne 1 -or $asset[0].digest -ne ('sha256:' + (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant())) {
            throw "Draft contains a different asset: $name. No overwrite performed."
        }
    }
    else { Invoke-UpdateGitHub @('release', 'upload', $tag, $path, '--repo', $repo) }
}
$draft = Invoke-UpdateGitHub @('api', "repos/$repo/releases/$id") | Out-String | ConvertFrom-Json
foreach ($path in $assets) {
    $file = Get-Item -LiteralPath $path
    $asset = @($draft.assets | Where-Object name -eq $file.Name)
    if ($asset.Count -ne 1 -or $asset[0].size -ne $file.Length -or
        $asset[0].digest -ne ('sha256:' + (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant())) {
        throw "Upload verification failed: $($file.Name). The release remains a draft."
    }
}
Assert-ReleaseTaskDraft -Draft $draft -Tag $tag -SourceCommit $receipt.sourceCommit -Notes $releaseNotes
Invoke-UpdateGitHub @('release', 'edit', $tag, '--repo', $repo, '--draft=false')
Assert-PublishedReleaseTaskLinks @linkChecks
Write-Host "Published: https://github.com/$repo/releases/tag/$tag"
# Never remove old releases or packages: retained manifests can still reference them.
