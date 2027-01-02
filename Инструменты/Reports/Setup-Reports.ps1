#requires -Version 7.0
# Developer machine only. Remote copies and generated bindings stay outside Git.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Test','Production')][string]$Environment,
    [Parameter(Mandatory)][ValidateSet('Create','Prepare','Push')][string]$Action,
    [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]{20,256}$')][string]$SheetId,
    [ValidatePattern('^[a-zA-Z0-9_-]{20,256}$')][string]$ScriptId,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$Stage,
    [string]$ClaspPath = (Join-Path $env:LOCALAPPDATA 'LOPATA-Reports-Owner/node_modules/.bin/clasp.cmd'),
    [string]$AuthFile,
    [string]$PrivateRoot = (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'LopataReportsAdmin')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:clasp_config_project -or $env:clasp_config_ignore) { throw 'Проверьте переопределение проекта или списка файлов clasp.' }
if ($AuthFile) { $AuthFile = (Resolve-Path -LiteralPath $AuthFile).Path }
$Environment = if ($Environment -eq 'Test') { 'Test' } else { 'Production' }
$Clasp = (Get-Command -Name $ClaspPath -CommandType Application,ExternalScript -ErrorAction Stop |
    Select-Object -First 1).Source
$base = [IO.Path]::GetFullPath($PrivateRoot)
if ($base.StartsWith('\\')) { throw 'Нужна частная локальная папка.' }
$directory = [IO.DirectoryInfo]::new($base)
while ($directory) {
    if ((Test-Path -LiteralPath (Join-Path $directory.FullName '.git')) -or
        ($directory.Exists -and $directory.LinkTarget)) { throw 'Храните служебные копии вне репозиториев и ссылок.' }
    $directory = $directory.Parent
}
$homePath = Join-Path $base $Environment
$source = Join-Path $PSScriptRoot 'apps-script'
$session = Join-Path $homePath ([Guid]::NewGuid().ToString('N'))
New-Item -Path $session -ItemType Directory | Out-Null

function Invoke-ReportsClasp([string]$Folder,[string[]]$Arguments,[string]$Log) {
    Push-Location -LiteralPath $Folder
    try {
        $script:LASTEXITCODE = 0
        if ($AuthFile) { $Arguments = @('--auth',$AuthFile) + $Arguments }
        $result = & $Clasp @Arguments
        if (!$? -or $LASTEXITCODE -ne 0) { throw "clasp $($Arguments[0]) не завершил команду. Сначала проверьте состояние проекта." }
        [string]($result -join [Environment]::NewLine) | Set-Content -LiteralPath $Log -Encoding utf8NoBOM
    } finally { Pop-Location }
}

function Get-ReportsDigest([string]$Folder) {
    $lines = foreach ($file in (Get-ChildItem -LiteralPath $Folder -Force | Sort-Object Name)) {
        if ($file.PSIsContainer -or $file.LinkTarget) { throw 'Лишняя папка или ссылка в проекте.' }
        if ($file.Name -ne '.clasp.json') { $file.Name + ' ' + (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
    }
    return $lines -join [Environment]::NewLine
}

function Confirm-ReportsBinding([string]$Folder,[string]$Id) {
    $meta = Get-Content -LiteralPath (Join-Path $Folder '.clasp.json') -Raw | ConvertFrom-Json
    if ($meta.scriptId -cne $Id) { throw 'Не совпадает идентификатор проекта.' }
}

function New-ReportsSnapshot([string]$Dir,[string]$Id) {
    $before = Join-Path $Dir 'before'
    New-Item -Path $before -ItemType Directory | Out-Null
    Invoke-ReportsClasp $before @('clone-script',$Id) (Join-Path $Dir 'clone.txt')
    Confirm-ReportsBinding $before $Id
    Invoke-ReportsClasp $before @('list-versions') (Join-Path $Dir 'versions.txt')
    Invoke-ReportsClasp $before @('list-deployments') (Join-Path $Dir 'deployments.txt')
    foreach ($file in (Get-ChildItem -LiteralPath $before -Force)) {
        if ($file.Name -cin '.clasp.json','appsscript.json') { continue }
        if ($file.PSIsContainer -or $file.LinkTarget -or $file.Name -cnotmatch '^(Binding|Schema|Code|Owner)\.(js|gs)$') {
            throw 'В проекте есть посторонние файлы. Сохранена копия, отправка отменена.'
        }
        if ($file.BaseName -ceq 'Binding') {
            $binding = Get-Content -LiteralPath $file.FullName -Raw -Encoding utf8
            if (!$binding.Contains("scriptId = '$Id', sheetId = '$SheetId', target = '$Environment'")) {
                throw 'Существующая привязка относится к другой таблице, среде или проекту.'
            }
        }
    }
    return $before
}

function New-ReportsStage([string]$Dir,[string]$Id) {
    $stagePath = Join-Path $Dir 'candidate'
    New-Item -Path $stagePath -ItemType Directory | Out-Null
    foreach ($name in 'appsscript.json','Schema.gs','Code.gs','Owner.gs') {
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination $stagePath
    }
    $template = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'owner/Binding.template') -Encoding utf8 -Raw
    $binding = $template.Replace('__SCRIPT_ID__',$Id).Replace('__SHEET_ID__',$SheetId).Replace('__ENVIRONMENT__',$Environment)
    Set-Content -LiteralPath (Join-Path $stagePath 'Binding.gs') -Value $binding -Encoding utf8NoBOM
    @{scriptId=$Id;rootDir='.';scriptExtensions=@('.js','.gs');htmlExtensions=@('.html');jsonExtensions=@('.json')} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stagePath '.clasp.json') -Encoding utf8NoBOM
    Invoke-ReportsClasp $stagePath @('show-file-status','--json') (Join-Path $Dir 'status.json')
    $files = (Get-Content -LiteralPath (Join-Path $Dir 'status.json') -Raw | ConvertFrom-Json).filesToPush
    $names = @($files | ForEach-Object { Split-Path -Leaf $_ } | Sort-Object)
    if (($names -join ',') -cne 'appsscript.json,Binding.gs,Code.gs,Owner.gs,Schema.gs') {
        throw 'Не совпадает список файлов для сохранения.'
    }
    return $stagePath
}

