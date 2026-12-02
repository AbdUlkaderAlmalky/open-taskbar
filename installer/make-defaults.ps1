# Builds dist\defaults.json (the installer's out-of-box settings) from your current settings,
# with everything personal / machine-specific removed.
#   powershell -File installer\make-defaults.ps1
param(
    [string]$Source = "$env:APPDATA\OpenTaskbar\settings.json",
    [string]$Out = (Join-Path $PSScriptRoot "..\dist\defaults.json")
)
$s = Get-Content $Source -Raw | ConvertFrom-Json
$s.FirstRun = $true
$s.StartWithWindows = $false
$s.Shelf = @()
$s.Dock.Pinned = @()
$s.Dock.ImportedPins = $false
$s.Dock.AddedDownloadsStack = $false
$s.Claude.WeeklyTokenBudget = 0
$s.Claude.DataFolder = ""
$s.Claude.WeeklyResetDay = "Monday"
$s.Claude.WeeklyResetHour = 0
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$json = $s | ConvertTo-Json -Depth 10
[IO.File]::WriteAllText($Out, $json, (New-Object Text.UTF8Encoding $false))
"defaults written to $Out"
