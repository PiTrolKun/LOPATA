$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\Starter\Build-Development.ps1')

# Stand-in for loaded images. Deny writes, but allow the same rename as a mapped DLL.
$stand = Join-Path ([IO.Path]::GetTempPath()) ('Lopata-DevBuild-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stand)
$image = Join-Path $stand 'LOPATA.Recovery.dll'
$other = Join-Path $stand 'Other.dll'
$state = Join-Path $stand '.lopata-update'
$guard = Join-Path $state 'update.lock'
function Get-LopataDevAgentImages {
    param([string]$Directory)
    if ($Directory -cne $stand) { throw 'Unexpected output directory' }
    $image
    $image
}

$handle = $null
try {
    [IO.File]::WriteAllText($image, 'previous')
    [IO.File]::WriteAllText($other, 'unchanged')
    $handle = [IO.File]::Open($image, 'Open', 'Read', 'Read,Delete')
    try {
        Invoke-LopataDevBuild $stand {
            try {
                [IO.File]::Open($guard, 'Open', 'Read', 'ReadWrite').Dispose()
                throw 'Expected an exclusive update lock'
            } catch [IO.IOException] {
                if (($_.Exception.HResult -band 65535) -ne 32) { throw }
            }
            [IO.File]::WriteAllText($image, 'partial')
            throw 'Test build failed'
        }
        throw 'Failure was ignored'
    } catch {
        if ($_.Exception.Message -cne 'Test build failed') { throw }
    }
    if ([IO.File]::ReadAllText($image) -cne 'previous') { throw 'Failed build did not restore the image' }
    [IO.File]::Open($guard, 'Open', 'ReadWrite', 'None').Dispose()

    Invoke-LopataDevBuild $stand { [IO.File]::WriteAllText($image, 'new') }
    if ([IO.File]::ReadAllText($image) -cne 'new') { throw 'Updated image missing' }
    if ([IO.File]::ReadAllText($other) -cne 'unchanged') { throw 'Unrelated file changed' }
    if ($handle.ReadByte() -ne [int][char]'p') { throw 'Old handle no longer reads previous image' }
    $handle.Dispose()
    Invoke-LopataDevBuild $stand { }
    if (@(Get-ChildItem -LiteralPath $state -Filter 'dev-*').Count) { throw 'Temporary images were not released' }

    $busy = [IO.File]::Open($guard, 'Open', 'ReadWrite', 'None')
    try {
        Invoke-LopataDevBuild $stand { throw 'Concurrent build started' }
        throw 'Expected a lock conflict'
    } catch [IO.IOException] {
        if (($_.Exception.HResult -band 65535) -ne 32) { throw }
    } finally { $busy.Dispose() }
    Write-Host 'Development build lock, rollback, live handle, retry, cleanup and concurrent launch passed.'
} finally {
    if ($handle) { $handle.Dispose() }
    foreach ($file in $image, $other, $guard) { [IO.File]::Delete($file) }
    if ([IO.Directory]::Exists($state)) { [IO.Directory]::Delete($state) }
    [IO.Directory]::Delete($stand)
}
