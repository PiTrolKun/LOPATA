# Developer-only check. A pre-existing marketplace is for inspecting legacy
# versions without --export-codex-plugin. Production always exports afresh.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-beta)?$')][string]$Version,
    [Parameter(Mandatory)][string]$ReportPath,
    [string]$BaselinePath = (Join-Path $PSScriptRoot 'confirmed.json'),
    [string]$SourceAssets,
    [string]$ExistingMarketplace
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DeliveryFiles.ps1')
. (Join-Path $PSScriptRoot 'AgentProbe.ps1')
. (Join-Path $PSScriptRoot 'CompareDelivery.ps1')
$app = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $PublishDir).Path)
$reportFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportPath)
if ($BaselinePath) { $BaselinePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BaselinePath) }
if ($SourceAssets) { $SourceAssets = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SourceAssets) }
$workingDir = Split-Path -Parent $reportFile
if ($reportFile -in $BaselinePath,(Join-Path $PSScriptRoot 'confirmed.json')) { throw 'Report cannot replace the confirmed release.' }
[void][IO.Directory]::CreateDirectory($workingDir)
$agent = Join-Path $app 'Lopata.Agent.exe'
$issues = [Collections.Generic.List[string]]::new()
$snapshot = [ordered]@{
    format=1; version=$Version; capabilitiesRevision=$null
    files=[ordered]@{}; settings=[ordered]@{}; skills=[ordered]@{}
    tools=[ordered]@{}; projects=[ordered]@{}; operations=[ordered]@{}; mechanics=[ordered]@{}
}
$owned = !$ExistingMarketplace
$market = if ($owned) { Join-Path $workingDir ('codex-market-' + [guid]::NewGuid().ToString('N')) } else { (Resolve-Path -LiteralPath $ExistingMarketplace).Path }
try {
    if ($owned) {
        New-Item -ItemType Directory -Path $market | Out-Null
        try { [void](Invoke-DeliveryCommand $agent @('--export-codex-plugin',$market)) }
        catch { $issues.Add('Lopata.Agent.exe --export-codex-plugin failed') }
    }
    try { Read-DeliveryFiles $app $market $SourceAssets $snapshot $issues }
    catch { $issues.Add("Cannot read plugin files ($($_.Exception.GetType().Name), line $($_.InvocationInfo.ScriptLineNumber))") }
    Read-DeliveryContracts $agent $snapshot $issues
    $report = New-DeliveryReport $snapshot $issues $BaselinePath
    $report.fileUpdate = 'not checked'
    $report | ConvertTo-Json -Depth 100 | Set-Content -LiteralPath $reportFile -Encoding utf8
    Write-Host "LOPATA Codex $Version, MCP tools $($snapshot.tools.Count), projects $($snapshot.projects.Count), revision $($snapshot.capabilitiesRevision)"
    $reviewedCount = $report.changes.Where({ $_.action -ceq 'reviewed' }).Count
    Write-Host "Changes $($report.changes.Count), reviewed $reviewedCount, warnings $($report.warnings.Count), blocked $($report.blocked). Report: $reportFile"
    foreach ($item in $report.notChecked) { Write-Host "Not checked: $item" }
    foreach ($item in $report.warnings | Select-Object -First 6) { Write-Warning $item }
    if ($report.blocked) {
        foreach ($item in $report.previousIssues) { Write-Host "Previous: $item" }
        foreach ($item in $issues | Select-Object -First 10) { Write-Host "Blocked: $item" }
        throw 'Codex plugin release check failed. Review the report before packaging.'
    }
}
finally {
    if ($owned -and (Test-Path -LiteralPath $market -PathType Container)) {
        $actual = (Resolve-Path -LiteralPath $market).Path
        if ((Split-Path -Parent $actual) -ine $workingDir -or (Split-Path -Leaf $actual) -cnotmatch '^codex-market-[a-f0-9]{32}$' -or
            ([IO.File]::GetAttributes($actual) -band [IO.FileAttributes]::ReparsePoint)) { throw 'Refusing to remove an unexpected export directory.' }
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
