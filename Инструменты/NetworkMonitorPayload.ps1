function Add-NetworkMonitorPayload([string]$PublishDirectory, [string]$Version) {
    $compiler = @(
        "$env:LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe",
        (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6/ISCC.exe'),
        "$env:ProgramFiles/Inno Setup 6/ISCC.exe"
    ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (!$compiler) { throw 'Inno Setup 6 is required to package the LOPATA network monitor.' }
    $numeric = [regex]::Match($Version, '^\d+\.\d+\.\d+').Value
    if (!$numeric) { throw 'The LOPATA network monitor needs a numeric product version.' }

    $work = Join-Path (Split-Path -Parent $PublishDirectory) 'network-monitor-publish'
    $setup = Join-Path $PublishDirectory 'Setup'
    New-Item -ItemType Directory -Force -Path $setup | Out-Null
    $root = Split-Path -Parent $PSScriptRoot
    $project = Join-Path $root 'Исходники/LOPATA.NetworkMonitor/LOPATA.NetworkMonitor.csproj'
    & dotnet publish $project -c Release -r win-x64 --self-contained true -o $work `
        -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None "-p:Version=$numeric"
    if ($LASTEXITCODE) { throw 'Could not build the LOPATA network monitor.' }

    & $compiler "/DServicePayload=$work" "/DOutputDir=$setup" "/DNumericVersion=$numeric" `
        (Join-Path $PSScriptRoot 'Installer/LOPATA.NetworkMonitor.iss')
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath (Join-Path $setup 'LOPATA.NetworkMonitor.Setup.exe') -PathType Leaf)) {
        throw 'Could not package the LOPATA network monitor.'
    }
}
