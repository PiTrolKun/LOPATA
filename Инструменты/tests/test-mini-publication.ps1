$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$scratch = Join-Path $root ('_tmp/mini-publish-mock-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'Инструменты/publish-file-update.ps1') -Destination $scratch
Copy-Item -LiteralPath (Join-Path $root 'Инструменты/get-engine-set-release-assets.ps1') -Destination $scratch
Copy-Item -LiteralPath (Join-Path $root 'Инструменты/ReleaseNotesLinks.ps1') -Destination $scratch
. (Join-Path $scratch 'ReleaseNotesLinks.ps1')
# Test-only verified-bundle adapter. Crypto and ZIP validation are covered by C# tests;
# every GitHub call below is intercepted, so this fixture cannot publish anything.
@'
param($ManifestPath,$Version,$SourceCommit)
$text = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'mock-notes.md') -Raw
[pscustomobject]@{Manifest=[pscustomobject]@{notes=@([pscustomobject]@{version=$Version;text=$text});files=@('Updater/LOPATA.Updater.exe','Licenses/installer.txt','Licenses/installer-receipt.json','Installer/bootstrap-v1.txt')|ForEach-Object{[pscustomobject]@{root='app';path=$_}}};Assets=@($ManifestPath);Reused=@()}
'@ | Set-Content -LiteralPath (Join-Path $scratch 'get-update-bundle.ps1') -Encoding utf8
'mock signed adapter input' | Set-Content -LiteralPath (Join-Path $scratch 'lopata-files.json') -Encoding utf8
$tag = 'v0.5.1-beta'
$legacyNotes = 'Mock mini publication. [Принятое ТЗ](<../../ТЗ/Архив/Тест (1).md>) · [Документация](../../docs.md)'
$encodedPath = '%D0%A2%D0%97/%D0%90%D1%80%D1%85%D0%B8%D0%B2/%D0%A2%D0%B5%D1%81%D1%82%20%281%29.md'
$expectedUrl = "https://github.com/PiTrolKun/LOPATA/blob/$tag/$encodedPath"
$expectedNotes = "Mock mini publication. [Принятое ТЗ]($expectedUrl) · [Документация](../../docs.md)"
$mockNotesPath = Join-Path $scratch 'mock-notes.md'
$commit = 'a' * 40
@{schemaVersion=1;version='0.5.1-beta';sourceCommit=$commit;sourceDirty=$false;standBuild=$false;
  manifestSha256=(Get-FileHash -LiteralPath (Join-Path $scratch 'lopata-files.json')).Hash.ToLowerInvariant()} |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $scratch 'file-update.build.json') -Encoding utf8
$mini = Join-Path $scratch 'mini'; New-Item -ItemType Directory -Path $mini | Out-Null
'mock exe' | Set-Content -LiteralPath (Join-Path $mini 'LOPATA_Setup.exe') -Encoding ascii
$miniReceipt=@{schemaVersion=1;bootstrapProtocol=1;standBuild=$false;sourceDirty=$false;sourceCommit=$commit;
  fileName='LOPATA_Setup.exe';size=(Get-Item -LiteralPath (Join-Path $mini 'LOPATA_Setup.exe')).Length;
  sha256=(Get-FileHash -LiteralPath (Join-Path $mini 'LOPATA_Setup.exe')).Hash.ToLowerInvariant()}
