$marketFile = '.agents/plugins/marketplace.json'
$pluginFile = 'plugins/lopata/.codex-plugin/plugin.json'
$serverFile = 'plugins/lopata/.mcp.json'
$skillFile = 'plugins/lopata/skills/lopata/SKILL.md'
$iconFile = 'plugins/lopata/assets/emblem.png'
$marketFiles = @($marketFile, $pluginFile, $serverFile, $skillFile, $iconFile)
$appFiles = @('AIHub.dll', 'Lopata.Agent.exe', 'Assets/ExternalAgents/SKILL.md', 'Assets/ExternalAgents/emblem.png')

function Get-DeliveryDigest($Value) {
    $bytes = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Value -Compress -Depth 100))
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}

function Get-DeliveryFiles($Root, $Prefix, $Snapshot, $Issues, [string]$Subdir = '') {
    $path = if ($Subdir) { Join-Path $Root $Subdir } else { $Root }
    if (!(Test-Path -LiteralPath $path -PathType Container)) { $Issues.Add("$Prefix/$Subdir missing directory"); return }
    if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) { $Issues.Add("$Prefix/$Subdir linked directory"); return }
    # Do not follow junctions or symlinks. Paths below are relative to an owned export.
    foreach ($item in (Get-ChildItem -LiteralPath $path -Force | Sort-Object Name)) {
        $relative = [IO.Path]::GetRelativePath($Root, $item.FullName).Replace('\','/')
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { $Issues.Add("$Prefix/$relative linked file or directory"); continue }
        if ($item.PSIsContainer) { Get-DeliveryFiles $Root $Prefix $Snapshot $Issues $relative; continue }
        Add-DeliveryFile $item.FullName "$Prefix/$relative" $Snapshot $Issues
    }
}

