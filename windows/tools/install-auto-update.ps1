# Registers the per-user "UsageWidgetAutoUpdate" logon task that runs auto-update.ps1
# hidden in the signed-in session (so it can start the widget's window), and starts it now.
# Safe to re-run. No admin needed.
param([string]$PublishExe)

$script = Join-Path $PSScriptRoot 'auto-update.ps1'
$hiddenLauncher = Join-Path $env:LOCALAPPDATA 'system-scripts\startup\Start-Hidden.vbs'

if (Test-Path -LiteralPath $hiddenLauncher) {
    $argLine = "`"$hiddenLauncher`" `"$script`""
    if ($PublishExe) { $argLine += " -PublishExe `"$PublishExe`"" }
    $action = New-ScheduledTaskAction -Execute 'C:\Windows\System32\wscript.exe' -Argument $argLine
} else {
    $argLine = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$script`""
    if ($PublishExe) { $argLine += " -PublishExe `"$PublishExe`"" }
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $argLine
}

$trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName 'UsageWidgetAutoUpdate' -Action $action -Trigger $trigger `
    -Principal $principal -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName 'UsageWidgetAutoUpdate'
Get-ScheduledTask -TaskName 'UsageWidgetAutoUpdate' | Select-Object TaskName, State
