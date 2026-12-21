# Packages OpenLogix as a self-contained single-file Windows x64 build plus the README.
# Everything is written inside the solution folder (dist\); nothing touches C: by design.
# Usage: powershell -ExecutionPolicy Bypass -File package.ps1
$ErrorActionPreference = 'Stop'
$env:DOTNET_ROOT = 'D:\dotnet'
$env:PATH = "D:\dotnet;$env:PATH"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root 'dist'
$app  = Join-Path $root 'src\OpenLogix.App\OpenLogix.App.csproj'
$out  = Join-Path $dist 'app'
$zip  = Join-Path $dist 'OpenLogix-beta-win-x64.zip'

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish $app -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out '*'), (Join-Path $root 'README.md'), (Join-Path $root 'TEST_GUIDE.md') -DestinationPath $zip
$mb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host ("packaged: $zip ($mb MB)")