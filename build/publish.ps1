<#
  Builds PoE 2 Essentials into a ready-to-share set of files, from the project folder:

      powershell -ExecutionPolicy Bypass -File build\publish.ps1

  Needs the .NET 10 SDK (and, for the installer, Inno Setup 6 or newer: https://jrsoftware.org/isinfo.php).
  Output:  publish\   the app, self-contained (no .NET install needed on the other PC)
           dist\      PoE2Essentials-Setup-<version>.exe, PoE2Essentials-Portable-<version>.zip, SHA256SUMS.txt
#>
param([string]$Configuration = "Release")
$ErrorActionPreference = "Stop"
Set-Location (Split-Path $PSScriptRoot -Parent)

$version = (([xml](Get-Content PoE2Modpack.csproj)).Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
Write-Host "Version $version"

Write-Host "== Tests (logic that does not need the user interface) =="
dotnet run --project tests/CoreTests -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "The tests failed; nothing was published." }

Write-Host "== Publish =="
Remove-Item publish, dist -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish PoE2Modpack.csproj -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

New-Item -ItemType Directory -Force dist | Out-Null
Compress-Archive -Path publish\* -DestinationPath "dist\PoE2Essentials-Portable-$version.zip" -Force

$roots = @(${env:ProgramFiles(x86)}, $env:ProgramFiles, "$env:LOCALAPPDATA\Programs") | Where-Object { $_ -and (Test-Path $_) }
$iscc = $roots | ForEach-Object { Get-ChildItem $_ -Directory -Filter "Inno Setup*" -ErrorAction SilentlyContinue } |
    Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName "ISCC.exe" } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue; if ($cmd) { $iscc = $cmd.Source } }
if ($iscc) { Write-Host "== Installer =="; & $iscc "/DMyAppVersion=$version" installer\PoE2Essentials.iss; if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed." } }
else { Write-Warning "Inno Setup (version 6 or newer) was not found, so no installer was built. The portable zip in dist\ still works." }

Get-ChildItem dist -File | Where-Object { $_.Name -ne "SHA256SUMS.txt" } | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
} | Set-Content dist\SHA256SUMS.txt
Write-Host "Done. Files are in dist\"
Get-Content dist\SHA256SUMS.txt
