[CmdletBinding()]
param(
    [ValidateSet("win-x64","win-arm64")]
    [string]$Runtime = "win-x64",
    [switch]$SelfContained = $true,
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Solution = Join-Path $Root "ParisCommuneRemote.sln"
$Out = Join-Path $Root "release"
$Version = "0.8.0"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET SDK 8 не найден. Установите .NET 8 SDK на Windows и повторите запуск."
}
$sdks = dotnet --list-sdks
if (-not ($sdks -match '^8\.')) {
    throw "Для проекта требуется .NET SDK 8. Установленные SDK: $($sdks -join ', ')"
}

dotnet restore $Solution
if ($LASTEXITCODE -ne 0) { throw "dotnet restore завершился с ошибкой." }

$targets = @(
    @{ Name="ParisCommune.ControlCenter"; Project="src\ParisCommune.Client\ParisCommune.Client.csproj" },
    @{ Name="ParisCommune.DesktopAgent"; Project="src\ParisCommune.DesktopAgent\ParisCommune.DesktopAgent.csproj" }
)
foreach ($target in $targets) {
    $project = Join-Path $Root $target.Project
    $publish = Join-Path $Out "$($target.Name)-$Runtime"
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    dotnet publish $project -c $Configuration -r $Runtime `
        --self-contained:$([bool]$SelfContained) `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -o $publish
    if ($LASTEXITCODE -ne 0) { throw "Публикация $($target.Name) завершилась с ошибкой." }
}
Write-Host "Публикация завершена. Файлы находятся в: $Out"
Write-Host "Проверьте запуск обоих EXE на тестовой Windows-машине перед развёртыванием."
