# The packaging tool signs and verifies the manifest. Check that the actual
# package entries contain the same bytes as the application just probed.
function Test-DeliveryPackages($Manifest, $Candidate, $Directory, $Issues) {
    if ($Manifest.version -cne $Candidate.version) { $Issues.Add('Wrong file update version') }
    $files = @{}
    foreach ($item in $Manifest.files) {
        if ($item.root -cne 'app') { continue }
        $key = "app/$($item.path)"
        if ($key -like 'app/Assets/ExternalAgents/*' -and !$Candidate.files[$key]) { $Issues.Add("$key unexpected file in update") }
        if ($Candidate.files[$key]) {
            if ($files.ContainsKey($key)) { $Issues.Add("$key duplicate update file") }
            $files[$key] = $item
        }
    }
    foreach ($key in $Candidate.files.Keys) {
        if ($key -cnotlike 'app/*') { continue }
        $record = $files[$key]
        $expected = $Candidate.files[$key]
        if (!$record -or $record.size -ne $expected.size -or $record.sha256 -cne $expected.sha256) {
            $Issues.Add("$key missing or changed in update manifest")
            continue
        }
        if ($record.package -cnotmatch '^pkg-[0-9a-f]{64}\.zip$') { $Issues.Add("$key invalid package ID"); continue }
        try {
            $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $Directory $record.package))
            try {
                $entry = $archive.GetEntry($key)
                if (!$entry -or $entry.Length -ne $expected.size) { throw 'missing entry' }
                $stream = $entry.Open()
                try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
                finally { $stream.Dispose() }
                if ($hash -cne $expected.sha256) { throw 'changed bytes' }
            }
            finally { $archive.Dispose() }
        }
        catch { $Issues.Add("$key missing or changed in $($record.package)") }
    }
}

function Assert-CodexFileUpdate([string]$ReportPath, [string]$Directory) {
    $report = [IO.File]::ReadAllText($ReportPath) | ConvertFrom-Json -AsHashtable
    if ($report.blocked -or !$report.candidate.files.Count) { throw 'No checked Codex plugin candidate.' }
    $report.fileUpdate = [ordered]@{}
    foreach ($file in 'lopata-files.json','lopata-fresh-files.json') {
        $manifestPath = Join-Path $Directory $file
        if ($file -eq 'lopata-fresh-files.json' -and !(Test-Path -LiteralPath $manifestPath)) { continue }
        $failures = [Collections.Generic.List[string]]::new()
        try {
            $envelope = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json -AsHashtable
            $manifest = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($envelope.payload)) | ConvertFrom-Json -AsHashtable
            Test-DeliveryPackages $manifest $report.candidate $Directory $failures
        }
        catch { $failures.Add('Cannot read the packaged delivery') }
        $report.fileUpdate[$file] = if ($failures.Count) { 'blocked' } else { 'matched' }
        foreach ($failure in $failures) { $report.issues += "$file - $failure"; $report.blocked = $true }
    }
    $report | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $ReportPath -Encoding utf8
    if ($report.blocked) { throw "Codex plugin differs in packaged update. See $ReportPath" }
    Write-Host "Codex plugin verified in $($report.fileUpdate.Count) file update manifest(s) and referenced packages."
}
