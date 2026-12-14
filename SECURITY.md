# Security notes: PoE 2 Essentials

This describes what was reviewed, what was changed, and what is still open. It is the result of a code review and automated tests
of the logic. It is **not** an independent audit or a penetration test, and nothing here proves the app is free of flaws.

## What the app does that matters for security
- Runs as the signed-in user and never asks for administrator rights (`app.manifest`: `asInvoker`).
- Talks to the network: poe.ninja (prices), the trade site on pathofexile.com (price checks, only if "Live trade-site lookups" is on),
  GitHub (game data, trade-stat data, Path of Building, and update checks for this app), and the websites shown in its tabs.
- Shows websites with the Microsoft WebView2 runtime, and starts Path of Building (a separate program) and embeds its window.
- Registers global hotkeys (`RegisterHotKey`, so it sees only the key combinations you configure, not your typing) and, for the price check,
  presses Ctrl+Alt+C in the game and reads the clipboard.
- Stores settings, logs, caches and the browser profile (saved sign-ins for poe.ninja and FilterBlade) under `%LOCALAPPDATA%\PoE2Essentials`.
  It stores no passwords and no tokens itself; the browser profile is protected by Windows the way any Chromium browser profile is.

## Problems found and fixed in this review
| Severity | Problem | Fix |
|---|---|---|
| High | A web page shown in a tab could make the app hand any address to the Windows shell (`file:`, custom protocols, program paths), which can start a program. | Only plain `http`/`https` addresses without credentials are ever opened externally (`WebPolicy.IsSafeExternalUrl`). |
| Medium | Tabs would load any address, including `file:` and custom schemes. | Navigation policy per tab (`WebPolicy.Navigation`): a tab stays on its own site; other sites open in your browser; only `https` is loaded in a tab; `http`, `file:`, `data:` and others are not. FilterBlade and poe.ninja may reach other `https` sites, because their sign-in providers are not known in advance. |
| Medium | Icons were downloaded from any address in a data file, with no size limit, so a data file could make the app contact the local network. | Public `https` hosts only, no IP addresses or local names, 2 MB limit. |
| Medium | A failed or garbled game-data download could replace good local data. | Downloaded data is rejected unless it is complete enough (`RePoEImporter.Problem`); the version string is validated. |
| Medium | The price-check hotkey emptied the clipboard. | The previous text is put back. (Images and files on the clipboard cannot be restored.) |
| Medium | A downloaded copy of the game data hid newer bundled data after an app update. | Data carries a generator revision; the newest wins. |
| Low | Pages had more browser features than needed. | Host objects and web messages off; developer tools off in release builds; password and form saving off. |
| Low | The proxy address setting was not validated. | `https` anywhere, or `http` only for this computer. |
| Low | "Close every copy" could in principle reach another Windows user's copy on a shared PC. | Limited to this Windows session. |
| Low | The Path of Building path from the settings was started without checks. | Must be an existing local `.exe`, not on a network share. |
| Low | Regular expressions had no time limit. | 2-second limit. |
| Robustness | The trade-stat loader crashed on lines it did not expect. | Unreadable lines are skipped and counted. |

New: **Settings → Sign out of all sites** deletes the browser profile (saved sign-ins) and restarts the app.

## Safeguards built into the update system
- Everything downloaded goes through one path (`Updater/SafeDownloader.cs`): `https` only; hosts limited to GitHub's (`github.com`, `raw.githubusercontent.com`,
  and the release storage hosts); every redirect is checked; size limits; a downloaded program or archive is kept only if its SHA-256 equals the checksum GitHub
  shows on the release page. Without a checksum, nothing is installed.
- Archives are unpacked by `SafeZip`: no absolute paths, `..`, drive letters or alternate data streams; limits on entry count and real bytes written.
- Game data and trade-stat data are installed automatically **only** if they pass checks (`RePoEImporter.Problem`, `StatDataGate`): complete enough, no unreadable lines,
  no selection rules the app cannot apply, and a set of known real item lines still resolves. Otherwise the data already in use stays.
- A new version of the app is never installed without a confirmation, and its installer is verified against the published checksum first.
- Path of Building is only installed when it is missing, and is never overwritten.
- The GitHub API is not used (60 unauthenticated requests an hour per address would be exhausted by shared connections); the public release pages are.

These behaviours are covered by automated tests that include hostile input (archives that try to escape their folder, redirects to other hosts,
mismatching checksums, oversized files, look-alike domains, private-network addresses). The tests run the logic only; the Windows interface is not part of them.

## What is not covered, and known limits
- **No code signing.** Windows SmartScreen and some antivirus programs will warn about an unsigned program. A checksum shows a download is the file that was published;
  it does not show who published it. Signing the installer and the exe (Authenticode) is the proper answer.
- **The checksum comes from the same GitHub page as the download.** It protects against corruption and against a tampered file served by a mirror, but not against a
  compromised GitHub account or repository. Signing would close that gap.
- **FilterBlade and poe.ninja can reach any `https` site** (needed for sign-in). A malicious page there is limited by the WebView2 sandbox, not by this app.
- **WebView2 and Windows must be kept up to date** (the WebView2 runtime updates itself). The only NuGet package is `Microsoft.Web.WebView2`; run
  `dotnet list package --vulnerable` and update it when the tool reports a problem.
- **Undocumented trade-site endpoints** are used for price checks (see README); this is a terms-of-service risk, not a vulnerability.
- **Path of Building is third-party code** that the app starts and embeds. It is only as safe as that project and its release.
- The Windows-specific parts (tray icon, virtual-desktop move, hotkeys, window embedding, the WebView2 settings) could not be built or run in the environment where
  this review was done, so those lines were reviewed by reading only.
- Logs (`logs\app.log`) can contain item names and request details. They stay on your computer. Settings contains the contact email you enter for the trade-site User-Agent.

## Reporting a problem
Open an issue in the project's GitHub repository, or describe it privately to the maintainer if it could be abused. Do not post sign-in data or logs with personal details.

## Trade tab (0.3.0)
- Pages load only from pathofexile.com trade paths (`TradeRouter.IsTradeUrl`); typed addresses on other sites open in the user's browser; saved tab lists are re-checked on load and capped at 12.
- The tab's manifest allows in-app sign-in (same session store as poe.ninja and FilterBlade), but navigation policy is the strict same-site one, so a page cannot take the tab to another site.
- Item pictures come from a data file mapping names to paths on web.poecdn.com; the path check refuses anything that is not a plain relative path, so a data file cannot make the app contact another host.
