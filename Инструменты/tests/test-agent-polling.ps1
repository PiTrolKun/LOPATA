# Run against a built dev or beta folder. No project, model or tool calls.
[CmdletBinding()]
param([string]$Directory = (Join-Path $PSScriptRoot '..\..\Исходники\AIHub\bin\Debug\net10.0-windows'))
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Directory).ProviderPath
$agent = Join-Path $root 'Lopata.Agent.exe'
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $root 'AIHub.dll')).ProductVersion
$info = [Diagnostics.FileVersionInfo]::GetVersionInfo($agent)
if ($version -notmatch '-(dev|beta)$' -or $info.ProductVersion -ne $version -or
    $info.FileDescription -ne "LOPATA Agent ($($Matches[1]))") {
    throw "Agent name or build mismatch: $($info.FileDescription) $($info.ProductVersion) ($version)"
}

function Invoke-AgentProbeRequest([Diagnostics.Process]$Client, [int]$Id, [string]$Method) {
    $request = @{jsonrpc='2.0'; id=$Id; method=$Method; params=@{}}
    $Client.StandardInput.WriteLine(($request | ConvertTo-Json -Compress))
    $line = $Client.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(15)).GetAwaiter().GetResult()
    if (!$line) { throw "Disconnected from $Method" }
    $reply = $line | ConvertFrom-Json
    if ($reply.id -ne $Id -or $null -eq $reply.result) { throw "Invalid reply to $Method" }
    return $reply.result
}

function Get-AgentProbeBytes([Diagnostics.Process]$Client) {
    if ($Client.HasExited) { throw 'Agent exited with an open connection.' }
    $record = Get-CimInstance Win32_Process -Filter "ProcessId=$($Client.Id)"
    if ($null -eq $record.ReadTransferCount) { throw 'Missing process I/O counter.' }
    return [long]$record.ReadTransferCount
}

$clients = [Collections.Generic.List[Diagnostics.Process]]::new()
try {
    foreach ($number in 1,2) {
        $start = [Diagnostics.ProcessStartInfo]::new($agent, '--codex-plugin')
        $start.WorkingDirectory = $root
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
        $start.StandardInputEncoding = $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
        $client = [Diagnostics.Process]::Start($start)
        $clients.Add($client)
        $hello = Invoke-AgentProbeRequest $client $number 'initialize'
        if ($hello.serverInfo.version -ne $version -or !$hello.capabilities.tools.listChanged) { throw 'Bad handshake.' }
        $client.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
        if (!(Invoke-AgentProbeRequest $client ($number+2) 'tools/list').tools.Count) { throw 'No tools.' }
    }
    $before = foreach ($client in $clients) { Get-AgentProbeBytes $client }
    # Two 2-second idle polls should not copy a full PE metadata table.
    Start-Sleep -Milliseconds 4500
    for ($i=0; $i -lt $clients.Count; $i++) {
        $client = $clients[$i]
        $bytes = (Get-AgentProbeBytes $client) - $before[$i]
        Write-Output "$($info.FileDescription) $version, session $i, idle read bytes $bytes"
        if ($bytes -lt 0 -or $bytes -ge 1MB) { throw 'Unexpected idle read volume.' }
        $null = Invoke-AgentProbeRequest $client ($i+5) 'ping'
        $client.StandardInput.Close()
        if (!$client.WaitForExit(5000) -or $client.ExitCode -ne 0 -or $client.StandardError.ReadToEnd()) {
            throw 'Agent did not exit cleanly on EOF.'
        }
    }
} finally {
    foreach ($client in $clients) {
        if (!$client.HasExited) {
            $client.StandardInput.Close()
            if (!$client.WaitForExit(5000)) { $client.Kill() }
        }
        $client.Dispose()
    }
}
