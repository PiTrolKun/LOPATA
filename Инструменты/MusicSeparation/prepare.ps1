# Windows x64, MSVC 2022, CMake, Ninja, Vulkan SDK. Invoke from an x64 Developer Shell.
# Use a clean staging directory. Never replace the live runtime in this script.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string]$Msvc,
    [ValidateRange(1,32)][int]$Jobs = 6,
    [switch]$ExtractOnly
)
$ErrorActionPreference = 'Stop'
$revision = 'b677fc9b75177cc4cafb23a0912c0668f74039ee'
$sourceRoot = (Resolve-Path -LiteralPath $Source).Path
$stageRoot = [IO.Path]::GetFullPath($Stage)
if ((git -C $sourceRoot rev-parse HEAD) -ne $revision) { throw 'Unexpected audio.cpp revision' }
if (Test-Path -LiteralPath $stageRoot) { throw "Stage must be new: $stageRoot" }
[void][IO.Directory]::CreateDirectory($stageRoot)
$src = Join-Path $stageRoot 'src'
$build = Join-Path $stageRoot 'build'
$bundle = Join-Path $stageRoot ('MusicSeparation\' + $revision.Substring(0,12))
# Read the pinned tree, never the developer's checkout or the example recordings.
$zip = Join-Path $stageRoot 'source.zip'
git -C $sourceRoot archive --format=zip "--output=$zip" $revision -- LICENSE CMakeLists.txt app cmake external include model_specs src tests ':!*.wav' ':!*.mp3' ':!*.ogg' ':!*.flac' ':!*.m4a' ':!*.mp4'
if ($LASTEXITCODE) { throw 'Source export failed' }
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $src)
$utf8 = [Text.UTF8Encoding]::new($false,$true)
$cmake = Join-Path $src 'CMakeLists.txt'
$project = [IO.File]::ReadAllText($cmake,$utf8)
$boundary = $project.IndexOf('# C ABI (opt-in)',[StringComparison]::Ordinal)
if ($boundary -lt $project.IndexOf('add_executable(audiocpp_cli') -or $boundary -le 0) { throw 'CLI section missing' }
# Stop after the upstream CLI. Excludes HTTP server, embedded voices, UI and other tools.
[IO.File]::WriteAllText($cmake, $project.Substring(0,$boundary) + "# LOPATA: build only the command-line separator.$([Environment]::NewLine)",$utf8)
if ($ExtractOnly) { return }
if (!$env:VULKAN_SDK) { throw 'VULKAN_SDK is required' }
$runtime = @(& "$PSScriptRoot\..\MusicFlash\Get-MsvcFiles.ps1" -Directory $Msvc)
& cmake -S $src -B $build -G Ninja -DCMAKE_BUILD_TYPE=Release -DAUDIOCPP_MODEL_SET=custom -DAUDIOCPP_MODELS=htdemucs_6stems -DENGINE_ENABLE_VULKAN=ON -DENGINE_ENABLE_CUDA=OFF -DENGINE_ENABLE_METAL=OFF -DENGINE_ENABLE_HIP=OFF -DENGINE_ENABLE_NATIVE_CPU=OFF -DENGINE_ENABLE_LLAMAFILE=OFF -DGGML_AVX=OFF -DGGML_AVX2=OFF -DGGML_AVX512=OFF -DGGML_BMI2=OFF -DGGML_SSE42=OFF -DAUDIOCPP_BUILD_NATIVE_MODEL_MANAGER=OFF
if ($LASTEXITCODE) { throw 'CMake configuration failed' }
& cmake --build $build --target audiocpp_cli --parallel $Jobs
if ($LASTEXITCODE) { throw 'CLI build failed' }
$exe = Join-Path $build 'bin\audiocpp_cli.exe'
$deps = & dumpbin /nologo /dependents $exe
if ($LASTEXITCODE) { throw 'Cannot verify dependencies' }
$deps | Set-Content -LiteralPath "$stageRoot\dependents.txt" -Encoding utf8
$allowed = @($runtime.Name) + @('kernel32.dll','advapi32.dll','user32.dll','gdi32.dll','shell32.dll','ole32.dll',
    'version.dll','shlwapi.dll','vulkan-1.dll','ws2_32.dll','bcrypt.dll','ntdll.dll','setupapi.dll','ucrtbase.dll','psapi.dll')
foreach ($line in $deps) {
    $lib = $line.Trim()
    if ($lib -match '\.dll$' -and $lib -notin $allowed -and $lib -notlike 'api-ms-win-*') { throw "Unexpected dependency $lib" }
}
[void][IO.Directory]::CreateDirectory($bundle)
Copy-Item -LiteralPath $exe -Destination $bundle
foreach ($file in $runtime) { Copy-Item -LiteralPath $file.FullName -Destination $bundle }
$notices = [ordered]@{
    'audio.cpp' = 'LICENSE'
    'ggml' = 'external\ggml\LICENSE'
    'cjson' = 'external\cJSON\LICENSE'
    'libyaml' = 'external\libyaml\License'
    'sentencepiece' = 'external\sentencepiece\LICENSE'
    'utf8proc' = 'external\utf8proc\LICENSE.md'
}
foreach ($name in $notices.Keys) {
    Copy-Item -LiteralPath (Join-Path $src $notices[$name]) -Destination "$bundle\LICENSE-$name.txt"
}
$files = @(foreach ($file in Get-ChildItem -LiteralPath $bundle -File | Sort-Object Name) {
    [ordered]@{ Name=$file.Name; Bytes=$file.Length; Sha256=(Get-FileHash -LiteralPath $file.FullName).Hash }
})
$manifest = [ordered]@{ Revision=$revision; Family='htdemucs_6stems'; Backend='vulkan'; Adapter='cli-1'; Files=$files }
[IO.File]::WriteAllText("$bundle\manifest.json", ($manifest | ConvertTo-Json -Depth 4), $utf8)
Write-Host "Staged $bundle"
