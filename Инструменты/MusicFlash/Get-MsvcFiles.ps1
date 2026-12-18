# The four x64 dependencies of am-*.exe, neural-codec.exe and ggml-*.dll.
# Same unmodified redistributables as EngineSets/003/sd/cpu in 0.10.105-beta.
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$hashes = [ordered]@{
    'msvcp140.dll'       = '0f885b509a685d2bbfa652fed26b5fb31d88fbdab0a978c641d1c7b8aa460aa9'
    'vcruntime140.dll'   = 'd5e4d9a3e835fa679450145d6a7d94e36573a509317111904d9b3712c30d9066'
    'vcruntime140_1.dll' = '1f2d41c4aa5db0bc33ebf7b66d72943a817d7ce6cbe880502a9403823633093f'
    'vcomp140.dll'       = '55aba23cdcd6484fbb06f4155b8ca75adfce7a881f10afd0c49457165e677164'
}
foreach ($name in $hashes.Keys) {
    $file = Get-Item -LiteralPath (Join-Path $Directory $name)
    if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $hashes[$name] -or
        $file.VersionInfo.FileVersion -ne '14.44.35211.0' -or
        (Get-AuthenticodeSignature -LiteralPath $file.FullName).Status -ne 'Valid') {
        throw "Unexpected Visual C++ redistributable: $($file.FullName)"
    }
    $file
}
