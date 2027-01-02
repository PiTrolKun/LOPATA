#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('reports-synthetic-' + [Guid]::NewGuid().ToString('N'))
$script = Join-Path $PSScriptRoot '../../Инструменты/Reports/Setup-Reports.ps1'
$options = @{SheetId='synthetic_sheet_0000001';Environment='Test';PrivateRoot=$root;ClaspPath=(Join-Path $PSScriptRoot 'Stub-Clasp.ps1')}
function Test-ReportsRefusal([scriptblock]$Run,[string]$Expected) {
    try { & $Run | Out-Null }
    catch {
        if ($_.Exception.Message.Contains($Expected)) { return }
        throw
    }
    throw "Expected refusal $Expected"
}
$previous = $env:REPORTS_STUB_STATE
try {
    $env:REPORTS_STUB_STATE='start'
    $lines = @(& $script @options -Action Create)
    $id = 'synthetic_script_000001'
    $stage = $lines[-1].Split(' ')[-1]
    $candidate = Join-Path $root "Test/$stage/candidate/Binding.gs"
    $text = Get-Content -LiteralPath $candidate -Raw
    foreach ($item in $options.SheetId,"target = 'Test'",$id) { if (!$text.Contains($item)) { throw 'Binding failed' } }
    Test-ReportsRefusal { & $script @options -Action Create } 'Создание уже запрашивалось'
    & $script @options -ScriptId $id -Action Push -Stage $stage | Out-Null
    $env:REPORTS_STUB_STATE='edited'
    Test-ReportsRefusal { & $script @options -ScriptId $id -Action Push -Stage $stage } 'изменились данные проекта'
    $env:REPORTS_STUB_STATE='different'
    Test-ReportsRefusal { & $script @options -ScriptId $id -Action Prepare } 'Существующая привязка'
    $env:REPORTS_STUB_STATE='unknown'
    Test-ReportsRefusal { & $script @options -ScriptId $id -Action Prepare } 'посторонние файлы'
    $env:REPORTS_STUB_STATE='start'
    Add-Content -LiteralPath $candidate -Value 'changed'
    Test-ReportsRefusal { & $script @options -ScriptId $id -Action Push -Stage $stage } 'Изменилась проверенная копия'
    $options.Environment='Production'
    $lines = @(& $script @options -Action Prepare -ScriptId $id)
    $folder = $lines[-1].Split(' ')[-1]
    $live = Get-Content -LiteralPath (Join-Path $root "Production/$folder/candidate/Binding.gs") -Raw
    if (!$live.Contains("target = 'Production'")) { throw 'Production binding failed' }
    'Setup tests passed without external access.'
} finally {
    $env:REPORTS_STUB_STATE=$previous
    if (Test-Path -LiteralPath $root) {
        $resolved=(Resolve-Path -LiteralPath $root).Path
        $expected=Join-Path ([IO.Path]::GetTempPath()) 'reports-synthetic-'
        if ($resolved -cne $root -or !$resolved.StartsWith($expected,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe temporary folder' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
