# Geurts ESO Beast UI

Developed with AI assistance.

An Elder Scrolls Online HUD with player and party frames, companion health, weapon-coloured skill bars, floating effect expiry alerts, and food and repair reminders.

## Windows

1. Download [**GeurtsESOBeastUISetup.exe**](https://github.com/Geurtsy/GeurtsESOBeastUI/releases/latest/download/GeurtsESOBeastUISetup.exe).
2. Run it and click **Install / Update**. The installer finds the AddOns folder in your active ESO profile, including Documents redirected to OneDrive. If it finds no profile, open ESO once or select the folder with **Browse**.
3. Enable **! Geurts ESO Beast UI**, **! Geurts ESOBeast Minimap**, and **! Geurts Build Snapshot** in ESO's Add-Ons menu. Use **/reloadui** if you installed or updated while already in game.

**Check for updates** shows the latest release and notes from GitHub. **Install / Update** verifies and installs the HUD, Minimap, and Build Snapshot, including any missing companion add-ons on existing installs. It also sets up [LibAddonMenu-2.0](https://www.esoui.com/downloads/info7-LibAddonMenu.html) for the in-game settings. It downloads the verified library from ESOUI and installs it in its own folder when needed. A complete r43 or newer installation is kept in place. The Windows installer includes the .NET runtime.

After you first run the installer, it launches into the Windows system tray each time you sign in. Closing or minimizing its window keeps it running. Right-click the tray icon to **Open Installer**, **Restart**, or **Exit**. Exit stops it until you open it again or next sign in.

Enable **Update installer and add-on automatically** to check for a new installer when the background updater starts and for both updates when ESO opens. The updater verifies the installer download and switches its installed copy before updating the add-on. If Windows locks the add-on files, the updater retries when ESO closes. With automatic updates off, you can update both through **Install / Update**. Run installer 1.0.5 or later once to upgrade from an older updater. Updating the add-on preserves ESO's SavedVariables.

### Crash reporting

Enable **Send ESO crash summaries to public GitHub issues** to capture crashes while the installer runs in the tray, even with automatic updates off. Results come from ESO application errors in the Windows event log or from observing ESO's crash reporter. The summaries include versions and available fault codes, module names and offsets. Game logs, character data, paths, and memory dumps are kept out of the issue. The [official GameLogger](https://help.elderscrollsonline.com/app/answers/detail/a_id/57451/~/how-do-i-use-gamelogger) can collect the separate support bundle on demand.

The watcher uses existing GitHub Git credentials or a user environment variable named `ESO_BEAST_GITHUB_TOKEN`. A fine-grained token needs **Issues** read and write access to this repository. Reports queue locally when GitHub is unavailable and are deduplicated by crash signature. Command-line options include `--enable-crash-reports`, `--disable-crash-reports`, and `--check-crash-reports`.

### Verbose logs

Each add-on keeps its latest 500 diagnostic entries. The shared diagnostics also retain the latest 48 travel and logout milestones.
Type **/esobeastlog** to see the
last 12 entries in chat or **/esobeastlog 50** to see up to 50. With LibDebugLogger enabled, entries also appear under
**ESOBeast** in DebugLogViewer.

The shared diagnostic log records combat state changes, travel confirmations and results, world-state changes,
interaction results, death and resurrection, and ESOBeast Lua errors. Transition entries include the zone, player
activation and loading state, FPS, and latency. Repeated add-on errors are counted to keep the recent history readable.

ESO controls when the log histories are written to **SavedVariables**. A native crash can interrupt that save. With
crash reporting enabled, the Windows watcher keeps up to 12 recent evidence folders under
**%LOCALAPPDATA%/GeurtsESOBeastUI/CrashEvidence**. These hold available ESO reporter files and the last written game
logs, including the diagnostic sections of ESOBeast's last saved histories and LibDebugLogger when installed.
Files last saved before a known client start use the `previous-session-` prefix.
The installed add-on snapshot flags code written after client start or the evidence cutoff.
Its hashes describe the files observed on disk.
Crash evidence uses the matching Live or PTS profile when the watcher can identify the client.
When a native interface log matches the client session, `loading-timeline.json` records the latest loading-screen,
asset-loading, screen dismissal, and server-disconnect timestamps across the full log and refreshed tails.
It also keeps the last recognized list of pending game systems for each load.
While a single ESO client is active, the watcher caches these milestones in memory so a fast restart can preserve them in its crash bundle.
When ESO writes a native `.extra` report, `native-crash.json` records available client phase, build, renderer, and timing.
The watcher flags a clock correction when the reported uptime and observed Windows session corroborate it.
If a captured report predates the matched client, its raw files receive the `previous-session-` prefix.
The watcher saves local crash reporter observations and process exit records even when ESO produces no logs or dump.
It can detect a fresh native reporter even if the game exits before the first process sample.
It can also recover a native report left on disk when its timestamps match a single recently observed ESO exit.
The last three observed exits with code `0` have a separate local archive under
**%LOCALAPPDATA%/GeurtsESOBeastUI/SessionEvidence** so their logs can survive a restart.
If a later Windows fault matches an archived client, the watcher recovers its saved session logs and loading timeline.
A Windows minidump from the local CrashDumps folder is kept with the crash evidence when its process and fault match.
These files stay local.
The watcher logs its own activity to
**%LOCALAPPDATA%/GeurtsESOBeastUI/updater.log**.

## Manual installation

Download the versioned ZIP from the same release and extract **GeurtsWoodlandHUD** into **Documents/Elder Scrolls Online/live/AddOns**. Keep that folder name. Install [LibAddonMenu-2.0](https://www.esoui.com/downloads/info7-LibAddonMenu.html) to open the settings with **/esobeast**. Bandits UI integration is optional.

The latest release also offers separate **GeurtsESOBeastMinimap** and **GeurtsBuildSnapshot** ZIPs. Extract each add-on folder you want into **AddOns**. Install **LibQuestData** for available quest-giver pins on the world map and minimap. Select a quest starter on the world map to show its route. The HUD and minimap use the published defaults on new profiles and keep existing saved preferences. The HUD's **Reset ESO Beast UI settings** button restores the published HUD defaults.

## Settings

- **HUD** — Type **/esobeast**. **Add-ons** shows the HUD and its companions, including which require installation or enabling. Search at the top to find available settings across the HUD and installed companions. **Advanced** holds detailed options, **Combat Display** controls panel visibility, and **Hotkeys** lets you bind shortcuts.
- **Minimap** — Open **/esobeast > Minimap** for map size, opacity, zoom, pin filters, world guides, navigation and map readouts. **Advanced > Minimap** holds world labels, route styling and map tile appearance. Install and enable **! Geurts ESOBeast Minimap**, a separate add-on available through the Windows installer or its own ZIP. **/beastmapsettings** also opens its standalone settings.
- **Geurts Tools** — In **/esobeast > Geurts Tools**, check your last capture, save a build, choose a preferred guild or export its roster. **Advanced > Geurts Tools** holds snapshot fields, automatic capture triggers, timing and detailed guild export options. Install and enable **! Geurts Build Snapshot**, a separate add-on available through the Windows installer or the [GeurtsBuildSnapshot ZIP in the latest release](https://github.com/Geurtsy/GeurtsESOBeastUI/releases/latest). Its standalone settings also remain available under **Settings > Addons > Geurts > Build Snapshot**.
- **Video Performance** — On PC, the separate **Geurts ESOBeast Performance** add-on replaces the suite's FPS monitor with live FPS and 60 seconds of frame-time, latency, and Lua heap history. The Lua heap covers the shared UI scripting environment. ESO exposes add-on pool and script CPU readings on supported clients. Use **/esoperfhud full**, **compact**, **off**, or **reset** to control the display. The optional `ComputerProfile.lua` adds a static hardware inventory and installed RAM capacity. Open **/esoperformance** or choose **Open Performance** in ESO Beast Manager. **Advanced Performance Settings** offers individual controls, change review, measurements and undo. It includes the hidden foreground FPS cap and a reference for engine settings in UserSettings.txt. **Dungeon Benchmarks** keeps a run history and recommends one change at a time based on comparable runs. Detailed tooltips appear in **ESO Settings > Video**.
- **Dungeon benchmarking** — Open **/esoperformance → Dungeon benchmarks**. Set an FPS target and record a group dungeon with your current Video settings or ESO's highest preset. Repeat the same dungeon and difficulty with a similar group and route. The wizard compares FPS, frame pacing, and hitches per minute against the baseline and can stage one recommended Video change for review before the next run.

### Companion add-on discovery

The themed menu discovers installed add-ons whose manifest ID starts with `GeurtsESOBeast` or whose title starts with **Geurts ESO Beast**. For separately developed companions, expose a table named `<AddOnId>Settings` with a no-argument `GetControls` function that returns fresh LibAddonMenu option tables, including tooltips. An **Advanced** submenu becomes a themed Advanced page. The optional `OpenStandalone` function or `settingsLocation` text directs players to settings hosted elsewhere.

Add-ons with other IDs can register a descriptor under `GeurtsESOBeastSettingsProviders[addonId]` before the menu opens. A descriptor with a `title` can also list a separate add-on that is available to install. Optional `name` and `description` fields customize its menu entry.

**Upkeep Panel** lets you choose which food, gear, backpack and bank readouts appear. Countdowns, common warning thresholds and shortcut visibility are on the main page. Open **Advanced > Upkeep panel** for readout formats, the low-bank warning and individual shortcut buttons.

**FPS and Ping** controls the live readouts, warning thresholds, and frame-time or latency chart. Open **Advanced > FPS and Ping** for history length, chart limits, and sampling cadence.

**Chat** lets you keep the chat window during Geurtsy Mode combat or use cards with adjustable reading time, text size, and opacity. Open **Advanced > Chat** for message and line limits, card dimensions, spacing, and fade times.

**Target Info** lets you choose which targets appear, whether the last target stays visible, and how health and debuffs are displayed. Open **Advanced > Target Info** for identity details, memory duration, panel size, and debuff readouts.

**Death Recap** controls when the recap opens, how much combat history it shows, and which equipment and Soul Gem readouts appear. Open **Advanced > Death Recap** for sorting, event columns, cursor behavior, and screen appearance.

**Interaction & Cursor** lets you choose world and player prompts, the wayshrine quest picker, and the HUD travel confirmation independently. Open **Advanced > Interaction & Cursor** for prompt text, the player actions menu, and Cursor Key buttons.

**Ability Bars** gives you combat visibility, expiry warnings, tile animation and weapon-bar alert choices. Open **Advanced > Ability Bars** for counter precision, icon sizes, and the position, timing and contents of floating expiry alerts.

**Player Buffs** gives you separate switches for beneficial effects, debuffs, permanent effects and the recall cooldown. **Advanced > Player Buffs** holds utility categories, row and countdown options, and tooltip details. Party buff counters and tooltips have independent controls under **Advanced > Party & Companion**.

**Party & Companion** controls which members appear, their order and names, travel and group-management shortcuts, and the companion's away and shield readouts. Use **Advanced > Party & Companion** for columns, party labels, companion placement, and alert details.

**Quest Tracker** can show the focused quest, tracked quests, quests ready to turn in or the full journal. Use its main page for empty-view behavior, locations, objectives and travel buttons. Open **Advanced > Quest Tracker** for sorting, page limits, objective detail and individual buttons.

### Loot Log history

Use the filter on the Loot Log to switch between reward categories or show the current character. In **Loot Log** settings you can also set retention and decide which new rewards to record. **Advanced > Loot Log** holds sort order, scrolling, icons, and tooltip details.

## QuickSlots

Free the HUD cursor, then left-click an empty QuickSlot or right-click a filled QuickSlot to open the picker. Filter by **Items**, **Food**, **Potions**, **Collectibles**, **Quest Items**, **Emotes**, or **Quick Chat**. Search within that category and click an option to assign it to the slot.

Choose **Set Hotkey** in the picker, or go to **Controls → Keybindings → Geurts ESO Beast UI**. The assigned key appears on the HUD tile. Press the slot key or left-click a filled tile to select it, then press ESO's usual QuickSlot key to activate it.

With the HUD cursor free, drag a filled QuickSlot onto another wheel position to move or swap its assignment. Hotkeys stay with their positions. Releasing outside the bar cancels the drag.

Drag **Move** on the left side of the QuickSlot frame to reposition the whole bar. Right-click **Move** for **Reset layout**.

Open **QuickSlots & Potions** for the assignment lock, low-stock warning, starting picker category and layout reset. **Advanced > QuickSlots** holds picker sizing, sorting, search behavior and tile display details.

## Publishing an update

Follow the ESOUI coding and release rules in [AGENTS.md](AGENTS.md). The HUD loads without optional libraries. Install LibAddonMenu-2.0 for settings, LibFoodDrinkBuff by Baertram for food and drink data, CQuestTracker by Calamath for quest tooltips, or LibDebugLogger for diagnostics. The HUD and Minimap include IBM Plex Mono under the SIL Open Font License.

Update the add-on version and AddOnVersion fields in **GeurtsWoodlandHUD/GeurtsWoodlandHUD.txt**, commit, and push a matching tag such as **v1.0.111**. Bump the optional add-ons' own manifest versions when changing them. For installer changes, bump `Version` in **installer/GeurtsESOBeastUISetup.csproj**. The workflow verifies all three add-on ZIPs with the Windows installer before publishing them with the installer and its version metadata.

To build locally on Windows, install the .NET 10 SDK and Python, then run `python -m pip install lupa==2.8` and `./scripts/Build-Release.ps1`. The build compiles the packaged Lua files against Lua 5.1, and the release files appear in **artifacts**.

After GitHub publishes the release, Actions submits each newer add-on ZIP to its existing ESOUI listing. ESOUI still reviews the upload before distributing it through Minion. Set the repository Actions secret named `ESOUI_API_TOKEN` using a token from the [ESOUI API Token Manager](https://www.esoui.com/downloads/filecpl.php?action=apitokens).

Run **Publish add-ons to ESOUI** manually with **Validate with the ESOUI test endpoint** checked to verify an existing release without updating the listings. For an interrupted submission, rerun the failed job or run it manually with validation unchecked and the release tag selected. Listings already at that version or a newer one are skipped.