function Add-DeliveryFile($Path, $Key, $Snapshot, $Issues) {
    try {
        $file = Get-Item -LiteralPath $Path -Force
        if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'not a regular file' }
        $Snapshot.files[$Key] = [ordered]@{
            size = $file.Length
            sha256 = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    catch { $Issues.Add("$Key missing or unreadable") }
}

function Get-ManifestContract($Version) {
    # Unexpected fields can add new servers, hooks, permissions or authentication.
    # Review contract changes in source instead of inheriting them from the candidate.
    return [ordered]@{
        $marketFile = @{
            name='lopata-local'; interface=@{displayName='ЛОПАТА'}
            plugins=@(@{
                name='lopata'; category='Productivity'; source=@{source='local';path='./plugins/lopata'}
                policy=@{installation='AVAILABLE';authentication='ON_INSTALL'}
            })
        }
        $pluginFile = @{
            name='lopata'; version=$Version; description='<text>'; author=@{name='LOPATA'}
            skills='./skills/'; mcpServers='./.mcp.json'
            interface=@{
                displayName='ЛОПАТА'; shortDescription='<text>'; category='Productivity'
                developerName='LOPATA'; composerIcon='./assets/emblem.png'; logo='./assets/emblem.png'
            }
        }
        $serverFile = @{mcpServers=@{lopata=@{command='<app>/Lopata.Agent.exe';args=@('--codex-plugin')}}}
    }
}

function Test-ManifestField($Actual, $Expected, $File, $Field, $Executable, $Snapshot, $Issues) {
    $label = "$File#$Field"
    if ($Expected -is [Collections.IDictionary]) {
        if ($Actual -isnot [Collections.IDictionary]) { $Issues.Add("$label expected object"); return }
        foreach ($key in $Actual.Keys) {
            if ($key -cnotin $Expected.Keys) {
                if ($key -notmatch '^[a-z0-9._-]{1,60}$') { $key = '<unknown>' }
                $Issues.Add("$label.$key unexpected field or unreviewed permission")
            }
        }
        foreach ($key in ($Expected.Keys | Sort-Object)) {
            if ($key -cnotin $Actual.Keys) { $Issues.Add("$label.$key missing field"); continue }
            Test-ManifestField $Actual[$key] $Expected[$key] $File "$Field.$key" $Executable $Snapshot $Issues
        }
        return
    }
    if ($Expected -is [array]) {
        if ($Actual -isnot [array] -or $Actual.Count -ne $Expected.Count) { $Issues.Add("$label expected exactly $($Expected.Count) item(s)"); return }
        for ($i = 0; $i -lt $Actual.Count; ++$i) {
            Test-ManifestField $Actual[$i] $Expected[$i] $File "$Field[$i]" $Executable $Snapshot $Issues
        }
        return
    }
    if ($Actual -isnot [string] -or [string]::IsNullOrWhiteSpace($Actual)) { $Issues.Add("$label missing text"); return }
    if ($Expected -ceq '<text>') { $Snapshot.settings[$label] = Get-DeliveryDigest $Actual; return }
    if ($Expected -ceq '<app>/Lopata.Agent.exe') {
        if ($Actual -ine $Executable) { $Issues.Add("$label does not point to this installation"); return }
    }
    elseif ($Actual -cne $Expected) {
        if ($Field -ceq '$.version' -and $Actual -cmatch '^\d+\.\d+\.\d+(-beta|-dev)?$') {
            $Issues.Add("$label expected $Expected but found $Actual")
        }
        else { $Issues.Add("$label expected $Expected") }
        return
    }
    $Snapshot.settings[$label] = $Expected
}

function Read-DeliveryFiles($App, $Market, $SourceAssets, $Snapshot, $Issues) {
    $agent = Join-Path $App 'Lopata.Agent.exe'
    foreach ($path in 'Lopata.Agent.exe','AIHub.dll') { Add-DeliveryFile (Join-Path $App $path) "app/$path" $Snapshot $Issues }
    Get-DeliveryFiles $App 'app' $Snapshot $Issues 'Assets/ExternalAgents'
    Get-DeliveryFiles $Market 'market' $Snapshot $Issues
    if ($SourceAssets) {
        $source = @{files=[ordered]@{}}
        Get-DeliveryFiles $SourceAssets 'app/Assets/ExternalAgents' $source $Issues
        foreach ($key in (@($source.files.Keys) + @($Snapshot.files.Keys) | Sort-Object -Unique)) {
            if ($key -like 'app/Assets/ExternalAgents/*' -and (!$source.files[$key] -or $source.files[$key].sha256 -cne $Snapshot.files[$key].sha256)) {
                $Issues.Add("$key differs between source and application")
            }
        }
    }
    foreach ($key in $Snapshot.files.Keys) {
        if ($key -clike 'market/*' -and $key.Substring(7) -cnotin $marketFiles) {
            $Issues.Add("$key unexpected plugin file, check for stale files or new permissions")
        }
        if ($key -cmatch '^market/plugins/lopata/skills/([^/]+)/SKILL.md$') { $Snapshot.skills[$Matches[1]] = $Snapshot.files[$key].sha256 }
    }
    foreach ($path in $marketFiles) {
        if (!$Snapshot.files["market/$path"]) { $Issues.Add("$path missing from marketplace") }
    }
    foreach ($file in $skillFile, $iconFile) {
        $asset = 'app/Assets/ExternalAgents/' + [IO.Path]::GetFileName($file)
        if ($Snapshot.files[$asset].sha256 -cne $Snapshot.files["market/$file"].sha256) { $Issues.Add("$file differs from $asset") }
    }
    if ($Snapshot.files["market/$skillFile"]) {
        $text = [IO.File]::ReadAllText((Join-Path $Market $skillFile))
        $parts = [regex]::Match($text, '(?s)^---\r?\n(.*?)\r?\n---\r?\n(.*)$')
        $front = $parts.Groups[1].Value
        if (!$parts.Success -or $parts.Groups[2].Value -cnotmatch '\blopata_info\b' -or
            $front -cnotmatch '(?m)^name: +lopata\s*$' -or $front -cnotmatch '(?m)^description: +\S' -or
            $front -cmatch '(?m)^(?!name:|description:)\S') {
            $Issues.Add("$skillFile invalid name, description, body or unreviewed front matter")
        }
    }
    $contract = Get-ManifestContract $Snapshot.version
    foreach ($file in $contract.Keys) {
        if (!$Snapshot.files["market/$file"]) { continue }
        try {
            $raw = [IO.File]::ReadAllText((Join-Path $Market $file), [Text.UTF8Encoding]::new($false,$true))
            $options = [System.Text.Json.JsonDocumentOptions]::new()
            if ($options.PSObject.Properties['AllowDuplicateProperties']) { $options.AllowDuplicateProperties = $false }
            $doc = [System.Text.Json.JsonDocument]::Parse($raw, $options)
            $doc.Dispose()
            $object = $raw | ConvertFrom-Json -AsHashtable -NoEnumerate
        }
        catch {
            $errorInfo = $_.Exception.GetBaseException()
            $Issues.Add("$file invalid JSON at line $($errorInfo.LineNumber), byte $($errorInfo.BytePositionInLine)")
            continue
        }
        Test-ManifestField $object $contract[$file] $file '$' $agent $Snapshot $Issues
    }
    if ($SourceAssets) {
        foreach ($language in 'ru','en') {
            $localeFile = "Localization/$language.json"
            try {
                $strings = [IO.File]::ReadAllText((Join-Path $App $localeFile)) | ConvertFrom-Json -AsHashtable
                $text = $strings['ExternalAgents.PluginSummary']
                if ([string]::IsNullOrWhiteSpace($text)) { throw 'missing summary' }
                if ($language -eq 'ru') {
                    foreach ($field in 'description','interface.shortDescription') {
                        if ($Snapshot.settings["$pluginFile#$.$field"] -cne (Get-DeliveryDigest $text)) {
                            $Issues.Add("$pluginFile#$.$field differs from $localeFile ExternalAgents.PluginSummary")
                        }
                    }
                }
            }
            catch { $Issues.Add("$localeFile missing or invalid ExternalAgents.PluginSummary") }
        }
    }
}
