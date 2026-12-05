# Geurts ESO Beast UI

An Elder Scrolls Online HUD with player and party frames, companion health, weapon-coloured skill bars, floating effect expiry alerts, and food and repair reminders. Developed with AI assistance.

## Windows

1. Download **GeurtsESOBeastUISetup.exe** from the [latest GitHub release](https://github.com/Geurtsy/GeurtsESOBeastUI/releases/latest).
2. Run it and click **Install / Update**. The installer finds the AddOns folder in your active ESO profile, including Documents redirected to OneDrive. If it finds no profile, open ESO once or select the folder with **Browse**.
3. Enable **! Geurts ESO Beast UI** in ESO's Add-Ons menu. Use **/reloadui** if you installed or updated while already in game.

**Check for updates** shows the latest release and notes from GitHub. **Install / Update** verifies the add-on package and sets up [LibAddonMenu-2.0](https://www.esoui.com/downloads/info7-LibAddonMenu.html) for the in-game settings. It downloads the verified library from ESOUI and installs it in its own folder when needed. A complete r43 or newer installation is kept in place. The Windows installer includes the .NET runtime.

With automatic updates enabled, the updater starts when you sign in to Windows and checks GitHub each time the ESO game process opens. Uncheck **Install updates when ESO opens** to turn it off. The updater also checks the settings library, keeps the previous version of each package it replaces, and leaves ESO's SavedVariables in place.

## Manual installation

Download the versioned ZIP from the same release and extract **GeurtsWoodlandHUD** into **Documents/Elder Scrolls Online/live/AddOns**. Keep that folder name. Install [LibAddonMenu-2.0](https://www.esoui.com/downloads/info7-LibAddonMenu.html) to open the settings with **/esobeast**. Bandits UI integration is optional.

## QuickSlots

Free the HUD cursor, then left-click an empty QuickSlot or right-click a filled QuickSlot to open the picker. Filter by **Items**, **Food**, **Potions**, **Collectibles**, **Quest Items**, **Emotes**, or **Quick Chat**. Search within that category and click an option to assign it to the slot.

Choose **Set Hotkey** in the picker, or go to **Controls → Keybindings → Geurts ESO Beast UI**. The assigned key appears on the HUD tile. Press the slot key or left-click a filled tile to select it, then press ESO's usual QuickSlot key to activate it.

With the HUD cursor free, drag a filled QuickSlot onto another wheel position to move or swap its assignment. Hotkeys stay with their positions. Releasing outside the bar cancels the drag.

Drag **Move** on the left side of the QuickSlot frame to reposition the whole bar. Right-click **Move** for **Reset layout**.

## Publishing an update

Update the add-on version and AddOnVersion fields in **GeurtsWoodlandHUD/GeurtsWoodlandHUD.addon**, commit, and push a matching tag such as **v1.0.53**. The release workflow publishes the versioned ZIP and the Windows x64 installer. The installer tracks published stable releases.

To build locally on Windows with the .NET 10 SDK, run **./scripts/Build-Release.ps1**. The release files appear in **artifacts**.
