# Keeps the installed Usage Widget in step with the latest local publish.
# Runs hidden at logon (see install-auto-update.ps1). Every poll it compares the publish
# exe with %LOCALAPPDATA%\UsageWidget\UsageWidget.exe; when the publish build differs and
# is not an older version, it exits the running widget, installs the new exe (keeping
# .previous/.previous2 backups) and starts it again.
# On BigBoy the publish folder is the repo build output; on machine1 it is the Syncthing
# mirror of the same folder, so one `dotnet publish` on BigBoy updates both PCs.
param(
    [string]$PublishExe = (Join-Path $PSScriptRoot '..\UsageWidget.App\bin\Release\net8.0-windows10.0.17763.0\win-x64\publish\UsageWidget.exe'),
    [int]$PollSeconds = 30,
    [switch]$Once
)

$ErrorActionPreference = 'Stop'
$installDir = Join-Path $env:LOCALAPPDATA 'UsageWidget'
$installed = Join-Path $installDir 'UsageWidget.exe'
$log = Join-Path $installDir 'auto-update.log'

function Write-Log([string]$message) {
    $line = '{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $message
    Add-Content -Path $log -Value $line -Encoding utf8
}

function Get-FileVersionOf([string]$path) {
    $raw = (Get-Item $path).VersionInfo.FileVersion
    try { return [version]$raw } catch { return [version]'0.0' }
}

function Test-Stable([string]$path) {
    # A publish or Syncthing transfer still in progress changes size or time between looks.
    $a = Get-Item $path; Start-Sleep -Seconds 5; $b = Get-Item $path
    return $a.Length -eq $b.Length -and $a.LastWriteTimeUtc -eq $b.LastWriteTimeUtc
}

function Update-Once {
    if (-not (Test-Path $PublishExe)) { return }
    if ((Test-Path $installed) -and
        (Get-FileHash $PublishExe).Hash -eq (Get-FileHash $installed).Hash) { return }
    if (-not (Test-Stable $PublishExe)) { return }
    $newVersion = Get-FileVersionOf $PublishExe
    if (Test-Path $installed) {
        $oldVersion = Get-FileVersionOf $installed
        if ($newVersion -lt $oldVersion) { return }
    }

    $running = @(Get-Process UsageWidget -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and ($_.Path -ieq $installed) })
    $running | Stop-Process -Force
    $running | ForEach-Object { $_.WaitForExit(10000) | Out-Null }

    New-Item -ItemType Directory -Force -Path $installDir | Out-Null
    $previous = Join-Path $installDir 'UsageWidget.previous.exe'
    if (Test-Path $installed) {
        if (Test-Path $previous) { Copy-Item $previous (Join-Path $installDir 'UsageWidget.previous2.exe') -Force }
        Copy-Item $installed $previous -Force
    }
    Copy-Item $PublishExe $installed -Force
    Start-Process -FilePath $installed
    Write-Log "Installed $newVersion (was running: $($running.Count -gt 0))"
}

do {
    try { Update-Once }
    catch { try { Write-Log "Update failed: $($_.Exception.Message)" } catch { } }
    if ($Once) { break }
    Start-Sleep -Seconds $PollSeconds
} while ($true)
