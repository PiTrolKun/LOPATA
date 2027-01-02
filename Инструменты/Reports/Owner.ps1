#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'LopataReportsAdmin'
$export = Join-Path $PSScriptRoot 'owner/export.mjs'
Write-Host 'ЛОПАТА · Отчёты владельца' -ForegroundColor Cyan
Write-Host '1  Рабочая база'
Write-Host '2  Тестовая база'
$choice = Read-Host 'Выберите базу или нажмите Enter для выхода'
if ($choice -notin '1','2') { return }
$space = if ($choice -eq '1') { 'Production' } else { 'Test' }
$title = if ($choice -eq '1') { 'Рабочая база' } else { 'Тестовая база' }
$settings = Join-Path $root "$space/settings.json"
if (!(Test-Path -LiteralPath $settings -PathType Leaf)) { throw 'Для этого пользователя Windows выгрузка ещё не настроена.' }
$cfg = Get-Content -Raw -LiteralPath $settings | ConvertFrom-Json
$folder = (Resolve-Path -LiteralPath $cfg.folder).Path
if ($folder -ne (Join-Path $root "$space/Archive")) { throw 'Проверьте соответствие архива выбранной базе.' }
while ($true) {
    Write-Host ""
    Write-Host $title -ForegroundColor Cyan
    Write-Host $folder
    Write-Host '1  Скачать до 25 отчётов на ПК. Оставить их в Google'
    Write-Host '2  Сверить скачанную партию и убрать подтверждённые строки из Google'
    Write-Host '3  Показать папку архива'
    Write-Host '4  Сводка по сохранённым отчётам без подключения к сети'
    $action = Read-Host 'Выберите действие или нажмите Enter для выхода'
    switch ($action) {
        '1' { & node $export $settings --preview }
        '2' {
            $pending = @(Get-ChildItem -LiteralPath $folder -File -Filter 'reports-v2-*.pending')
            if ($pending.Count -ne 1) { Write-Host 'Сначала скачайте партию командой 1.'; continue }
            $batch = Get-Content -Raw -LiteralPath $pending[0].FullName | ConvertFrom-Json
            if ($batch.sha256 -cnotmatch '^[a-f0-9]{64}$') { throw 'Не удалось прочитать номер партии.' }
            Write-Host "В партии отчётов — $($batch.rows.Count). Убрать из Google только совпавшие с архивом строки?"
            if ((Read-Host 'Введите ДА для подтверждения') -eq 'ДА') {
                & node $export $settings --confirm-pending $batch.sha256
            }
        }
        '3' { Invoke-Item -LiteralPath $folder }
        '4' {
            $raw = & node $export $settings --summary
            if ($LASTEXITCODE -ne 0) { Write-Warning 'Сводку собрать не удалось.'; continue }
            $data = $raw | ConvertFrom-Json
            Write-Host "Сохранено пакетов — $($data.packets)"
            foreach ($m in $data.performance) {
                Write-Host "$($m.tool) · $($m.engine) · готово $($m.ok) · ошибок $($m.failed) · отменено $($m.canceled) · работа $($m.activeSec) с"
            }
            $states = @{
                ok = 'восстановлено'
                failed = 'сбой не устранён'
                unknown = 'итог неизвестен'
                pending = 'зафиксировано до завершения'
                resolved_ok = 'восстановлено'
                resolved_failed = 'завершено с ошибкой'
                resolved_unknown = 'итог неизвестен'
            }
            if ($data.errors) { Write-Host 'Зарегистрированные сбои' }
            foreach ($e in $data.errors) {
                Write-Host "$($e.tool) · $($e.stage) · $($e.code) · $($states[$e.recovery]) · $($e.count)"
            }
            if ($data.resolutions) { Write-Host 'Итоги ранее зарегистрированных сбоев (учтены отдельно)' }
            foreach ($e in $data.resolutions) {
                Write-Host "$($e.tool) · $($e.stage) · $($e.code) · $($states[$e.recovery]) · $($e.count)"
            }
        }
        default { return }
    }
}
