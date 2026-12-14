[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ExePath,
    [string]$AppName = "Парижская коммуна — Удалёнка",
    [string]$IconPath = ""
)
$ErrorActionPreference = "Stop"
$ExePath = [IO.Path]::GetFullPath($ExePath)
if (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) { throw "EXE не найден: $ExePath" }
if ([string]::IsNullOrWhiteSpace($IconPath)) { $IconPath = Join-Path $PSScriptRoot "..\assets\branding\ParisCommune.ico" }
$IconPath = [IO.Path]::GetFullPath($IconPath)
$WshShell = New-Object -ComObject WScript.Shell
$Desktop = [Environment]::GetFolderPath("Desktop")
$StartMenu = Join-Path ([Environment]::GetFolderPath("Programs")) "Парижская коммуна"
New-Item -ItemType Directory -Force -Path $StartMenu | Out-Null
foreach ($linkPath in @((Join-Path $Desktop "$AppName.lnk"),(Join-Path $StartMenu "$AppName.lnk"))) {
    $Shortcut = $WshShell.CreateShortcut($linkPath)
    $Shortcut.TargetPath = $ExePath
    $Shortcut.WorkingDirectory = Split-Path -Parent $ExePath
    $Shortcut.IconLocation = "$IconPath,0"
    $Shortcut.Description = "Управление IT-инфраструктурой"
    $Shortcut.Save()
}
Write-Host "Созданы ярлыки рабочего стола и меню Пуск."
