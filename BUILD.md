# Building, packaging and releasing PoE 2 Essentials

> **Status:** the publish script, the installer script and the release workflow below were written but **could not be run** where this project was developed
> (that environment cannot build Windows desktop programs). Everything they call is standard, but expect to fix small things the first time, and test the result on a clean PC.

## What you end up with
| File | What it is |
|---|---|
| `PoE2Essentials-Setup-<version>.exe` | The installer. Installs for the current user (no administrator prompt), checks for the WebView2 runtime and installs it if missing, adds Start-menu and optional desktop shortcuts. **This name is what the app's own update check looks for.** |
| `PoE2Essentials-Portable-<version>.zip` | The same program with no installer: unzip anywhere and run `PoE2Essentials.exe`. |
| `SHA256SUMS.txt` | Checksums of the files above, for people who want to verify a download. |

The program is built **self-contained**, so the other PC does not need .NET installed. It is large (roughly 150 to 200 MB unpacked; the installer compresses it).

## What "the launcher with the Path of Building downloader" is
It is built into the app, so there is no separate launcher program to keep in step:

1. The installer puts PoE 2 Essentials on the PC and makes sure the WebView2 runtime is there.
2. On the first visit to the **Path of Building** tab the app looks for PoB (the path set in Settings, then `%LOCALAPPDATA%\PoE2Essentials\tools\pob2`, then a `tools\pob2` folder next to the program).
3. If it is not found, the tab shows **Download Path of Building**. After you confirm, the app finds the latest release of `PathOfBuildingCommunity/PathOfBuilding-PoE2` on GitHub,
   downloads the portable zip (about 400 MB), checks it against the SHA-256 GitHub shows for it, unpacks it safely into `%LOCALAPPDATA%\PoE2Essentials\tools\pob2` and starts it embedded.
   Needs about 1.6 GB of free disk space while installing. No administrator rights are needed.
4. After that, Path of Building updates itself from its own window. The app never overwrites an existing PoB install.

Files a PC needs to run everything, and who provides them:

| Needed | Provided by |
|---|---|
| .NET runtime | Inside the published program (self-contained) |
| WebView2 runtime (shows the websites) | Already on Windows 11 and most Windows 10; otherwise the installer downloads Microsoft's own bootstrapper and runs it |
| Path of Building | Downloaded by the app on first use (or "Locate PoB…" if it is already installed) |
| Game data and trade-stat data | Bundled with the app, then refreshed automatically (see README, "Updates") |
| Microsoft Visual C++ runtime | Not checked. If Path of Building fails to start on a fresh PC with a "VCRUNTIME / MSVCP not found" message, install "Microsoft Visual C++ Redistributable 2015-2022 (x64)" from Microsoft. I could not test this. |

**An offline installer** (PoB included) is possible but not set up: copy the unpacked PoB portable zip into `publish\tools\pob2\` before running Inno Setup. The installer then grows by about 400 MB.

## Build it yourself, on Windows
1. Install the **.NET 10 SDK** and, for the installer, **Inno Setup 6**.
2. From the project folder (the one containing `PoE2Modpack.csproj`):

       powershell -ExecutionPolicy Bypass -File build\publish.ps1

   It runs the tests, publishes to `publish\`, zips it, builds the installer if Inno Setup is installed, and writes `dist\SHA256SUMS.txt`.

## Let GitHub build and publish releases
1. Put the project folder in a GitHub repository (the repository root must be the folder with `PoE2Modpack.csproj`; `.github\workflows\release.yml` is already there).
2. Raise `<Version>` in `PoE2Modpack.csproj`, for example to `0.3.0`, and commit.
3. Tag and push: `git tag v0.3.0` then `git push origin v0.3.0`. The workflow checks that the tag matches the version, runs the tests, builds, and attaches the files to a new release.
4. In the app, open **Settings → Updates** and enter the repository as `owner/name`. From then on the app checks once a day, shows "update available" in its title bar, and offers
   *Download and install the update*, which downloads `PoE2Essentials-Setup-<version>.exe`, verifies it against the published checksum and asks before starting it.
   Releases whose tag is not newer than the running version are ignored.

## Before sharing widely
- **Test on a clean PC** (Windows Sandbox is enough): install, start, open every tab, download PoB, run a price check in the game, restart, update.
- **Code signing.** An unsigned exe triggers SmartScreen warnings and more antivirus false alarms. Buy a code-signing certificate (or use a signing service) and sign both `PoE2Essentials.exe`
  and the installer with `signtool sign /fd SHA256 /tr <timestamp-url> /td SHA256 /a <file>`. In Inno Setup, add `SignTool=` to `[Setup]` to sign the installer and uninstaller.
- **Caching proxy for poe.ninja.** poe.ninja asks desktop apps to use their own backend for heavy use. Before many people use the app, run a small caching proxy and set its address
  under Settings → Data (`NinjaBaseUrl`).
- **Re-check the policy risk** in the README ("Trade-site risk") before distributing.
- Mention in the release notes that the app is not affiliated with or endorsed by Grinding Gear Games.

## Troubleshooting
| Symptom | Likely cause |
|---|---|
| Windows says "protected your PC" | Unsigned program: "More info", then "Run anyway", or sign the files. |
| The website tabs stay blank | WebView2 runtime missing or blocked: install it from Microsoft. |
| "Path of Building was not found" | Use **Download Path of Building**, or **Locate PoB…**. The program is named `Path of Building-PoE2.exe` in the current portable package. |
| PoB opens as its own window instead of inside the tab | See `logs\app.log` (lines starting `[pob]`) and README, "Path of Building embedding". |
| The update check says "Not set up yet" | Enter the GitHub project (owner/name) under Settings → Updates. |
| The update check says there are no releases | Nothing has been published on GitHub yet (see "Let GitHub build and publish releases"). |
