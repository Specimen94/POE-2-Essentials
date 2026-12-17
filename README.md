# PoE 2 Essentials

A Windows desktop app that puts the usual Path of Exile 2 tools in one window. Tools are hosted unmodified
(no forks, no VM). This product isn't affiliated with or endorsed by Grinding Gear Games in any way.

**Status:** version 0.3.0, ready to build and test on a clean PC. The non-UI logic has automated tests (see Tests). The WPF user
interface compiles but is only checked by hand, and several behaviours are not yet verified against the live services or the game
(see "Unverified").

## Game version 1.0 (app 0.3.0)
- **Modifier data** is regenerated from RePoE 1.0.0.3.3. Shields are now three item classes (Crest Shield, Tower Shield, Targe) next to Buckler, and Claw is new, on the Vendor and Items pages. The "+# to Level of all Skills (any type)" entry now covers prefixes and suffixes, because spell skill levels are prefixes on weapons in 1.0.
- **Price-check stat data** is the Exiled Exchange 2 data of 13 Dec 2026. The app now understands its `select`, `filter`, `only-type` and `with-ref` groups (where the item's category, rarity or name decides which trade stat a line means), so the in-app trade-data update is no longer refused for those. `percent-merge` and `flag-merge` groups are still refused (upstream has none today).
- **Not checked against the live game or live sites (also the whole Trade tab, the new price-check layout, the pseudo-total and property filters and the whisper text, which rest on the trade site's filter names as seen in Exiled Exchange 2's source):** poe.ninja categories and leagues for 1.0, the parser's handling of 1.0 item wording, and the stat categories for the new shield classes (the data's "Shield" tests only match the old class; the new ones follow the data's default stat).

## Tabs
| Tab | What it is |
|---|---|
| Economy | Native. poe.ninja price data: overview, category tables, converter, search. |
| PoE2DB | poe2db.tw in an embedded browser (WebView2). |
| PoE 2 Regex | Native. Builds short in-game search strings from game data. |
| Path of Building | PoB (PoE 2 version) launched unmodified and shown over the tab: as a docked, owned window (default) or embedded by Win32 window reparenting (Settings → Window). |
| poe.ninja | poe.ninja in an embedded browser. |
| Price Check | Native. Hotkey item check with an always-on-top overlay, plus a paste box. |
| Trade | The official trade site (pathofexile.com/trade2) in browser-style tabs: several searches open at once, new tab, close tab, back/forward/reload, typed address, "Open in browser". |
| FilterBlade | filterblade.xyz in an embedded browser. |
| Settings | Hotkeys, league, price-check options, app options. |

Tabs are created only when first opened.

**Trade tab.** Every page is its own embedded browser inside a tab strip (the `+` button opens a new trade search; middle-click or ✕ closes a tab; the open pages are remembered between runs, up to 12, and if the Trade tab is not opened for 48 hours they are all closed and it starts fresh). All tabs share the app's browser profile, so signing in to pathofexile.com once (needed for the site's whisper and travel-to-hideout features) works in every tab. Only pathofexile.com pages load in these tabs: links to other sites open in your normal browser, and third-party sign-in pages (Steam, Discord and so on) open in your normal browser too, so use the account's own login on pathofexile.com. Signing in is your own decision and carries the usual account risk of using any embedded browser; "Sign out of all sites" in Settings deletes the saved session. "Open on trade site" in the price checker opens its search in a new tab here, brings the app forward and hides the overlay.

**Sign-in.** poe.ninja and FilterBlade can be signed in to inside the app (their manifests in `tools/` set `"allow_sign_in": true`). Sign-in
pop-ups open in a small window that shares the app's own browser profile, and the session is kept in
`%LOCALAPPDATA%\PoE2Essentials\webview`. Passwords are never saved by the app. Some identity providers refuse to sign in from an embedded
browser; if that happens, use the "Open in browser" button. For every other web tab (PoE2DB) sign-in pages still open in your normal browser.
This was added on request. The first version froze on the login click because the pop-up's browser was started before its window was shown;
that is fixed (and any pop-up failure is logged under `[web]` and falls back to navigating inside the same tab), but it has not been tried against the real sign-in flows.

**System tray.** Closing or minimising hides the app in the tray (Settings → Window turns this off). Click the tray icon, use its Show menu item, or press the
show / hide hotkey to bring it back. It is moved to the virtual desktop you are on and to the monitor you are using (the monitor of the window in front,
or of the mouse for a tray click). Right-click the icon and choose Exit to quit. Not yet tried on a multi-desktop or multi-monitor setup.

