# Run from a Visual Studio x64 developer PowerShell with CMake, Ninja, CUDA 12.8
# (including the nvml.h development header) and a Vulkan SDK containing glslc.
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Build,
    [string]$Workspace = (Split-Path (Split-Path $PSScriptRoot)),
    [int]$Jobs = 8,
    [string]$NvmlInclude = "",
    [string]$MsvcDirectory = ""
)
$ErrorActionPreference = 'Stop'
$revision = '83c10ad23774d71cc6796581c319b613bd7d42c3'
$ggml = '9b044a1dabb929ba14444fab3fdff5ddebe067ee'
$destination = Join-Path $Workspace ('Runtime\MusicFlash\' + $revision.Substring(0,12))
if (Test-Path -LiteralPath $destination) { throw "Preserve the previous runtime before installing into $destination" }
# Process-local VC++ and OpenMP. GPU drivers supply nvcuda.dll and the system Vulkan loader.
if (!$MsvcDirectory) { $MsvcDirectory = Join-Path $Workspace 'Runtime\EngineSets\003\sd\cpu' }
$msvc = & "$PSScriptRoot\Get-MsvcFiles.ps1" -Directory $MsvcDirectory
if ((git -C $Source rev-parse HEAD) -ne $revision -or
    (git -C "$Source\ggml" rev-parse HEAD) -ne $ggml) { throw 'Unexpected acemusic.cpp or ggml revision' }
$patch = Join-Path $PSScriptRoot 'lopata.patch'
$transcriberPatch = Join-Path $PSScriptRoot 'transcribe.patch'
$audioInputPatch = Join-Path $PSScriptRoot 'audio-input.patch'
foreach ($adapter in @($patch, $transcriberPatch, $audioInputPatch)) {
    git -C $Source apply --reverse --check $adapter 2>$null
    if ($LASTEXITCODE -ne 0) {
        git -C $Source apply --check $adapter
        if ($LASTEXITCODE -ne 0) { throw "Cannot apply the Windows adapter $adapter" }
        git -C $Source apply $adapter
        if ($LASTEXITCODE -ne 0) { throw "Flash adapter failed $adapter" }
    }
}
# The SDK header is a build input only. The driver library remains optional at runtime.
if (!$NvmlInclude) {
    $NvmlInclude = @("$env:CUDA_PATH\include", (Join-Path (Split-Path (Resolve-Path -LiteralPath $Source).Path) 'nvml')) +
        ($env:INCLUDE -split ';') | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'nvml.h')) } |
        Select-Object -First 1
}
if (!$NvmlInclude -or !(Test-Path -LiteralPath (Join-Path $NvmlInclude 'nvml.h'))) {
    throw 'Set -NvmlInclude to the CUDA NVML development header directory.'
}
$oldInclude = $env:INCLUDE
try {
    $env:INCLUDE = (Resolve-Path -LiteralPath $NvmlInclude).Path + ';' + $oldInclude
    [void][IO.Directory]::CreateDirectory($Build)
    & cl.exe /nologo /EHsc /std:c++17 /MD "/I$Source\tools" "/Fo$Build\test-placement.obj" "/Fe$Build\test-placement.exe" "$PSScriptRoot\test-placement.cpp"
    if ($LASTEXITCODE) { throw 'Flash placement test build failed.' }
    & "$Build\test-placement.exe"
    if ($LASTEXITCODE) { throw 'Flash placement tests failed.' }
    cmake -S $Source -B $Build -G Ninja '-DCMAKE_BUILD_TYPE=Release' '-DGGML_NATIVE=OFF' '-DGGML_BACKEND_DL=ON' '-DBUILD_SHARED_LIBS=ON' '-DGGML_CUDA=ON' '-DGGML_VULKAN=ON' '-DGGML_CPU_ALL_VARIANTS=ON' '-DCMAKE_CUDA_ARCHITECTURES=75-virtual;86-real;89-real;120-real' '-DGGML_CCACHE=OFF' '-DGGML_CUDA_FA_ALL_QUANTS=OFF'
    if ($LASTEXITCODE) { throw 'Flash configuration failed.' }
    cmake --build $Build --target am-synth am-transcribe am-tokenize neural-codec ggml-cuda ggml-vulkan ggml -j $Jobs
    if ($LASTEXITCODE) { throw 'Flash compile failed.' }
} finally { $env:INCLUDE = $oldInclude }
$native = @('am-synth.exe','am-transcribe.exe','am-tokenize.exe','neural-codec.exe',
            'ggml.dll','ggml-base.dll','ggml-cuda.dll','ggml-vulkan.dll','ggml-cpu-x64.dll')
$native += Get-ChildItem -LiteralPath $Build -File -Filter 'ggml-cpu-*.dll' | Where-Object Name -ne 'ggml-cpu-x64.dll' | Select-Object -ExpandProperty Name
$cuda = @('cudart64_12.dll','cublas64_12.dll','cublasLt64_12.dll')
$sourceFiles = @{}
foreach ($name in $native) { $sourceFiles[$name] = Join-Path $Build $name }
foreach ($name in $cuda) { $sourceFiles[$name] = Join-Path "$env:CUDA_PATH\bin" $name }
foreach ($file in $msvc) { $sourceFiles[$file.Name] = $file.FullName }
$sourceFiles['LICENSE-acemusic.txt'] = Join-Path $Source 'LICENSE'
$sourceFiles['LICENSE-ggml.txt'] = Join-Path $Source 'ggml\LICENSE'
foreach ($path in $sourceFiles.Values) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $path" }
}
[void][IO.Directory]::CreateDirectory($destination)
$files = foreach ($name in ($sourceFiles.Keys | Sort-Object)) {
    $out = Join-Path $destination $name
    [IO.File]::Copy($sourceFiles[$name], $out, $false)
    [ordered]@{ Name=$name; Bytes=(Get-Item -LiteralPath $out).Length; Sha256=(Get-FileHash -LiteralPath $out).Hash.ToLowerInvariant() }
}
$null = & "$PSScriptRoot\Get-MsvcFiles.ps1" -Directory $destination
[ordered]@{
    Revision=$revision; Ggml=$ggml; Adapter='lopata-1'; Patch=(Get-FileHash -LiteralPath $patch).Hash
    TranscriberPatch=(Get-FileHash -LiteralPath $transcriberPatch).Hash
    AudioInputPatch=(Get-FileHash -LiteralPath $audioInputPatch).Hash; Files=@($files)
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$destination\manifest.json" -Encoding utf8NoBOM
Write-Host "ACE Music runtime installed in $destination"
