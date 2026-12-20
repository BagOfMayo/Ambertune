# Builds Ambertune's setup: publishes the app (Release, x64, using the installed .NET 10 Desktop Runtime), then
# compiles Ambertune.iss with Inno Setup 7. The result: installer\Output\Ambertune-Setup-<version>.exe
# The version comes from desktop\Directory.Build.props (<Version>).
param(
    [string]$Iscc = "",
    # Another version than Directory.Build.props' (to try out updates).
    [string]$Version = ""
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$desktop = Split-Path $here -Parent

[xml]$props = Get-Content (Join-Path $desktop 'Directory.Build.props')
$version = if ($Version) { $Version } else { ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version }
if (-not $version) { throw 'No <Version> in Directory.Build.props.' }

if (-not $Iscc) {
    $Iscc = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
        "${env:ProgramFiles}\Inno Setup 7\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw 'Inno Setup 7 (ISCC.exe) wasn''t found: install it from https://jrsoftware.org/isdl.php or pass -Iscc.' }

$publish = Join-Path $here 'publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
Write-Host "Publishing Ambertune $version..."
dotnet publish (Join-Path $desktop 'src\Ambertune.App\Ambertune.App.csproj') -c Release -r win-x64 --self-contained false `
    -p:DebugType=None -p:DebugSymbols=false "-p:Version=$version" -o $publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)." }

Write-Host "Building the setup..."
& $Iscc "/DAppVersion=$version" (Join-Path $here 'Ambertune.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)." }
Get-Item (Join-Path $here "Output\Ambertune-Setup-$version.exe")
