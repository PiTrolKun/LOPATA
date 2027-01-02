# Only official packaging may compile the reporting transport. An empty deployment is deliberately offline.
function Get-ReportPackageOptions([bool]$Stand, [string]$Deployment) {
    if ($Deployment -and ($Stand -or $Deployment -cnotmatch '^[A-Za-z0-9_-]{20,200}$')) {
        throw 'A report deployment requires a valid, explicit official build.'
    }
    if ($Deployment -and [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Deployment))) -ceq '2E4F976506C0EDDBA161470CDF9165C087C043BFE602479CC23F749DE8C70AF6') {
        throw 'Test reception cannot be used for official packaging.'
    }
    $symbols = if ($Stand) { 'UPDATE_STAND' } elseif ($Deployment) { 'LOPATA_REPORTS' } else { '' }
    @("-p:DefineConstants=$symbols", "-p:LopataOfficialPackage=$(!$Stand)", "-p:ReportDeploymentId=$Deployment")
}

function Assert-ReportPackage([string]$Directory, [bool]$Stand, [string]$Deployment) {
    $null = Get-ReportPackageOptions $Stand $Deployment
    $file = Join-Path $Directory 'AIHub.dll'
    $stream = [IO.File]::OpenRead($file)
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $found = @{}
        foreach ($handle in $reader.GetAssemblyDefinition().GetCustomAttributes()) {
            $attribute = $reader.GetCustomAttribute($handle)
            $bytes = $reader.GetBlobBytes($attribute.Value)
            if ($bytes.Length -lt 5 -or $bytes[0] -ne 1 -or $bytes[1] -ne 0) { continue }
            foreach ($key in @('LopataPackageOrigin','LopataOfficialReportsV2','LopataTestReportsV2')) {
                if ($bytes[2] -ne $key.Length -or $bytes.Length -lt ($key.Length+5) -or
                    [Text.Encoding]::UTF8.GetString($bytes,3,$key.Length) -cne $key) { continue }
                $blob = $reader.GetBlobReader($attribute.Value)
                $null = $blob.ReadUInt16()
                $null = $blob.ReadSerializedString()
                $found[$key] = $blob.ReadSerializedString()
            }
        }
        $sender = $false
        foreach ($handle in $reader.TypeDefinitions) {
            $type = $reader.GetTypeDefinition($handle)
            if ($reader.GetString($type.Name) -ceq 'OfficialReports') { $sender = $true; break }
        }
        if ($found.ContainsKey("LopataTestReportsV2") -or ($Stand -and $found.Count) -or (!$Stand -and $found.LopataPackageOrigin -cne 'official-v2') -or
            $sender -ne [bool]$Deployment -or [string]$found.LopataOfficialReportsV2 -cne $Deployment) {
            throw 'Unexpected report transport, deployment or build origin. Rebuild the correct payload.'
        }
    }
    finally { if ($pe) { $pe.Dispose() }; $stream.Dispose() }
}
