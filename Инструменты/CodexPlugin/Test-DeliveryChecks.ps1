# No build, agent launch, Codex installation, signing keys or network needed.
[CmdletBinding()]
param([string]$WorkRoot = [IO.Path]::GetTempPath())
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DeliveryFiles.ps1')
. (Join-Path $PSScriptRoot 'CompareDelivery.ps1')
. (Join-Path $PSScriptRoot 'FileUpdate.ps1')
$root = [IO.Path]::GetFullPath($WorkRoot)
$fixture = Join-Path $root ('codex-fixture-' + [guid]::NewGuid().ToString('N'))
$initial = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'confirmed.json'))
$baseline = Join-Path $fixture 'checked.json'
$reviewPath = Join-Path $fixture 'reviewed.json'
$app = Join-Path $fixture 'ЛОПАТА 1'
$market = Join-Path $fixture 'Marketplace'
$checks = [Collections.Generic.List[string]]::new()

function Assert-Check([bool]$Condition, [string]$Name) {
    if (!$Condition) { throw "Failed: $Name" }
    $checks.Add($Name)
}

function Write-FixtureFile($Root, $Relative, $Content) {
    $path = Join-Path $Root $Relative
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
    [IO.File]::WriteAllText($path,$Content)
}

function Write-FixtureManifest($Name, $Document) {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Document | ConvertTo-Json -Depth 10))
    Write-FixtureFile $fixture $Name (@{payload=[Convert]::ToBase64String($bytes)} | ConvertTo-Json)
}

function New-Fixture([string[]]$Fault = @()) {
    $snapshot = $initial | ConvertFrom-Json -AsHashtable
    $snapshot.files = [ordered]@{}
    $snapshot.settings = [ordered]@{}
    $snapshot.skills = [ordered]@{}
    $manifests = Get-ManifestContract $snapshot.version
    $manifests[$pluginFile].description = $manifests[$pluginFile].interface.shortDescription = 'Fixture'
    $server = $manifests[$serverFile].mcpServers.lopata
    $server.command = Join-Path $app 'Lopata.Agent.exe'
    if ('path' -in $Fault) { $manifests[$marketFile].plugins[0].source.path = '../other' }
    if ('args' -in $Fault) { $server.args = @() }
    if ('command' -in $Fault) { $server.command = 'C:\private-path\Lopata.Agent.exe' }
    if ('rights' -in $Fault) { $manifests[$marketFile].plugins[0].policy.authentication = 'ON_USE' }
    if ('secret' -in $Fault) { $server.env = @{TOKEN='secret-never-written-to-report'} }
    if ('description' -in $Fault) { $manifests[$pluginFile].description = $manifests[$pluginFile].interface.shortDescription = 'New text' }
    if ('tool' -in $Fault) { $snapshot.tools.Remove('project_create') }
    if ('extra' -in $Fault) { $snapshot.tools['shell_exec'] = $snapshot.tools.lopata_info }
    if ('dev' -in $Fault) { $snapshot.tools['dev_control'] = $snapshot.tools.lopata_info }
    if ('schema' -in $Fault) { $snapshot.tools.project_create.schema.properties.Remove('data') }
    if ('wording' -in $Fault) { $snapshot.tools.project_create.digest = '1' * 64 }
    if ('version' -in $Fault) { $snapshot.version = $manifests[$pluginFile].version = '9.99.999-beta' }
    if ('scenario' -in $Fault) { $snapshot.projects.Remove('song_clip') }
    if ('newDraft' -in $Fault) {
        $snapshot.projects['draft_fixture'] = @{
            schema=[ordered]@{type='object';properties=@{title=@{type='string'}}}
            digest='2' * 64
        }
        if ('anotherField' -in $Fault) { $snapshot.projects.draft_fixture.schema.properties.path=@{type='string'} }
    }
    if ('option' -in $Fault) { $snapshot.projects.shorts.schema.properties.testOption = @{type='boolean'} }
    if ('different' -in $Fault) { $snapshot.projects.shorts.schema.properties.testOption = @{type='string'} }
    if ('deleteField' -in $Fault) { $snapshot.projects.shorts.schema.properties.Remove('prompt') }
    if ('operation' -in $Fault) { $snapshot.operations['throwing_games/fixture'] = $true }
    if ('extraOperation' -in $Fault) { $snapshot.operations['throwing_games/other'] = $true }
    foreach ($file in $manifests.Keys) {
        Write-FixtureFile $market $file ($manifests[$file] | ConvertTo-Json -Depth 10)
    }
    if ('json' -in $Fault) { Write-FixtureFile $market $pluginFile '{"name":' }
    $skill = "---`nname: lopata`ndescription: Check`n---`nUse lopata_info."
    $icon = if ('icon' -in $Fault) { 'Replacement icon' } else { 'Fixture icon' }
    Write-FixtureFile $app 'AIHub.dll' 'Fixture DLL'
    Write-FixtureFile $app 'Lopata.Agent.exe' 'Fixture agent'
    Write-FixtureFile $app 'Assets/ExternalAgents/SKILL.md' $skill
    Write-FixtureFile $app 'Assets/ExternalAgents/emblem.png' $icon
    Write-FixtureFile $market $iconFile $icon
    Write-FixtureFile $market $skillFile $skill
    if ('skill' -in $Fault) { Remove-Item -LiteralPath (Join-Path $market $skillFile) }
    if ('stale' -in $Fault) { Write-FixtureFile $market $skillFile 'Old instruction' }
    $issues = [Collections.Generic.List[string]]::new()
    Read-DeliveryFiles $app $market $null $snapshot $issues
    return New-DeliveryReport $snapshot $issues $baseline $reviewPath
}