## Get it running (Windows 10/11, x64)

### Requirements
1. **.NET SDK 10** (the project targets `net10.0-windows`). Check with `dotnet --version`.
2. **WebView2 runtime** (built into Windows 11, usually present on Windows 10).
3. Internet access the first time: NuGet downloads `Microsoft.Web.WebView2` 1.0.2792.45, the only package.
4. Optional, for an installer only: **Inno Setup 6 or newer** (https://jrsoftware.org/isinfo.php).

### Option A: run from source (quickest)
Open PowerShell in the project folder (the one containing `PoE2Modpack.csproj`) and run:

    dotnet restore
    dotnet run -c Release

If the build fails, read the lines that start with `error`. "Build succeeded" printed before them belongs to the restore step and does not mean the build passed.

### Option B: build the .exe, portable zip and installer
From the project folder:

    powershell -ExecutionPolicy Bypass -File build\publish.ps1

This runs the tests, publishes the app self-contained (no .NET needed on the other PC), and writes to `dist\`:

| File | What it is |
|---|---|
| `PoE2Essentials-Portable-<version>.zip` | Unzip anywhere and run `PoE2Essentials.exe`. Always built. |
| `PoE2Essentials-Setup-<version>.exe` | The installer. Only built if Inno Setup is found (any version 6 or newer under `Program Files`, `Program Files (x86)` or `%LOCALAPPDATA%\Programs`, or `ISCC.exe` on PATH). |
| `SHA256SUMS.txt` | Checksums of the files above. |

The plain program is also left in `publish\PoE2Essentials.exe`. If you used Option A instead, the built program is under `bin\x64\Release\net10.0-windows\`; run it from there and not on its own, because it needs the `data`, `Themes` and `tools` folders beside it.

Windows will show a SmartScreen warning for the unsigned program: choose **More info, then Run anyway**.

### First start
- **Path of Building:** the **Path of Building** tab offers **Download Path of Building** the first time (verified download of about 400 MB into `%LOCALAPPDATA%\PoE2Essentials\tools\pob2`), or use **Locate PoB...** if it is already installed. The program is named `Path of Building-PoE2.exe` in the current portable package; `Path of Building.exe` is accepted too.
- If Path of Building will not start on a fresh PC with a "VCRUNTIME / MSVCP not found" message, install the **Microsoft Visual C++ Redistributable 2015-2022 (x64)** from Microsoft.
- **Settings:** set your league and hotkeys under Settings. The update check is already pointed at this project (Settings → Updates); nothing to enter.

### Troubleshooting the build
| Message | Fix |
|---|---|
| `CS0246 ... 'HttpClient' could not be found` | A file is missing `using System.Net.Http;` at the top. (Fixed in `Updater\SafeDownloader.cs`.) |
| Errors about a file you no longer have, such as `Views\Ee2View.cs` | Leftover file from an older version. Unzip into a new, empty folder instead of over the old one. |
| `Inno Setup ... was not found` | Install Inno Setup, then run the script again. The portable zip is built either way. |
| Script blocked from running | Use the full command above with `-ExecutionPolicy Bypass`. |

More detail on packaging and GitHub releases is in `BUILD.md`.

If you unzip a newer version over an older folder, delete the old folder contents first. Files that were removed
from the project are not removed by unzipping over, and they will break the build.

## Files the app writes
Everything is under `%LOCALAPPDATA%\PoE2Essentials\`: `settings.json`, `logs\app.log`, `cache\` (poe.ninja and prices).
A folder from an older name (`PoE2Modpack`) is moved there automatically on first run. No environment variables are used.

## Project layout
| Path | Contents |
|---|---|
| `MainWindow.xaml(.cs)`, `App.xaml`, `Themes/PobTheme.xaml` | Window shell (custom title bar, collapsible sidebar) and theme |
| `Views/` | Tab views, price-check panel and window, settings, icons, virtual list, hotkey box, web tabs, PoB tab |
| `Services/` | App paths, settings, hotkeys, app wiring, sign-in rules, web policy (what may be opened or downloaded), tray icon, lifecycle (restart, close all), presets, RePoE importer |
| `PriceCheck/` | Item parser, stat database, trade query, trade client, rate limiter, result cache, estimator |
| `Economy/` | poe.ninja client, parser, service, image URL handling |
| `Regex/` | Regex engine, item-class matcher, mod database |
| `Hosting/` | PoB window host and Win32 helpers |
| `Theming/PobKeywords.cs` | PoB keyword colours |
| `Updater/` | Tool manifests; the safe downloader and archive extractor; GitHub release parsing; the Path of Building installer; the trade-data updater; the update scheduler |
| `data/` | `mods.json` (RePoE) and `trade/` (Exiled Exchange 2 stat data) |
| `tools/` | Tool manifests (`pob2`, `poe2db`, `poeninja`, `filterblade`) |
| `scripts/make_seed.py` | Regenerates `data/mods.json` (same logic as `Services/RePoEImporter.cs`; the tests compare them) |
| `installer/`, `build/`, `.github/workflows/` | Installer script, publish script, release workflow (see `BUILD.md`) |

## Hotkeys (Settings tab)
| Hotkey | Default | Works |
|---|---|---|
| Price check | Ctrl+D | only while the game window is in front |
| Show / hide this app | Ctrl+Shift+E | anywhere |
| Restart this app | Ctrl+Alt+Shift+R | anywhere. Closes the app and its Path of Building, then starts a fresh copy that waits for the old one to finish exiting. |
| Close every copy of this app | Ctrl+Alt+Shift+Q | anywhere. Asks every other running `PoE2Essentials` process to close, ends any still running after about two seconds (with the Path of Building each started), then exits this copy. It never touches processes with another name. |

The app does not stop a second copy from being started, so with the tray enabled it is possible to end up with several; "Close every copy" is the way to clear them.

## Path of Building: docked window (default) or embedded
Settings → Window → "Path of Building tab" chooses the mode; it applies after restarting the app. **Docked window:** Path of Building stays its own top-level window with its own input queue. The app removes its caption and border, takes it off the taskbar and Alt+Tab, makes it *owned* by the main window (so Windows keeps it just above the main window and hides it with it) and keeps it placed exactly over the tab, with queued (asynchronous) placement requests only. Calls that can wait for Path of Building run on a worker thread, so a busy Path of Building cannot freeze the app or slow tab switching. Typing works because it is a normal window with focus; entering the tab gives it focus when this app is in front. A new size is applied once the size has stopped changing for 60 ms. Honest limits: PoB trails by a frame or two while the app window is dragged or resized; app menus, tooltips and dialogs drawn over the tab's area appear behind PoB; brief mismatch moving between monitors with different scaling; the window-order behaviour (owner above main window, on-top pin) rests on Windows rules that were not tried here. If docking does not work the window is given back its frame and shown normally. `[pob]` lines in `app.log` record the mode, the window's style/owner/z-order before and after docking, every correction, slow checks, UI-thread work longer than 30 ms on tab switches, and after each focus request whether the keyboard focus really went to Path of Building. **Embedded** (below) is kept as the fallback.

### Embedded mode details
PoB runs as its own process and its window is reparented into the tab. To keep it responsive the host waits for the
real window to settle before embedding, re-checks every second and re-embeds if the window is lost, opts the PoB process out of
Windows power throttling, raises its priority while its tab is in front, and nudges it awake whenever the tab is shown.
In a first run the log showed PoB embedding about a second after launch. Frame drops after returning to the tab were still
reported afterwards, and only a relaunch cured them. The current best explanation (not measured) is that Windows 11 stops honouring a hidden program's
high-resolution timer request and the program never asks again, so PoB is now also opted out of that (`ExternalWindowHost.TunePid`).
If the lag is still there, send `app.log`; any failure to apply this is logged under `[pob]`.

**Window ending up outside the tab.** In the logs, embedding within the first second of a launch was followed by `window lost` in two of two earlier cases, and a third
case showed PoB drawn at the top-left of the screen without a title bar. The host now waits until PoB has been running three seconds and its window has not changed,
only matches a window by title when its own process is gone, checks that the window is a real child (not just owned) and still styled as a child and inside the tab,
and repairs it if not (at most five times per launch, each logged as `window left the tab`). Not yet confirmed to fix it.

**Window placement and speed (0.3.0).** While Path of Building starts, the app watches for its window every 0.1 s and embeds it as soon as it has been stable for a moment. If it is still not inside the tab after 25 seconds, or keeps leaving the tab, it is brought to the front as a normal window instead of staying hidden behind this app, and the log (`[pob]` lines in `app.log`) lists the program's windows (visible, owner, size, title) so a failure can be diagnosed. Switching tabs no longer resizes the embedded window or waits for it: the "wake up" messages are sent with a time limit from a background thread, and Path of Building runs at normal priority in front and slightly below normal while its tab is hidden (before, it ran above normal and could starve this app's own window). **Typing in Path of Building.** Keystrokes only reach another program's window if the two programs share an input queue. The app now joins them while the Path of Building tab is in front (and separates them when you leave, so a busy Path of Building can never hold up other tabs), and a click inside the program's area gives it the keyboard focus. Every show, hide and resize request to its window is queued instead of waited for, so a slow frame in Path of Building cannot stall this app's window.

Web tabs (poe.ninja, FilterBlade, PoE2DB) that have been out of sight for 10 seconds are put to sleep by the browser engine and wake the moment you return; Trade tabs are never put to sleep so live searches keep running.

## PoE 2 Regex tab
Mod data comes from RePoE (MIT, https://github.com/repoe-fork/poe2). A snapshot is bundled in `data/mods.json`; "Update data"
downloads the latest into the cache folder. The pattern engine is original code. Game text belongs to Grinding Gear Games.
poe.re / poe2.re code and data are NOT used (AGPL code, restricted data licence).

Pages: Waystones ("I want" Any/All, "I don't want" with `!`, round-down-to-10), Tablets (type, uses remaining, modifiers),
Relics (prefix/suffix columns), Vendor (cross-class gear stats and an item-class picker), Items (item class, base types, mods).
Pattern fallbacks: unique word, then unique quoted phrase, then line anchors (`$`, `^`).

**Skill levels (any type).** The Vendor page's "Skill levels" list and the Suffix list on the Items page start with "+# to Level of all Skills (any type)".
It stands for every "+N to Level of all … Skills" modifier of that page and produces one short pattern (usually `"to level"`) instead of one per skill type.
The optional minimum applies to the level bonus (`+3` or more). The engine prefers a piece of text of 8+ characters that appears in no other line of the page's
mod list or in the generic item text, and the pattern is self-tested against every covered line and every other line, on all 21 pages of the bundled data that have skill-level mods
(the unit tests do this). The game itself has not been tested.

**Presets.** Above the output bar: type a name and press *Save preset* to keep the current selections of the page you are on; pick a name (or type it and press *Load*)
to apply it; *Delete* removes it. Presets belong to one page (on the Items page they also remember the item class) and are stored in
`%LOCALAPPDATA%\PoE2Essentials\regex-presets.json`. A saved name is matched without regard to case. If a game-data update removes a modifier a preset used,
loading the preset skips it and says how many were skipped and which data version the preset was saved with.
Not built (needs exact in-game wording): waystone tier/revives/quantity properties, item level, character level, quality, sockets, rarity.

## Price Check
Hotkey (default Ctrl+D, active only while the game window is focused) sends one Ctrl+Alt+C, reads the clipboard, parses the item,
matches mod lines to trade stats, builds a trade2 query and searches. You can also paste item text into the tab (works without the game).
- Kinds: equipment and tablets (mod filters with tier badges and min/max boxes; modes Exact / Close / Broad / Crafting base),
  waystones (tier range, property filters, mods), gems, currency and other stackables (bulk exchange offers).
- Layout, top to bottom: the item card (picture, name, then the filter list: one compact row per modifier with its tag P1 / S2 / IMP / RUN / OPEN next to it; click a row to include it, shown with a dim highlight, and its min / max boxes appear only while it is included), the search mode, the estimated price, the listings block (results source, ⟳ search again, Open on trade site, currency / status / time drop-downs, then the table), then the item / property filters. The overlay window and its panels are faintly see-through (Settings → Price check, applies after a restart); scroll bars and drop-down lists are dark. In the table, hovering a row (eye icon) shows that listing's modifiers. The search itself is unchanged and still automatic. The time drop-down uses the trade site's `indexed` option (ids best-guessed, not checked live).
- **Open slots.** For magic and rare items copied with Ctrl+Alt+C (which marks prefixes and suffixes), "OPEN" rows for the empty prefix and suffix slots are offered in every mode, unticked; tick one to search for items with at least that many open slots. Crafting base mode still ticks them. The slot limits are 3 + 3 (rare) and 1 + 1 (magic) for every item class.
- **Uniques in Exact mode:** every usable modifier line (implicit, explicit, rune) is ticked, with the minimum at the exact roll. Switching mode puts the normal ticks back, except for lines you ticked or unticked yourself. Lines that are fixed on every copy of a unique are marked in their tooltip (they do not narrow the search, but are still ticked as asked).
- **Quality:** searched by default when above 20 on weapons, armour and flasks (not on rare items), or 10+ on charms. **Rune sockets:** the "Rune sockets (total)" row (unticked), and RUN lines (runes already socketed) can be ticked to require that rune. Choosing a rune for an empty socket is not built.
- **Unidentified items** of any class (trap tools included) are searched by base type, rarity and "identified = false". An unidentified unique cannot be told apart from other uniques of its base, so its listings may be any of them. **Other items:** relics, quest items and stackable items with no exchange listing are searched by name instead of being refused.
- Filters (functionally modelled on Exiled Exchange 2, written independently): per-line min/max with tier badges; **totals** (total elemental resistance, total resistance with chaos, total attributes, total life, total mana) added as unticked "SUM" rows when an item has two or more contributing lines; **item properties** (armour, evasion, energy shield, block, spirit, physical/elemental/total DPS, crit chance, attacks per second, rune sockets); minimum item level and quality; corrupted yes/no; "one listing per account" (on by default); status, currency and same-base options.
- Listings show the seller's status (online, away, offline) and a Copy button for the whisper message. The overlay's ◀ ▶ buttons step back through the last ten items checked.
- Any filter change restarts the search automatically. Results are cached (10 hours by default).
- Estimate: median of listed prices converted using poe.ninja rates first, falling back to rates measured from the official exchange.
  It is a plain heuristic, not a model.
- Data: `data/trade/` holds stats, bases and trade tags from Exiled Exchange 2 (MIT, notice in `data/trade/LICENSE-ExiledExchange2.txt`).
  No Exiled Exchange 2 code was copied (their AI policy asks contributors not to paste LLM-written code).
- A new check always wins: pressing the hotkey while an earlier check is still copying, searching or estimating abandons the earlier one.
- If the trade site answers 400 ("Invalid query"), the app writes the exact request and response to `app.log`, checks your league against the site's list,
  and re-sends the same query with one part changed at a time (status, stat filters, item name and base) so the error message says which part is rejected.
  This self-check runs at most three times per session.
- "Open on trade site" now opens in the Trade tab (see above). It is greyed out until a search succeeds, except that it is now enabled as soon as a search starts and then opens the trade site with the same query,
  so that when our own search fails you can see whether the website accepts the filters. (The site's `q` parameter is assumed from how the site behaves; not yet verified.)
- Rate limiting follows the server's headers with a sliding window. The client identifies itself with a User-Agent that includes your contact email from Settings.

**Trade-site risk.** The listing search uses pathofexile.com trade endpoints. GGG's developer page says only documented resources are
supported and that reverse-engineering others violates the Terms of Use. These endpoints are widely used by other tools but are not documented,
so treat this as a risk you accept. Settings has a switch ("Live trade-site lookups"), on by default. With it off, only poe.ninja reference prices are used.

## Updating the app
When a new version is released on GitHub, an **Update to vX.Y.Z** button appears in the title bar (the app checks once a day; Settings → Updates → Check now checks at once). Press it: the app downloads the installer, checks it against its published SHA-256, closes, installs over the old version and starts again. Settings and data are kept. Nothing is installed without that confirmation.
To publish a version, see `BUILD.md` ("Releasing a new version"): *Actions → release → Run workflow* and type the version.

## Updates
**Settings → Updates** controls three jobs, run automatically about 30 seconds after start-up at most once a day (and on **Check now**):
- **This app.** Looks at the latest release of the GitHub project you enter (`owner/name`). It never installs by itself: it shows "update available" in the title bar and, on request,
  downloads the installer, verifies its SHA-256 and asks before starting it. Off until a project is entered.
- **Game data (Regex tab).** Newer RePoE data is converted and installed if it looks complete (see `RePoEImporter.Problem`). The Regex tab reloads it.
- **Trade-stat data (price check).** Which trade-site id belongs to which item line, from the Exiled Exchange 2 project (MIT). It is installed only if it passes `StatDataGate`
  (it loads cleanly, is not much smaller, uses no selection rules the app cannot apply, and a set of real item lines still resolves). **As of this writing the newest upstream data fails that check**
  (it contains 30 groups whose rule picks a stat by item type, for example "# to Spirit"), so the bundled data stays in use until the app learns those rules. This is deliberate: a wrong id gives plausible but wrong prices.
- The official game API has no such data lists in its documentation, so the data comes from GitHub projects. The trade site's own stat list is undocumented and is not used.
- Path of Building is not updated by the app after the first download; it updates itself.
- Update details are in `SECURITY.md`; building and releasing is in `BUILD.md`.

## Layout configuration
How the Vendor page splits modifiers into panels is read from `data/regex-layout.json` (a downloaded copy in `%LOCALAPPDATA%\PoE2Essentials\data` takes precedence). Each panel has a title, a pattern
tested against the modifier text, and a priority; a modifier that fits no panel goes to the last one, so new kinds of modifier from a game update never disappear. A broken file is ignored.
The Items, Waystones, Tablets and Relics pages are built from the game data itself, so new item classes and modifiers appear without any change.

## Layout
Every tab fills the window and follows its width (the Economy overview and tables, Settings and Price Check no longer stop at a fixed width). The Economy tables use proportional
columns, so the Name column gets the most space and nothing is cut to "Mi…" on a narrow table.

## Economy tab
Data comes from poe.ninja's documented public economy API (https://poe.ninja/docs/api), via a client that sends a descriptive User-Agent,
uses ETag requests and a disk cache, spaces out requests, and serves a saved copy when the site is unreachable.
- Overview: league rate (Divine/Exalted/Chaos with 7-day change), risers, fallers, most traded, converter.
- Category pages: sortable table with icon, price, 7-day change, sparkline, activity; click a row for a price-history chart.
- Currency icons were confirmed to display on a first run. If some are missing, the app writes the field names it saw to `app.log`.
- poe.ninja has no PoE 2 waystone price category, so there is no Waystones page.
- poe.ninja asks desktop apps to use their own backend. Before wide distribution, run a small caching proxy and set `NinjaBaseUrl` in `settings.json`.

## Unverified
- **See-through overlay window (needs `AllowsTransparency` together with the custom window frame; if resizing or dragging misbehaves, switch it off in Settings), dark scroll bars, the in-card filter rows, the tolerant listing parser (fixes the "node must be of type JsonValue" error as far as can be told without the live reply), Docked-window mode for Path of Building, the new price-check layout, hover previews, open-slot rows, unique Exact ticks, unidentified and other-item searches, default quality, the time drop-down and the `identified` filter id: compiled only as a syntax check, never run on Windows or against the live trade site.**
- Trade-site endpoint behaviour and some filter ids (map filters, gem level, rarity `nonunique`, pseudo ids) against the live site.
- That `!`, `^`, `$` work in the game's search box, and the 250-character limit.
- The game window title "Path of Exile 2" (setting `GameWindowTitle`) and the copy timing of the price-check hotkey.
- The summon hotkey over a borderless game window; `Win` key combinations are intercepted by Windows.
- Hover-zoom positioning near screen edges; the maximised window margin with the custom title bar.
- Items with mods that have two numbers filter on the first number only; fixed-value mod variants are not mapped.

## Tests
Non-UI logic (regex engine, importer, item parser, query builder, exchange and listing parsing, estimator, economy data layer,
hotkey parsing, PoB keyword colours, sign-in rules, app paths, settings) is covered by a console project that needs no WPF:

    cd tests\CoreTests
    dotnet run

Set `REPOE_DIR` to the `data` folder of a clone of github.com/repoe-fork/poe2 to also run the importer comparison (otherwise it is skipped and says so).
Fixtures in `tests/fixtures` come from Exiled Exchange 2's tests (MIT) plus one hand-written currency sample.
Last run (Linux, .NET SDK 10.0.116; the importer check was skipped): 437 of 437 checks passed. The WPF files are not covered by tests.

## Known data fix
The Vendor list previously left out "#% increased Attack Speed" and "+# to all Attributes" because the filter looked at the raw game text (`[Attack|Attack] Speed`) instead of the cleaned text.
Fixed in both generators; downloaded copies made by the old logic are now ignored in favour of the corrected bundled data (generator revision 2).

## Licences and notices
- RePoE data: MIT. Exiled Exchange 2 stat data: MIT (notice kept in `data/trade/`). poe.ninja data via its public API.
- poe.re code and data: not used.
- Not affiliated with or endorsed by Grinding Gear Games. Game content and images are property of Grinding Gear Games.
