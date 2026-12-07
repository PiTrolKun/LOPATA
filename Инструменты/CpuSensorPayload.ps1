function Add-CpuSensorPayload([string]$PublishDirectory, [string]$Version) {
    $ErrorActionPreference = 'Stop'
    $root = Split-Path -Parent $PSScriptRoot
    $publish = (Resolve-Path -LiteralPath $PublishDirectory).Path
    $setupOutput = Join-Path $publish 'Setup'
    $build = Join-Path (Split-Path -Parent $publish) ('cpu-sensor-' + [Guid]::NewGuid().ToString('N'))
    $payload = Join-Path $build 'app'
    New-Item -ItemType Directory -Force -Path $build,$setupOutput | Out-Null

    $driver = Join-Path $build 'PawnIO_setup.exe'
    $driverUrl = 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe'
    Invoke-WebRequest -Uri $driverUrl -OutFile $driver -TimeoutSec 120
    if ((Get-FileHash -LiteralPath $driver).Hash -ne '1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032') {
        throw 'PawnIO setup SHA-256 does not match the official release.'
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $driver
    if ($signature.Status -ne 'Valid' -or
        $signature.SignerCertificate.Thumbprint -ne 'F380DCC9F706E2756A5047B832FFE719E1BC35F5') {
        throw 'The official PawnIO publisher signature could not be verified.'
    }

    $project = Join-Path $root 'Исходники/LOPATA.CpuSensor/LOPATA.CpuSensor.csproj'
    & dotnet publish $project -c Release -r win-x64 --self-contained true -o $payload -p:PublishReadyToRun=false
    if ($LASTEXITCODE -ne 0) { throw 'CPU temperature service publish failed.' }

    $terms = Join-Path $build 'CPU-sensor-licenses.txt'
    $licensePaths = @(
        'PawnIO-Installer-Terms.txt',
        'LibreHardwareMonitor-MPL-2.0.txt',
        'LibreHardwareMonitor-THIRD-PARTY-NOTICES.txt'
    )
    $licenseParts = foreach ($name in $licensePaths) {
        [IO.File]::ReadAllText((Join-Path $root "Исходники/AIHub/Licenses/texts/$name"))
    }
    [IO.File]::WriteAllText($terms, ($licenseParts -join ([Environment]::NewLine + [Environment]::NewLine)),
        [Text.UTF8Encoding]::new($true))
    $iscc = @(
        "$env:LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe",
        (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 6/ISCC.exe'),
        "$env:ProgramFiles/Inno Setup 6/ISCC.exe"
    ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$iscc) { throw 'Inno Setup 6 is required to package the CPU temperature service.' }
    $arguments = @(
        "/DServicePayload=$payload",
        "/DDriverSetup=$driver",
        "/DSensorLicense=$terms",
        "/DOutputDir=$setupOutput",
        "/DNumericVersion=$($Version -replace '-.*$', '')",
        (Join-Path $PSScriptRoot 'Installer/LOPATA.CpuSensor.iss')
    )
    & $iscc @arguments
    if ($LASTEXITCODE -ne 0) { throw 'CPU temperature setup compilation failed.' }
}