Invoke-ReportsClasp $session @('--version') (Join-Path $session 'clasp.txt')
if ((Get-Content -LiteralPath (Join-Path $session 'clasp.txt') -Raw).Trim() -ne '3.4.1') {
    throw 'Для этого сценария подготовлен @google/clasp 3.4.1.'
}
Invoke-ReportsClasp $session @('show-authorized-user','--json') (Join-Path $session 'account.json')
$account = Get-Content -LiteralPath (Join-Path $session 'account.json') -Raw | ConvertFrom-Json -AsHashtable
if (!$account.loggedIn -or !$account.email) { throw 'Войдите в аккаунт владельца через clasp и проверьте доступ к адресу почты.' }
if ($Action -eq 'Create') {
    if ($ScriptId -or $Stage) { throw 'Режим Create предназначен для нового привязанного проекта.' }
    $claim = Join-Path $homePath 'create-request.json'
    if (Test-Path -LiteralPath $claim) { throw 'Создание уже запрашивалось. Проверьте проект в таблице и используйте Prepare.' }
    $bound = Join-Path $session 'created'
    New-Item -Path $bound -ItemType Directory | Out-Null
    New-Item -Path $claim -ItemType File -Value (@{folder=$bound;sheetId=$SheetId} | ConvertTo-Json) | Out-Null
    Invoke-ReportsClasp $bound @('create-script','--title',"LOPATA Reports $Environment",'--parentId',$SheetId) (Join-Path $session 'created.txt')
    $ScriptId = (Get-Content -LiteralPath (Join-Path $bound '.clasp.json') -Raw | ConvertFrom-Json).scriptId
}
if (!$ScriptId -or $ScriptId -cnotmatch '^[a-zA-Z0-9_-]{20,256}$') { throw 'Укажите идентификатор скрипта.' }
if ($Action -eq 'Push' -and !$Stage) { throw 'Сначала подготовьте и проверьте копию через Prepare.' }
$old = New-ReportsSnapshot $session $ScriptId
$new = New-ReportsStage $session $ScriptId
$hashes = @{id=$ScriptId;sheet=$SheetId;before=(Get-ReportsDigest $old);candidate=(Get-ReportsDigest $new)}
$hashes | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $session 'hashes.json') -Encoding utf8NoBOM
if ($Action -ne 'Push') {
    Write-Output "Сверьте аккаунт, проект, исходники, список файлов, версии и развёртывания в папке $session"
    Write-Output ('Для Push укажите -ScriptId ' + $ScriptId + ' -Stage ' + (Split-Path -Leaf $session))
    return
}

$approved = Join-Path $homePath $Stage
$review = Get-Content -LiteralPath (Join-Path $approved 'hashes.json') -Raw | ConvertFrom-Json
foreach ($key in $hashes.Keys) {
    if ($review.$key -cne $hashes[$key]) { throw 'После проверки изменились данные проекта. Сверьте обе копии заново.' }
}
if ($review.before -cne (Get-ReportsDigest (Join-Path $approved 'before')) -or
    $review.candidate -cne (Get-ReportsDigest (Join-Path $approved 'candidate'))) { throw 'Изменилась проверенная копия.' }
foreach ($file in 'account.json','versions.txt','deployments.txt') {
    if ((Get-Content -LiteralPath (Join-Path $approved $file) -Raw) -cne (Get-Content -LiteralPath (Join-Path $session $file) -Raw)) {
        throw 'Изменился аккаунт, версии или развёртывания. Сверьте проект заново.'
    }
}
Confirm-ReportsBinding $new $ScriptId
Invoke-ReportsClasp $new @('push','--force') (Join-Path $session 'push.txt')
Write-Output 'Код сохранён. Откройте редактор и выполните configureClosed только при первичной настройке.'
Write-Output 'Развёртывания и настройки приёма остаются без изменений.'
