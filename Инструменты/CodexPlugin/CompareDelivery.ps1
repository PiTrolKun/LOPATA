function Test-DeliverySnapshot($Snapshot, $Issues) {
    if ($Snapshot.format -ne 1 -or $Snapshot.version -cnotmatch '^\d+\.\d+\.\d+(-beta)?$') { $Issues.Add('Invalid snapshot format or version') }
    if ($Snapshot.capabilitiesRevision -cnotmatch '^[a-f0-9]{64}$') { $Issues.Add('Missing capabilitiesRevision') }
    foreach ($section in 'files','settings','skills','tools','projects','operations','mechanics') {
        if ($Snapshot[$section] -isnot [Collections.IDictionary] -or !$Snapshot[$section].Count) { $Issues.Add("$section missing or empty") }
    }
    if ($Snapshot.files -isnot [Collections.IDictionary] -or $Snapshot.settings -isnot [Collections.IDictionary] -or
        $Snapshot.tools -isnot [Collections.IDictionary]) { return }
    foreach ($file in (@($marketFiles | ForEach-Object {"market/$_"}) + @($appFiles | ForEach-Object {"app/$_"}))) {
        $item = $Snapshot.files[$file]
        if ($item.size -lt 1 -or $item.sha256 -cnotmatch '^[a-f0-9]{64}$') { $Issues.Add("$file missing, empty or invalid digest") }
    }
    if (!$Snapshot.skills.lopata -or $Snapshot.skills.lopata -cne $Snapshot.files["market/$skillFile"].sha256) { $Issues.Add("$skillFile inconsistent skill digest") }
    # Check the normalized launch contract in saved snapshots too. Paths have been
    # checked against the real process before being replaced with <app>.
    $expected = @{settings=[ordered]@{}}
    $contract = Get-ManifestContract $Snapshot.version
    foreach ($file in $contract.Keys) {
        Test-ManifestField $contract[$file] $contract[$file] $file '$' '<app>/Lopata.Agent.exe' $expected $Issues
    }
    foreach ($field in $Snapshot.settings.Keys) {
        if ($field -cnotin $expected.settings.Keys) { $Issues.Add("$field unexpected permission or setting") }
    }
    foreach ($field in $expected.settings.Keys) {
        # A failed manifest already has a precise file/field message. Don't
        # replace it with a cascade of errors about the normalized snapshot.
        if ($Issues.Where({ $_.StartsWith($field.Split('#')[0], [StringComparison]::Ordinal) },'First').Count) { continue }
        if ($field -match '\.(shortDescription|description)$') {
            if ($Snapshot.settings[$field] -cnotmatch '^[a-f0-9]{64}$') { $Issues.Add("$field missing text digest") }
        }
        elseif ($Snapshot.settings[$field] -cne $expected.settings[$field]) { $Issues.Add("$field missing or invalid contract") }
    }
    foreach ($name in 'lopata_info','project_scenarios','project_instructions','project_create') {
        if (!$Snapshot.tools[$name]) { $Issues.Add("tools/list.$name missing required tool") }
    }
    foreach ($group in 'tools','projects') {
        foreach ($name in $Snapshot[$group].Keys) {
            $item = $Snapshot[$group][$name]
            if ($item.schema.type -cne 'object' -or $item.schema.properties -isnot [Collections.IDictionary] -or
                $item.digest -cnotmatch '^[a-f0-9]{64}$') { $Issues.Add("$group.$name missing schema or digest") }
            if ($group -eq 'tools' -and $name -like 'dev_*') { $Issues.Add("$group.$name forbidden in Release") }
        }
    }
}

