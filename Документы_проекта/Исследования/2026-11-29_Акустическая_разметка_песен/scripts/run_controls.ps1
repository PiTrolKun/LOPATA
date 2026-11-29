param(
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Work,
    [Parameter(Mandatory)][string]$Python,
    [Parameter(Mandatory)][string]$Components,
    [string]$Device = 'cpu'
)

$ErrorActionPreference = 'Stop'
$Repo = (Resolve-Path -LiteralPath $Repo).Path
$Python = (Resolve-Path -LiteralPath $Python).Path
$Components = (Resolve-Path -LiteralPath $Components).Path
$Work = [IO.Path]::GetFullPath($Work)
$env:PYTHONIOENCODING = 'utf-8'
$control = Join-Path $Work 'runs/controls'
$parts = Join-Path $control 'parts'
$null = New-Item -ItemType Directory -Path $parts -Force
$fixture = Join-Path (Split-Path -Parent $PSScriptRoot) 'fixtures/fixtures.json'
Copy-Item -LiteralPath $fixture -Destination (Join-Path $parts 'fixtures.json')

function Invoke-ResearchPython([string[]]$Arguments) {
    & $Python -B @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Research command failed ($LASTEXITCODE)." }
}

if (!(Test-Path -LiteralPath (Join-Path $Work 'historical-ctc/v3_ctc.ckpt'))) {
    throw 'Use prepare_historical_ctc.py with the same --work directory first.'
}
& powershell.exe -NoProfile -File (Join-Path $PSScriptRoot 'speak-controls.ps1') -Folder $parts
if ($LASTEXITCODE -ne 0) { throw "SAPI control creation failed ($LASTEXITCODE)." }
Invoke-ResearchPython @((Join-Path $PSScriptRoot 'make_controls.py'), $parts)

foreach ($split in 'development','holdout') {
    $result = Join-Path $Work "runs/controls-results/$split"
    foreach ($variant in 'mix','voice') {
        foreach ($mode in 'ctc','rnn-full','rnn-vad') {
            if ($variant -eq 'voice' -and $mode -eq 'rnn-vad') { continue }
            Invoke-ResearchPython @((Join-Path $PSScriptRoot 'infer.py'), '--repo', $Repo,
                '--components', $Components, '--work', $Work, '--root', $control,
                '--index', (Join-Path $control "$variant-index.json"), '--split', $split,
                '--mode', $mode, '--device', $Device, '--out', (Join-Path $result "$variant-$mode"))
        }
    }
    Invoke-ResearchPython @((Join-Path $PSScriptRoot 'compare.py'), '--repo', $Repo, '--work', $Work, '--split', $split)
}
Invoke-ResearchPython @((Join-Path $PSScriptRoot 'score_vad.py'), '--work', $Work)
