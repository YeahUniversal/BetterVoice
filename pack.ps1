param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$Root = $PSScriptRoot
$LocalDotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
$Dotnet = if (Test-Path $LocalDotnet) { $LocalDotnet } else { "dotnet" }

& $Dotnet build (Join-Path $Root "BetterVoice.csproj") -c $Configuration
if ($LASTEXITCODE -ne 0) {
    throw "Build failed."
}

$Manifest = Get-Content (Join-Path $Root "manifest.json") -Raw | ConvertFrom-Json
$Version = $Manifest.version_number

$StageDir = Join-Path $Root "dist\stage"
$DistDir = Join-Path $Root "dist"
$ZipPath = Join-Path $DistDir "BetterVoice-$Version.zip"

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }

$PluginOutDir = Join-Path $StageDir "BepInEx\plugins\BetterVoice"
New-Item -ItemType Directory -Path $PluginOutDir -Force | Out-Null

Copy-Item (Join-Path $Root "bin\$Configuration\netstandard2.1\BetterVoice.dll") $PluginOutDir
Copy-Item (Join-Path $Root "manifest.json") $StageDir
Copy-Item (Join-Path $Root "README.md") $StageDir
Copy-Item (Join-Path $Root "CHANGELOG.md") $StageDir
Copy-Item (Join-Path $Root "icon.png") $StageDir

Compress-Archive -Path "$StageDir\*" -DestinationPath $ZipPath -Force
Remove-Item $StageDir -Recurse -Force

Write-Host "Packaged Thunderstore zip: $ZipPath"
