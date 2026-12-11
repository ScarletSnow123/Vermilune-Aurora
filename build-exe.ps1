# 编译 Aurora 的单文件 exe（默认 ..\exe）
param([string]$OutDir = (Join-Path $PSScriptRoot "..\exe"))

$ErrorActionPreference = "Stop"
$OutDir = [System.IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force $OutDir | Out-Null

$tmp = Join-Path $env:TEMP "verm-publish-Vermilune_Aurora"
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }

& dotnet publish (Join-Path $PSScriptRoot "Vermilune.Avalonia.csproj") -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o $tmp --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "Aurora publish failed (exit $LASTEXITCODE)" }

$target = Join-Path $OutDir "Vermilune_Aurora.exe"
Copy-Item (Join-Path $tmp "Vermilune_Aurora.exe") $target -Force
Write-Host ("-> " + $target + " (" + [math]::Round((Get-Item $target).Length / 1MB, 1) + " MB)")