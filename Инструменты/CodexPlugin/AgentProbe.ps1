# Only start the binary in the supplied, trusted application directory. Never execute
# the command, arguments or environment from a plugin manifest being inspected.
function Start-DeliveryAgent([string]$Executable, [string[]]$Arguments) {
    if ([IO.File]::GetAttributes($Executable) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked agent executable' }
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    foreach ($arg in $Arguments) { $start.ArgumentList.Add($arg) }
    $start.WorkingDirectory = Split-Path -Parent $Executable
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.StandardInputEncoding = $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    foreach ($key in 'CODEX_THREAD_ID', 'CODEX_TOOL_CALL_ID') { [void]$start.Environment.Remove($key) }
    $process = [Diagnostics.Process]::Start($start)
    # Drain stderr asynchronously without persisting user-specific diagnostics.
    [void]$process.StandardError.ReadToEndAsync()
    return $process
}

function Close-DeliveryAgent($Process) {
    try {
        $Process.StandardInput.Close()
        if (!$Process.WaitForExit(5000)) { $Process.Kill($true); throw 'timeout' }
        if ($Process.ExitCode -ne 0) { throw 'exit code' }
    }
    finally { $Process.Dispose() }
}

function Invoke-DeliveryCommand($Executable, [string[]]$Arguments, [string]$InputText = '') {
    $p = Start-DeliveryAgent $Executable $Arguments
    try {
        $output = $p.StandardOutput.ReadToEndAsync()
        $p.StandardInput.WriteLine($InputText)
        $p.StandardInput.Close()
        if (!$output.Wait(30000)) { throw 'timeout' }
        return $output.Result
    }
    finally { Close-DeliveryAgent $p }
}

function Invoke-DeliveryRpc($Process, [string]$Method, $Params = @{}, [int]$RequestId = 1) {
    $request = [ordered]@{ jsonrpc = '2.0'; method = $Method; params = $Params }
    if ($RequestId) { $request.id = $RequestId }
    $Process.StandardInput.WriteLine(($request | ConvertTo-Json -Compress -Depth 10))
    if (!$RequestId) { return }
    $line = $Process.StandardOutput.ReadLineAsync()
    if (!$line.Wait(30000) -or !$line.Result) { throw 'timeout or EOF' }
    $reply = $line.Result | ConvertFrom-Json -AsHashtable
    if ($reply.jsonrpc -cne '2.0' -or $reply.id -ne $RequestId -or $reply.error -or !$reply.result) {
        throw 'invalid response or agent changed during inspection'
    }
    if ($Method -ne 'tools/call') { return $reply.result }
    if ($reply.result.isError -or $reply.result.content[0].type -cne 'text') { throw 'tool failed' }
    return ($reply.result.content[0].text | ConvertFrom-Json -AsHashtable -NoEnumerate)
}

function Test-DeliveryIdentity($Info, $Snapshot, [string]$Executable, [string]$Location, $Issues) {
    if ($Info.version -cne $Snapshot.version) { $Issues.Add("$Location.version: wrong application version") }
    if ($Info.developmentTools -isnot [bool] -or $Info.developmentTools) { $Issues.Add("$Location.developmentTools: Release must be false") }
    if ($Info.capabilitiesRevision -cnotmatch '^[a-f0-9]{64}$') { $Issues.Add("$Location.capabilitiesRevision: invalid SHA-256") }
    if (!$Info.mechanics.Count -or !$Info.modelOperations.Count) { $Issues.Add("$Location missing mechanics or modelOperations") }
    if ($Info.executable -ine $Executable) { $Issues.Add("$Location.executable: different installation") }
    if ([IO.Path]::TrimEndingDirectorySeparator([string]$Info.directory) -ine (Split-Path -Parent $Executable)) {
        $Issues.Add("$Location.directory: different installation")
    }
}

# Keep field names, types, enum values and constraints. Separate documentation
# from structural changes. Do not copy examples, free-form prose or defaults.
function ConvertTo-DeliverySchema($Value, [bool]$FieldMap = $false) {
    if ($Value -is [Collections.IDictionary]) {
        $result = [ordered]@{}
        foreach ($key in ($Value.Keys | Sort-Object -CaseSensitive)) {
            if (!$FieldMap -and $key -cin 'description','title','examples','example') { continue }
            if ($key -cnotmatch '^[a-zA-Z0-9_$.-]+$') { throw 'unexpected schema key' }
            if (!$FieldMap -and $key -ceq 'default') { $result[$key] = Get-DeliveryDigest $Value[$key]; continue }
            $result[$key] = ConvertTo-DeliverySchema $Value[$key] (!$FieldMap -and $key -cin 'properties','$defs','definitions')
        }
        return $result
    }
    if ($Value -is [array]) { return ,@($Value | ForEach-Object { ConvertTo-DeliverySchema $_ }) }
    if ($Value -is [string] -and $Value -cnotmatch '^[a-zA-Z0-9_.$# /-]{1,160}$') { return Get-DeliveryDigest $Value }
    return $Value
}

function Read-DeliveryContracts([string]$Executable, $Snapshot, $Issues) {
    $step = '--call lopata_info'
    $p = $null
    try {
        $cli = Invoke-DeliveryCommand $Executable @('--call','lopata_info') '{}' | ConvertFrom-Json -AsHashtable
        Test-DeliveryIdentity $cli $Snapshot $Executable $step $Issues
        $step = 'initialize'
        $p = Start-DeliveryAgent $Executable @('--codex-plugin')
        $init = Invoke-DeliveryRpc $p initialize @{
            protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{name='LOPATA release check';version='1'}
        }
        if ($init.serverInfo.name -cne 'lopata' -or $init.serverInfo.version -cne $Snapshot.version) { $Issues.Add('initialize.serverInfo: wrong name or version') }
        if ($init.capabilities.tools.listChanged -ne $true) { $Issues.Add('initialize.capabilities.tools.listChanged: missing') }
        Invoke-DeliveryRpc $p 'notifications/initialized' @{} 0
        $step = 'tools/list'
        $list = Invoke-DeliveryRpc $p $step @{} 2
        foreach ($tool in $list.tools) {
            $name = $tool.name
            if ($name -cnotmatch '^[a-z][a-z0-9_]+$' -or $Snapshot.tools.Contains($name)) { $Issues.Add('tools/list: invalid or duplicate name'); continue }
            if ($name -like 'dev_*') { $Issues.Add("tools/list.$name forbidden in Release") }
            if ($tool.Keys.Where({ $_ -cnotin 'name','description','inputSchema' }).Count) {
                $Issues.Add("tools/list.$name unreviewed metadata, check permissions")
            }
            if ($tool.inputSchema.type -cne 'object' -or $tool.inputSchema.properties -isnot [Collections.IDictionary] -or
                $tool.inputSchema.additionalProperties -isnot [bool] -or $tool.inputSchema.additionalProperties) {
                $Issues.Add("tools/list.$name.inputSchema: missing or unrestricted")
            }
            $Snapshot.tools[$name] = [ordered]@{ schema = ConvertTo-DeliverySchema $tool.inputSchema; digest = Get-DeliveryDigest $tool }
        }
        $step = 'lopata_info'
        $info = Invoke-DeliveryRpc $p 'tools/call' @{name=$step; arguments=@{}} 3
        Test-DeliveryIdentity $info $Snapshot $Executable $step $Issues
        if ($cli.capabilitiesRevision -cne $info.capabilitiesRevision) { $Issues.Add('lopata_info.capabilitiesRevision: CLI/MCP mismatch') }
        if ($info.capabilitiesRevision -cmatch '^[a-f0-9]{64}$') { $Snapshot.capabilitiesRevision = $info.capabilitiesRevision }
        foreach ($tag in $info.mechanics) {
            if ($tag.id -notmatch '^[a-z0-9_.-]+$' -or $tag.scenario -notmatch '^[a-z0-9_.-]+$') { throw 'invalid mechanic' }
            $Snapshot.mechanics[$tag.id] = $tag.scenario
        }
        foreach ($key in $info.modelOperations.Keys) {
            foreach ($operation in $info.modelOperations[$key]) {
                if ($key -notmatch '^[a-z0-9_.-]+$' -or $operation -notmatch '^[a-z0-9_./+-]+$') { throw 'invalid operation' }
                $Snapshot.operations["$key/$operation"] = $true
            }
        }
        $step = 'project_scenarios'
        $projects = Invoke-DeliveryRpc $p 'tools/call' @{name=$step; arguments=@{}} 4
        $id = 4
        foreach ($project in $projects) {
            $name = $project.scenario
            if ($name -notmatch '^[a-z0-9_.-]+$' -or $Snapshot.projects.Contains($name)) { $Issues.Add('project_scenarios: invalid or duplicate ID'); continue }
            $step = "project_instructions.$name"
            $detail = Invoke-DeliveryRpc $p 'tools/call' @{name='project_instructions';arguments=@{scenario=$name}} (++$id)
            if ($detail.scenario -cne $name -or !$detail.instructions -or !$detail.openIn -or $detail.openIn -cne $project.openIn -or
                $detail.dataSchema.type -cne 'object' -or !$detail.dataSchema.properties.Count) { $Issues.Add("$step invalid ID, instructions, openIn or dataSchema") }
            $Snapshot.projects[$name] = [ordered]@{
                schema = ConvertTo-DeliverySchema $detail.dataSchema
                digest = Get-DeliveryDigest @($detail.instructions, $detail.dataSchema)
            }
        }
    }
    catch { $Issues.Add("Lopata.Agent.exe / $step failed ($($_.Exception.GetType().Name), line $($_.InvocationInfo.ScriptLineNumber))") }
    finally {
        if ($p) { try { Close-DeliveryAgent $p } catch { $Issues.Add('Lopata.Agent.exe: unexpected MCP exit') } }
    }
}