function Get-ChangedSchemaFields($Before, $After, [string]$Path = '$') {
    if ($Before -is [Collections.IDictionary] -and $After -is [Collections.IDictionary]) {
        foreach ($key in $Before.Keys) {
            if ($key -cnotin $After.Keys) { "- $Path.$key" }
            else { Get-ChangedSchemaFields $Before[$key] $After[$key] "$Path.$key" }
        }
        foreach ($key in $After.Keys) { if ($key -cnotin $Before.Keys) { "+ $Path.$key" } }
    }
    elseif ((Get-DeliveryDigest $Before) -cne (Get-DeliveryDigest $After)) {
        # A conditional required list may change. Losing the property itself,
        # a nested object, an enum option or a schema alternative is never waived.
        if ($Before -is [Collections.IDictionary] -or
            ($Before -is [array] -and $Path -cnotlike '*.required' -and
                @($Before | Where-Object { $_ -cnotin $After }).Count)) { "- $Path" }
        else { "~ $Path" }
    }
}

function Set-DeliveryReview($Change, $Old, $New, $Review) {
    $group = $Change.section
    $key = $Change.name
    if ($group -eq 'projects' -and $Change.change -eq 'changed') {
        $Change.fields = @(Get-ChangedSchemaFields $Old.schema $New.schema)
        if (!$Change.fields.Count -or ($Change.fields -like '- *')) { return }
        $Change.before = Get-DeliveryDigest $Old.schema
        $Change.after = Get-DeliveryDigest $New.schema
    }
    elseif ($group -eq 'projects' -and $Change.change -eq 'added' -and $null -eq $Old -and
            $New.schema.type -ceq 'object' -and $New.schema.properties -is [Collections.IDictionary]) {
        # Bind the absence of this exact project and its entire incoming schema.
        $Change.before = Get-DeliveryDigest ([ordered]@{name=$key; present=$false})
        $Change.after = Get-DeliveryDigest $New.schema
    }
    elseif ($group -eq 'operations' -and $Change.change -eq 'added' -and $New -is [bool] -and $New) {
        $Change.before = Get-DeliveryDigest ([ordered]@{name=$key; present=$false})
        $Change.after = Get-DeliveryDigest ([ordered]@{name=$key; present=$true})
    }
    else { return }
    if (!$Review -or $key -cnotin $Review[$group].Keys) { return }
    $grant = $Review[$group][$key]
    if ($grant.before -is [string] -and $grant.after -is [string] -and $grant.before -ceq $Change.before -and
        $grant.after -ceq $Change.after -and ![string]::IsNullOrWhiteSpace($grant.reason)) {
        $Change.action = 'reviewed'
        $Change.reason = $grant.reason
    }
}