try {
    New-Item -ItemType Directory -Path $fixture | Out-Null
    $first = New-Fixture
    Assert-Check (!$first.blocked -and $first.notChecked.Count -eq 2) 'no previous release'
    $first.candidate | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $baseline -Encoding utf8
    $same = New-Fixture
    Assert-Check (!$same.blocked -and !$same.changes.Count) 'identical'
    $app = Join-Path $fixture 'Вторая установка'
    $moved = New-Fixture
    Assert-Check (!$moved.blocked -and !$moved.warnings.Count -and $moved.changes[0].action -eq 'info') 'relocation'
    foreach ($test in @(
        @('skill','SKILL.md missing'), @('path','source.path'), @('args','lopata.args'),
        @('rights','policy.authentication'), @('command','lopata.command'), @('json','plugin.json invalid JSON'),
        @('secret','unexpected field'), @('stale','differs from app'), @('extra','permission review'),
        @('tool','project_create'), @('dev','dev_control forbidden'), @('schema','input schema'), @('scenario','song_clip removed')
    )) {
        $result = New-Fixture $test[0]
        Assert-Check ($result.blocked -and ($result.issues -join ' ').Contains($test[1])) $test[0]
    }
    foreach ($test in 'description','icon','wording','version') {
        $result = New-Fixture $test
        Assert-Check (!$result.blocked -and $result.warnings.Count) "$test change is a warning"
    }
    $result = New-Fixture @('skill','args','rights','json','secret','command')
    foreach ($message in 'SKILL.md missing','lopata.args','authentication','invalid JSON','unexpected field','lopata.command') {
        Assert-Check (($result.issues -join ' ').Contains($message)) "combined: $message"
    }
    $serialized = $result | ConvertTo-Json -Depth 100
    Assert-Check ($serialized -notmatch 'private-path|secret-never-written-to-report|[A-Za-z]:\\') 'privacy'

    $pending = New-Fixture @('version','option','operation')
    Assert-Check ($pending.blocked -and $pending.issues.Count -eq 2) 'new fields and preparation require review'
    $review = [ordered]@{
        from=$first.candidate.version; to=$pending.candidate.version
        projects=@{shorts=@{
            before=Get-DeliveryDigest $first.candidate.projects.shorts.schema
            after=Get-DeliveryDigest $pending.candidate.projects.shorts.schema
            reason='fixture option'
        }}
        operations=@{'throwing_games/fixture'=@{
            before=Get-DeliveryDigest ([ordered]@{name='throwing_games/fixture';present=$false})
            after=Get-DeliveryDigest ([ordered]@{name='throwing_games/fixture';present=$true})
            reason='fixture operation'
        }}
    }
    $review | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reviewPath -Encoding utf8
    $approved = New-Fixture @('version','option','operation')
    Assert-Check (!$approved.blocked -and @($approved.changes | Where-Object action -eq 'reviewed').Count -eq 2) 'exact reviewed transition'
    Assert-Check (New-Fixture @('option','operation')).blocked 'wrong destination version'
    Assert-Check (New-Fixture @('version','option')).blocked 'missing reviewed action'
    Assert-Check (New-Fixture @('version','different','operation')).blocked 'different new field'
    Assert-Check (New-Fixture @('version','option','operation','extraOperation')).blocked 'unreviewed adjacent operation'
    Assert-Check (New-Fixture @('version','option','operation','rights')).blocked 'review does not cover permissions'
    $review.from = '8.8.8-beta'
    $review | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reviewPath -Encoding utf8
    Assert-Check (New-Fixture @('version','option','operation')).blocked 'wrong predecessor version'
    $review.from = $first.candidate.version
    $review.projects.shorts.before = '0' * 64
    $review | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reviewPath -Encoding utf8
    Assert-Check (New-Fixture @('version','option','operation')).blocked 'wrong predecessor schema digest'
    $removed = New-Fixture @('version','deleteField','operation')
    $review.projects.shorts.before = Get-DeliveryDigest $first.candidate.projects.shorts.schema
    $review.projects.shorts.after = Get-DeliveryDigest $removed.candidate.projects.shorts.schema
    $review | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reviewPath -Encoding utf8
    Assert-Check (New-Fixture @('version','deleteField','operation')).blocked 'property deletion cannot be approved by digest'
    $draft = New-Fixture @('version','newDraft')
    Assert-Check $draft.blocked 'a new project requires review'
    $grant = @{
        before=Get-DeliveryDigest ([ordered]@{name='draft_fixture';present=$false})
        after=Get-DeliveryDigest $draft.candidate.projects.draft_fixture.schema
        reason='only title permitted for fixture'
    }
    $review.projects = @{draft_fixture=$grant}
    $review.operations = @{}
    $review | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reviewPath -Encoding utf8
    Assert-Check (!(New-Fixture @('version','newDraft')).blocked) 'reviewed project with exact schema'
    Assert-Check (New-Fixture @('version','newDraft','anotherField')).blocked 'unexpected input on new project'
    Assert-Check (New-Fixture @('version','newDraft','extraOperation')).blocked 'no transitive operation grants'
    Assert-Check (New-Fixture @('version','newDraft','extra')).blocked 'no transitive tool grants'
    Assert-Check (New-Fixture @('newDraft')).blocked 'new draft limited to exact version'
    $grant.reason = ''
    $review | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $reviewPath -Encoding utf8
    Assert-Check (New-Fixture @('version','newDraft')).blocked 'explanation required for new draft'
    Write-FixtureFile $fixture 'checked.json' '{'
    $result = New-Fixture 'args'
    Assert-Check ($result.blocked -and $result.previousIssues.Count -and $result.issues.Count) 'malformed predecessor retains candidate checks'

    # This fixture is a tiny file-update package, not a second plugin format.
    $id = 'pkg-' + ('a' * 64) + '.zip'
    $manifest = @{ version=$first.candidate.version; files=@() }
    $zip = [IO.Compression.ZipFile]::Open((Join-Path $fixture $id), [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($key in $first.candidate.files.Keys) {
            if ($key -notlike 'app/*') { continue }
            $item = $first.candidate.files[$key]
            $path = $key.Substring(4)
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $fixture "ЛОПАТА 1/$path"), $key)
            $manifest.files += @{root='app'; path=$path; size=$item.size; sha256=$item.sha256; package=$id}
        }
    }
    finally { $zip.Dispose() }
    $failures = [Collections.Generic.List[string]]::new()
    Test-DeliveryPackages $manifest $first.candidate $fixture $failures
    Assert-Check (!$failures.Count) 'matching update'
    $reportPath = Join-Path $fixture 'report.json'
    $first | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $reportPath -Encoding utf8
    Write-FixtureManifest 'lopata-files.json' $manifest
    Write-FixtureManifest 'lopata-fresh-files.json' $manifest
    Assert-CodexFileUpdate $reportPath $fixture
    $saved = [IO.File]::ReadAllText($reportPath) | ConvertFrom-Json -AsHashtable
    Assert-Check (!$saved.blocked -and $saved.fileUpdate.Count -eq 2) 'fresh and transition packages'
    $manifest.files[0].sha256 = '0' * 64
    $manifest.files[1].package = 'pkg-' + ('b' * 64) + '.zip'
    Test-DeliveryPackages $manifest $first.candidate $fixture $failures
    Assert-Check ($failures.Count -eq 2) 'wrong update hash and missing package'
    Write-FixtureManifest 'lopata-fresh-files.json' $manifest
    $rejected = $false
    try { Assert-CodexFileUpdate $reportPath $fixture }
    catch { $rejected = $_.Exception.Message -like 'Codex plugin differs*' }
    $saved = [IO.File]::ReadAllText($reportPath) | ConvertFrom-Json -AsHashtable
    Assert-Check ($rejected -and $saved.blocked -and $saved.issues.Count -eq 2 -and
        $saved.fileUpdate['lopata-files.json'] -eq 'matched' -and $saved.fileUpdate['lopata-fresh-files.json'] -eq 'blocked') 'blocked after packaging'
    Write-Host "Codex delivery checks passed: $($checks.Count)"
}
finally {
    $actual = (Resolve-Path -LiteralPath $fixture).Path
    if ((Split-Path -Parent $actual) -ine [IO.Path]::TrimEndingDirectorySeparator($root) -or
        (Split-Path -Leaf $actual) -cnotmatch '^codex-fixture-[a-f0-9]{32}$' -or
        ([IO.File]::GetAttributes($actual) -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected fixture path' }
    Remove-Item -LiteralPath $actual -Recurse -Force
}
