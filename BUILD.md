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

## Releasing a new version (easiest first)
Your repository is `Specimen94/POE-2-Essentials`, and the app already looks there for updates (no setup for anyone). Pick one way to release:

**A. Two clicks on GitHub, no command line.** Open the repository on GitHub, then *Actions → release → Run workflow*, type the new version (for example `0.3.1`) and press the green button.
GitHub runs the tests, builds the installer and the portable zip, writes `SHA256SUMS.txt`, creates the tag `v0.3.1` and publishes the release with everything attached. It takes roughly 10 minutes.

**B. One command on your PC.**

    powershell -ExecutionPolicy Bypass -File build\release.ps1 0.3.1

It refuses to run if you have uncommitted changes, writes the version into `PoE2Modpack.csproj` and the installer script, runs the tests, commits, tags `v0.3.1` and pushes. GitHub then does the same build as in A.

**C. Create a release by hand on GitHub** (*Releases → Draft a new release*, new tag `v0.3.1`, publish). The workflow attaches the files to it.

Notes:
- The program's version comes from the tag (or the number you typed), so you do not have to edit any file for A or C. Use B if you also want `PoE2Modpack.csproj` to show the new number.
- A version with a dash, such as `0.4.0-beta.1`, is published as a pre-release; the app's update check only looks at normal releases, so testers can have it without everyone being offered it.
- `.github\workflows\tests.yml` runs the logic tests on every push, so a broken change shows up (red cross on GitHub) before you release.

### What your users see
- Within a day of a release (the app checks once a day, 30 seconds after start-up) a **Update to v0.3.1** button appears in the title bar. **Settings → Updates → Check now** looks immediately.
- Pressing it asks once, downloads `PoE2Essentials-Setup-<version>.exe`, checks it against its published SHA-256 (from GitHub's release page, or from `SHA256SUMS.txt` of the same release), then closes the app, installs silently over the old version and starts the new one. Settings, hotkeys, saved sign-ins and downloaded data are kept (they live in `%LOCALAPPDATA%\PoE2Essentials`).
- If a release has no installer with a checksum, the button opens the release page instead.
- Game data and trade data refresh by themselves, separately from app versions (see README, "Updates").
- Someone running a fork can change the project name under *Settings → Updates*. The installer's `AppId` must never change, or Windows treats an update as a second program.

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
| The update check says "Not set up yet" | Only in older copies (before 0.3.0): enter `Specimen94/POE-2-Essentials` under Settings → Updates. Newer copies have it built in. |
| The update check says there are no releases | Nothing has been published on GitHub yet (see "Releasing a new version"). Pre-releases and drafts do not count. |
| The release workflow fails at "Releasing version" | The number is not like `0.3.1` (a leading `v` is fine). |
| No "Update" button although a release exists | The app checks once a day; press Settings → Updates → Check now. The release must be published (not a draft) and have a Setup-*.exe file. |
