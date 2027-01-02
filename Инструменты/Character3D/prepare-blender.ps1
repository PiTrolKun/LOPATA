# SPDX-License-Identifier: GPL-3.0-or-later
# Build input only. Never fetch at application startup or resolve a system installation.
[CmdletBinding()]
param([string]$Archive, [switch]$Download)
$ErrorActionPreference = 'Stop'
if ($Archive -and $Download) { throw 'Choose a local archive or -Download.' }
$name = 'blender-4.5.18-windows-x64.zip'
$hash = 'a30713554b8fe83e92114d7792a75cbc5204333b6edd886852c82195572a6c34'
$folder = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../Runtime/Character3D'))
$target = Join-Path $folder $name
function Confirm-OfficialArchive([string]$Path) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $hash) { throw 'Unexpected Blender package. Check source and version.' }
}
if (Test-Path -LiteralPath $target) {
    Confirm-OfficialArchive $target
    Write-Output "Verified $target"
    return
}
if (!$Archive -and !$Download) { throw 'Provide -Archive <path> or use -Download to obtain the official package.' }
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$stage = Join-Path $folder ([guid]::NewGuid().ToString('N') + '.partial')
try {
    if ($Download) {
        Invoke-WebRequest "https://download.blender.org/release/Blender4.5/$name" -OutFile $stage
    } else {
        Copy-Item -LiteralPath $Archive -Destination $stage
    }
    Confirm-OfficialArchive $stage
    [IO.File]::Move($stage, $target)
    Write-Output "Prepared $target"
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Force }
}
