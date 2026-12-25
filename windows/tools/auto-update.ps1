# Keeps the installed Usage Widget in step with the latest local publish.
# Runs hidden at logon (see install-auto-update.ps1). Watches the publish folder via
# FileSystemWatcher (with a slow fallback poll) and compares file metadata before hashing;
# when the publish build differs and is not an older version, it exits the running widget,
# installs the new exe (keeping .previous/.previous2 backups) and starts it again.
# On BigBoy the publish folder is the repo build output; on machine1 it is the Syncthing
# mirror of the same folder, so one `dotnet publish` on BigBoy updates both PCs.
param(
    [string]$PublishExe = (Join-Path $PSScriptRoot '..\UsageWidget.App\bin\Release\net8.0-windows10.0.17763.0\win-x64\publish\UsageWidget.exe'),
    [int]$PollSeconds = 300,
    [switch]$Once
)

$ErrorActionPreference = 'Stop'
$publishFullPath = [IO.Path]::GetFullPath($PublishExe)
$publishDir = Split-Path -Parent $publishFullPath
$publishName = Split-Path -Leaf $publishFullPath
$installDir = Join-Path $env:LOCALAPPDATA 'UsageWidget'
$installed = Join-Path $installDir 'UsageWidget.exe'
$log = Join-Path $installDir 'auto-update.log'

$script:lastCheckedKey = $null
$script:hashCache = @{}

function Write-Log([string]$message) {
    $line = '{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $message
    Add-Content -Path $log -Value $line -Encoding utf8
}

function Get-FileVersionOf([string]$path) {
    $raw = (Get-Item -LiteralPath $path).VersionInfo.FileVersion
    try { return [version]$raw } catch { return [version]'0.0' }
}

function Get-CachedHash([IO.FileInfo]$item) {
    $key = '{0}|{1}|{2}' -f $item.FullName, $item.Length, $item.LastWriteTimeUtc.Ticks
    if ($script:hashCache.ContainsKey($key)) { return $script:hashCache[$key] }
    if ($script:hashCache.Count -ge 4) { $script:hashCache.Clear() }
    $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
    $script:hashCache[$key] = $hash
    return $hash
}

function Test-Stable([string]$path) {
    # A publish or Syncthing transfer still in progress changes size or time between looks.
    $a = Get-Item -LiteralPath $path
    Start-Sleep -Seconds 5
    if (-not (Test-Path -LiteralPath $path)) { return $false }
    $b = Get-Item -LiteralPath $path
    return $a.Length -eq $b.Length -and $a.LastWriteTimeUtc -eq $b.LastWriteTimeUtc
}

function Update-Once {
    if (-not (Test-Path -LiteralPath $publishFullPath)) { return 'Missing' }
    $pub = Get-Item -LiteralPath $publishFullPath
    $hasInstalled = Test-Path -LiteralPath $installed
    $inst = if ($hasInstalled) { Get-Item -LiteralPath $installed } else { $null }

    if ($hasInstalled) {
        $pairKey = '{0}|{1}|{2}|{3}' -f $pub.Length, $pub.LastWriteTimeUtc.Ticks, $inst.Length, $inst.LastWriteTimeUtc.Ticks
        if ($pairKey -eq $script:lastCheckedKey) { return 'UpToDate' }
        # Copy-Item preserves LastWriteTimeUtc and Length; skip SHA-256 when metadata matches identically.
        if ($pub.Length -eq $inst.Length -and $pub.LastWriteTimeUtc -eq $inst.LastWriteTimeUtc) {
            $script:lastCheckedKey = $pairKey
            return 'UpToDate'
        }
    }

    if (-not (Test-Stable $publishFullPath)) { return 'Unstable' }
    $pub = Get-Item -LiteralPath $publishFullPath
    $hasInstalled = Test-Path -LiteralPath $installed
    $pairKey = $null
    if ($hasInstalled) {
        $inst = Get-Item -LiteralPath $installed
        $pairKey = '{0}|{1}|{2}|{3}' -f $pub.Length, $pub.LastWriteTimeUtc.Ticks, $inst.Length, $inst.LastWriteTimeUtc.Ticks
        if ((Get-CachedHash $pub) -eq (Get-CachedHash $inst)) {
            $script:lastCheckedKey = $pairKey
            return 'UpToDate'
        }
    }

    $newVersion = Get-FileVersionOf $publishFullPath
    if ($hasInstalled) {
        $oldVersion = Get-FileVersionOf $installed
        if ($newVersion -lt $oldVersion) {
            $script:lastCheckedKey = $pairKey
            return 'SkippedOlder'
        }
    }

    $running = @(Get-Process UsageWidget -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and ($_.Path -ieq $installed) })
    $running | Stop-Process -Force
    $running | ForEach-Object { $_.WaitForExit(10000) | Out-Null }

    New-Item -ItemType Directory -Force -Path $installDir | Out-Null
    $previous = Join-Path $installDir 'UsageWidget.previous.exe'
    if (Test-Path -LiteralPath $installed) {
        if (Test-Path -LiteralPath $previous) { Copy-Item -LiteralPath $previous -Destination (Join-Path $installDir 'UsageWidget.previous2.exe') -Force }
        Copy-Item -LiteralPath $installed -Destination $previous -Force
    }
    Copy-Item -LiteralPath $publishFullPath -Destination $installed -Force
    Start-Process -FilePath $installed

    $newInst = Get-Item -LiteralPath $installed
    $script:lastCheckedKey = '{0}|{1}|{2}|{3}' -f $pub.Length, $pub.LastWriteTimeUtc.Ticks, $newInst.Length, $newInst.LastWriteTimeUtc.Ticks
    Write-Log "Installed $newVersion (was running: $($running.Count -gt 0))"
    return 'Installed'
}

function Wait-ForPublishChange([int]$timeoutSeconds) {
    $waitMs = [Math]::Max(1, $timeoutSeconds) * 1000
    if (-not (Test-Path -LiteralPath $publishDir -PathType Container)) {
        Start-Sleep -Seconds ([Math]::Min([Math]::Max(1, $timeoutSeconds), 30))
        return
    }
    $watcher = $null
    try {
        # Watch '*' in the dedicated publish folder: on .NET Framework 4.8, filtering by the
        # target filename can miss atomic temp-file renames (e.g. Syncthing .tmp -> .exe).
        $watcher = New-Object System.IO.FileSystemWatcher $publishDir, '*'
        $watcher.NotifyFilter = [IO.NotifyFilters]::FileName -bor [IO.NotifyFilters]::Size -bor [IO.NotifyFilters]::LastWrite
        $watcher.IncludeSubdirectories = $false
        $null = $watcher.WaitForChanged([IO.WatcherChangeTypes]::All, $waitMs)
    } catch {
        Start-Sleep -Seconds ([Math]::Min([Math]::Max(1, $timeoutSeconds), 30))
    } finally {
        if ($watcher) { $watcher.Dispose() }
    }
}

do {
    $status = 'UpToDate'
    try { $status = Update-Once }
    catch { try { Write-Log "Update failed: $($_.Exception.Message)" } catch { } }
    if ($Once) { break }
    if ($status -eq 'Unstable') {
        Start-Sleep -Seconds 5
    } else {
        Wait-ForPublishChange -timeoutSeconds $PollSeconds
    }
} while ($true)
