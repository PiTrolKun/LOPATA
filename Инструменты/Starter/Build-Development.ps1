# The Codex stdio host can outlive the WPF window. Keep its loaded images alive
# while giving MSBuild writable copies at the original Debug paths.
function Open-LopataDevBuildLock {
    param([string]$Path)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try {
            return [IO.File]::Open($Path, 'OpenOrCreate', 'ReadWrite', 'None')
        } catch [IO.IOException] {
            # AgentInstallation reads the lock briefly when polling for a new build.
            if (($_.Exception.HResult -band 65535) -notin 32,33 -or $timer.ElapsedMilliseconds -ge 3000) { throw }
            Start-Sleep -Milliseconds 100
        }
    }
}

function Get-LopataDevAgentImages {
    param([string]$Directory)
    $hostPath = Join-Path $Directory 'Lopata.Agent.exe'
    foreach ($agent in Get-Process -Name 'Lopata.Agent' -ErrorAction SilentlyContinue) {
        try {
            if ($agent.Path -ine $hostPath) { continue }
            foreach ($module in $agent.Modules) {
                $file = $module.FileName
                if ([IO.Path]::GetDirectoryName($file) -ieq $Directory -and
                    ($file -ieq $hostPath -or [IO.Path]::GetExtension($file) -ieq '.dll')) {
                    $file
                }
            }
        } catch [InvalidOperationException] { continue } # Process exited during enumeration.
        catch [ComponentModel.Win32Exception] { continue }
    }
}

function Invoke-LopataDevBuild {
    param([string]$OutputDirectory, [scriptblock]$Build)
    $directory = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\')
    $state = Join-Path $directory '.lopata-update'
    $stateInfo = [IO.Directory]::CreateDirectory($state)
    if ($stateInfo.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Invalid build lock directory: $state" }
    $lock = Open-LopataDevBuildLock (Join-Path $state 'update.lock')
    $retired = @{}
    try {
        # A previous image can be removed only after its owning host has exited.
        foreach ($item in Get-ChildItem -LiteralPath $state -File -Filter 'dev-*.loaded') {
            if ($item.Name -cnotmatch '^dev-[0-9a-f]{32}\.loaded$' -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
            try { [IO.File]::Delete($item.FullName) }
            catch [UnauthorizedAccessException] { }
            catch [IO.IOException] { }
        }
        foreach ($path in @(Get-LopataDevAgentImages $directory | Sort-Object -Unique)) {
            # A host may still report the original name after a previous replacement.
            try {
                [IO.File]::Open($path, 'Open', 'Write', 'ReadWrite,Delete').Dispose()
                continue
            } catch [IO.IOException] {
                if (($_.Exception.HResult -band 65535) -ne 32) { throw }
            }
            $stem = Join-Path $state ('dev-' + [Guid]::NewGuid().ToString('N'))
            $copy = "$stem.copy"
            $old = "$stem.loaded"
            try {
                [IO.File]::Copy($path, $copy)
                [IO.File]::Replace($copy, $path, $old)
                $retired[$path] = $old
                Write-Host "Prepared writable copy for active dev agent: $([IO.Path]::GetFileName($path))"
            } finally {
                if ([IO.File]::Exists($copy)) { [IO.File]::Delete($copy) }
            }
        }
        & $Build
    } catch {
        foreach ($path in $retired.Keys) {
            try { [IO.File]::Copy($retired[$path], $path, $true) }
            catch { Write-Warning "Could not restore $path from $($retired[$path]): $_" }
        }
        throw
    } finally {
        $lock.Dispose()
    }
}
