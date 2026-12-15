<#
  One command to release a new version from your own PC:

      powershell -ExecutionPolicy Bypass -File build\release.ps1 0.3.1

  It checks that nothing is half-finished, writes the version into the project and installer files, runs the tests, commits,
  tags v0.3.1 and pushes. GitHub then builds the installer and publishes the release by itself (see .github\workflows\release.yml).
  Add -NoPush to do everything except the push. Prefer no command line? Use GitHub -> Actions -> release -> Run workflow instead.
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [switch]$NoPush
)
$ErrorActionPreference = "Stop"
Set-Location (Split-Path $PSScriptRoot -Parent)

$Version = $Version.Trim().TrimStart('v')
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw "'$Version' is not a version like 0.3.1 or 0.4.0-beta.1" }
if (git status --porcelain) { throw "There are uncommitted changes. Commit or stash them first, then run this again." }
if (git tag --list "v$Version") { throw "The tag v$Version already exists." }

function Set-FileText($path, $text) { [System.IO.File]::WriteAllText((Resolve-Path $path).Path, $text, (New-Object System.Text.UTF8Encoding $false)) }

$csproj = Get-Content PoE2Modpack.csproj -Raw
Set-FileText PoE2Modpack.csproj ([regex]::Replace($csproj, '<Version>[^<]*</Version>', "<Version>$Version</Version>"))
$iss = Get-Content installer\PoE2Essentials.iss -Raw
Set-FileText installer\PoE2Essentials.iss ([regex]::Replace($iss, '(#define MyAppVersion )"[^"]*"', "`$1`"$Version`""))

Write-Host "== Tests =="
dotnet run --project tests/CoreTests -c Release
if ($LASTEXITCODE -ne 0) { git checkout -- PoE2Modpack.csproj installer\PoE2Essentials.iss; throw "The tests failed; nothing was released." }

git add PoE2Modpack.csproj installer\PoE2Essentials.iss
git commit -m "Release $Version"
git tag "v$Version"
if ($NoPush) { Write-Host "Done. Push with:  git push; git push origin v$Version"; return }
git push
git push origin "v$Version"
Write-Host "Pushed v$Version. Watch the build under the Actions tab of your GitHub project; the release appears when it finishes."