$miniReceipt | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $mini 'mini-installer.build.json') -Encoding utf8
$global:MiniMockCalls=[Collections.Generic.List[string]]::new()
$global:MiniMockAssets=[Collections.Generic.List[object]]::new()
$global:MiniMockFailure = ''
function global:gh {
 $global:LASTEXITCODE=0; $line=$args -join ' ';$global:MiniMockCalls.Add($line)
 if($line -match '^api repos/.+/releases\?'){return '[]'}
 if($line -match '^api repos/.+/git/matching-refs/tags/'){
     if ($global:MiniMockFailure -eq 'wrong-tag') { return '[{"ref":"refs/tags/v0.5.1-beta"}]' }
     return '[]'
 }
 if($line -match '/commits/refs%2Ftags%2F'){
     if ($global:MiniMockFailure -eq 'wrong-tag') { return ('b' * 40) }
     return $commit
 }
 if($line -match '^api repos/.+/commits/'){return $commit}
 if($line -match '^api repos/.+/contents/'){
     if ($args[1] -cnotin @("repos/PiTrolKun/LOPATA/contents/${encodedPath}?ref=$commit", "repos/PiTrolKun/LOPATA/contents/${encodedPath}?ref=refs%2Ftags%2F$tag")) {
         throw "Unexpected file or ref: $line"
     }
     if ($global:MiniMockFailure -eq 'missing-file') { $global:LASTEXITCODE=1; return }
     return 'file'
 }
 if($line -match '^api repos/.+/releases/tags/'){
     if ($line -cnotmatch 'Accept: application/vnd.github.full\+json$') { throw 'Rendered release was not requested.' }
     $url = if ($global:MiniMockFailure -eq 'render') { $expectedUrl.Replace("/blob/$tag/", '/') } else { $expectedUrl }
     return @{tag_name=$tag;draft=$false;body_html="<p><a href=`"$url`">Принятое ТЗ</a></p>"} | ConvertTo-Json
 }
 if($line -match '^release view '){return '987654'}
 if($line -match '^release upload '){$file=Get-Item -LiteralPath $args[3];$global:MiniMockAssets.Add(@{name=$file.Name;size=$file.Length;digest='sha256:'+(Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()});return}
 if($line -match '^api repos/.+/releases/987654$'){
     $body = if ($global:MiniMockFailure -eq 'draft') { $legacyNotes } else { $expectedNotes }
     return @{draft=$true;tag_name=$tag;target_commitish=$commit;body=$body;assets=@($global:MiniMockAssets)} | ConvertTo-Json -Depth 6
 }
 if($line -match '^release (create|edit) '){return}
 throw "Unexpected mocked command: $line"
}
try {
 $publisher=Join-Path $scratch 'publish-file-update.ps1'
 $normalized = Convert-ReleaseTaskLinks -Text $legacyNotes -Repository 'PiTrolKun/LOPATA' -Tag $tag
 if ($normalized.Text -cne $expectedNotes -or $normalized.Links[0].Url -cne $expectedUrl) { throw 'Archived task link was not normalized.' }
 [IO.File]::WriteAllText($mockNotesPath, $legacyNotes)
 $rejected=$false;try{& $publisher -PackageDirectory $scratch -MiniInstallerDirectory $mini -Publish}catch{$rejected=$_.Exception.Message -like '*подписанного обновления*'}
 if (!$rejected -or $global:MiniMockCalls.Count) { throw 'Relative signed link was accepted for publication.' }
 [IO.File]::WriteAllText($mockNotesPath, $normalized.Text)
 & $publisher -PackageDirectory $scratch -MiniInstallerDirectory $mini
 if(@($global:MiniMockCalls | Where-Object {$_ -match '^release '}).Count){throw 'Preview mutated GitHub'}
 foreach ($failure in @('missing-file', 'wrong-tag')) {
     $global:MiniMockFailure = $failure
     $global:MiniMockCalls.Clear()
     $rejected = $false
     try { & $publisher -PackageDirectory $scratch -MiniInstallerDirectory $mini -Publish }
     catch { $rejected = $_.Exception.Message -match 'наличие файла|Ожидался коммит' }
     if (!$rejected -or ($global:MiniMockCalls -join "`n") -match '^release |\nrelease ') { throw "Preflight did not stop $failure." }
 }
 $global:MiniMockFailure = ''
 $global:MiniMockCalls.Clear()
 & $publisher -PackageDirectory $scratch -MiniInstallerDirectory $mini -Publish
 if($global:MiniMockAssets.Count-ne3){throw 'Mini EXE and receipt were not uploaded alongside the file manifest'}
 if(($global:MiniMockCalls -join "`n") -notmatch '--draft=false'){throw 'Verified release was not finalized'}
 $commands = $global:MiniMockCalls -join "`n"
 if ($commands -notmatch '(?s)/contents/[^\n]+ref=a{40}.*release create.*--draft=false.*ref=refs%2Ftags%2Fv0\.5\.1-beta.*full\+json') {
     throw 'Expected to check the file before publication and the exact tag and rendered link afterwards.'
 }
 foreach ($failure in @('draft', 'render')) {
     $global:MiniMockFailure = $failure
     $global:MiniMockCalls.Clear()
     $rejected = $false
     try { & $publisher -PackageDirectory $scratch -MiniInstallerDirectory $mini -Publish }
     catch { $rejected = $_.Exception.Message -match 'описание черновика не совпадают|Проверка опубликованной ссылки' }
     $opened = ($global:MiniMockCalls -join "`n") -match '--draft=false'
     if (!$rejected -or $opened -ne ($failure -eq 'render')) { throw "Wrong outcome for $failure." }
 }
 $global:MiniMockFailure = ''
 $global:MiniMockCalls.Clear();$miniReceipt.standBuild=$true
 $miniReceipt|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $mini 'mini-installer.build.json') -Encoding utf8
 $rejected=$false;try{& $publisher -PackageDirectory $scratch -MiniInstallerDirectory $mini -Publish}catch{$rejected=$true}
 if(!$rejected-or$global:MiniMockCalls.Count){throw 'Stand mini was not rejected before GitHub calls'}
 $miniReceipt.standBuild=$false;$miniReceipt.size=10000001
 $miniReceipt|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $mini 'mini-installer.build.json') -Encoding utf8
 $rejected=$false;try{& $publisher -PackageDirectory $scratch -MiniInstallerDirectory $mini -Publish}catch{$rejected=$true}
 if(!$rejected-or$global:MiniMockCalls.Count){throw 'Invalid mini size was accepted'}
 Write-Host 'PASS: mini assets, preview, draft verification, rejected stand/size and invalid archived task links; all GitHub calls mocked'
} finally { Remove-Item Function:\gh }