function Compare-DeliverySnapshot($Before, $After, $Changes, $Issues, $Warnings, $Review) {
    if ($Review.from -isnot [string] -or $Review.to -isnot [string] -or
        $Review.from -cne $Before.version -or $Review.to -cne $After.version) { $Review = $null }
    if ($Before.version -cne $After.version) { $Warnings.Add("Version changed from $($Before.version) to $($After.version)") }
    if ($Before.capabilitiesRevision -cne $After.capabilitiesRevision) { $Warnings.Add('Capabilities revision changed. Review tool, project and operation differences.') }
    foreach ($group in 'files','settings','skills','tools','projects','operations','mechanics') {
        $old = $Before[$group]
        $new = $After[$group]
        if ($old -isnot [Collections.IDictionary] -or $new -isnot [Collections.IDictionary]) { continue }
        foreach ($key in (@($old.Keys) + @($new.Keys) | Sort-Object -Unique -CaseSensitive)) {
            if ($key -cnotin $new.Keys) { $kind = 'removed' }
            elseif ($key -cnotin $old.Keys) { $kind = 'added' }
            elseif ((Get-DeliveryDigest $new[$key]) -cne (Get-DeliveryDigest $old[$key])) { $kind = 'changed' }
            else { continue }
            $action = 'review'
            $reason = 'check content or presentation'
            if ($group -in 'tools','projects' -and $kind -eq 'changed') {
                if ((Get-DeliveryDigest $old[$key].schema) -ceq (Get-DeliveryDigest $new[$key].schema)) { $reason = 'documentation changed, schema unchanged' }
                else {
                    $action = 'block'
                    $reason = 'input schema changed, check lost fields and new permissions'
                }
            }
            elseif ($group -in 'tools','projects','operations','skills') {
                if ($kind -eq 'removed') { $action = 'block'; $reason = 'supported action or skill lost' }
                elseif ($kind -eq 'added') { $action = 'block'; $reason = 'new action or skill needs permission review' }
                else { $reason = 'review changed instructions or parameters' }
            }
            elseif ($group -eq 'mechanics') { $reason = 'check navigation catalogue, this does not grant agent access' }
            elseif ($group -eq 'files' -and $kind -eq 'changed') {
                if ($key -eq "market/$serverFile" -and !$Issues.Where({ $_.StartsWith($serverFile) },'First').Count -and
                    $Before.settings["$serverFile#$.mcpServers.lopata.command"] -ceq '<app>/Lopata.Agent.exe' -and
                    $After.settings["$serverFile#$.mcpServers.lopata.command"] -ceq '<app>/Lopata.Agent.exe' -and
                    $Before.settings["$serverFile#$.mcpServers.lopata.args[0]"] -ceq $After.settings["$serverFile#$.mcpServers.lopata.args[0]"]) {
                    $action = 'info'; $reason = 'same normalized launch command (installation path or formatting)'
                }
                elseif ($key -in 'app/AIHub.dll','app/Lopata.Agent.exe') { $action='info'; $reason='application binary changed' }
            }
            $change = [ordered]@{section=$group;name=$key;change=$kind;action=$action;reason=$reason}
            if ($kind -ne 'added') { $change.previous = $old[$key] }
            if ($action -eq 'block') { Set-DeliveryReview $change $old[$key] $new[$key] $Review }
            $Changes.Add($change)
            if ($change.action -eq 'block') { $Issues.Add("$group/$key $kind - $reason") }
            elseif ($action -eq 'review') { $Warnings.Add("$group/$key $kind - $reason") }
        }
    }
    if ($Review) {
        foreach ($group in 'projects','operations') {
            foreach ($key in $Review[$group].Keys) {
                if (!$Changes.Where({ $_.section -ceq $group -and $_.name -ceq $key -and $_.action -ceq 'reviewed' },'First').Count) {
                    $Issues.Add("$group/$key did not reproduce the reviewed change")
                }
            }
        }
    }
}

function New-DeliveryReport($Snapshot, $Issues, $BaselinePath, $ReviewPath = (Join-Path $PSScriptRoot 'reviewed.json')) {
    $warnings = [Collections.Generic.List[string]]::new()
    $changes = [Collections.Generic.List[object]]::new()
    $previousIssues = [Collections.Generic.List[string]]::new()
    $unchecked = [Collections.Generic.List[string]]::new()
    $unchecked.Add('Installed Codex client, active cache and chat session')
    $previous = $null
    Test-DeliverySnapshot $Snapshot $Issues
    if (!$BaselinePath -or !(Test-Path -LiteralPath $BaselinePath -PathType Leaf)) {
        $unchecked.Add('Previous release unavailable. Only the candidate was checked.')
    }
    else {
        try {
            $previous = [IO.File]::ReadAllText($BaselinePath) | ConvertFrom-Json -AsHashtable
            Test-DeliverySnapshot $previous $previousIssues
        }
        catch { $previousIssues.Add('Malformed confirmed.json. Restore the last reviewed release snapshot.') }
        $review = $null
        if (Test-Path -LiteralPath $ReviewPath -PathType Leaf) {
            try { $review = [IO.File]::ReadAllText($ReviewPath) | ConvertFrom-Json -AsHashtable }
            catch { $Issues.Add('Invalid reviewed.json. Check the version-specific change review.') }
        }
        if ($previous -is [Collections.IDictionary]) { Compare-DeliverySnapshot $previous $Snapshot $changes $Issues $warnings $review }
    }
    return [ordered]@{
        previousVersion = $previous.version
        previousIssues = $previousIssues
        candidate = $Snapshot
        issues = $Issues
        warnings = $warnings
        changes = $changes
        notChecked = $unchecked
        blocked = [bool]($Issues.Count -or $previousIssues.Count)
    }
}
