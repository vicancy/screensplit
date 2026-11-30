<p align="center"><img src="Assets/ScreenSplit.png" width="96" alt="ScreenSplit icon"></p>

# ScreenSplit

**Custom maximize zones for every display.**

Divide your screen into spaces for the way you work. Move a window into a zone, then use its usual maximize button to fill that zone. Restore it to return to its previous size and position.

Use columns on a wide display, stacked zones on a portrait monitor, or create your own layout with up to 16 zones per display.

**Windows 10/11, 64-bit · Early preview**

## Get started

Download `ScreenSplit-win-x64.zip` from this repository's **Releases** page and extract it. The portable package includes .NET, so no separate runtime installation is needed.

If you have Node.js 22 or newer (x64) and Git, you can install directly from GitHub instead:

```powershell
npm install -g --install-links github:vicancy/screensplit
screensplit
```

npm downloads and sets up the app for you. Allow npm install scripts to run, then use `screensplit` from any terminal to open it.

1. Open `ScreenSplit.exe` from the extracted folder, or run `screensplit` if you installed with npm. Keep the extracted files together if using the ZIP download.
2. Select the display you want to set up. Use **Identify displays** if you are unsure which one to choose.
3. Choose a preset. To customize it, select a zone and split it left/right or top/bottom. Drag the dividers to resize zones and adjust **Zone gap** for spacing.
4. Click **Save and apply**.
5. Move a window into the zone you want, then maximize it.

Each display starts as one whole-screen zone. Choose a split layout to start using smaller zones. If a window overlaps several zones, it maximizes into the one it overlaps most.

## A layout for each display

Set up stacked zones on your portrait monitor at home and columns on your office display. ScreenSplit remembers each monitor's saved layout on this PC and reuses it when that monitor is recognised again.

The same monitor can also have separate landscape and portrait layouts. Change its orientation in Windows, configure and save a layout for each orientation, and ScreenSplit will switch between them automatically. Existing saved layouts remain the starting point until you save each orientation separately.

You can switch displays or orientations while editing without losing your drafts. Click **Save and apply** before closing settings to keep your changes.

## Everyday controls

- **Keep it running:** closing the settings window leaves ScreenSplit active in the system tray.
- **Pause or exit:** right-click the tray icon to pause zoning, reopen settings, or exit ScreenSplit. Pausing or exiting returns managed windows to normal full-display maximize.
- **Choose which displays use zones:** turn off **Use zones on this display** for the selected display and orientation, then save.
- **Start automatically:** enable **Start when I sign in**. Keep the application folder in the same place so this continues to work.
- **Choose your language:** select **Follow system**, **English**, or **Chinese (Simplified)**. The language changes immediately and your layout drafts are preserved.

## Compatibility and troubleshooting

ScreenSplit works with resizable desktop windows that use the normal Windows maximize button. F11 fullscreen, fullscreen games, and custom fullscreen modes are not supported.

- **A window will not fit a zone:** some apps have a minimum window size. Try a larger zone.
- **A window briefly fills the whole screen:** some apps show their normal maximize size before ScreenSplit adjusts it.
- **An administrator app ignores zones:** ScreenSplit needs to run with the same administrator permissions to manage that app.
- **A monitor's layout is not recognised:** changing a cable port, dock, or display driver can make Windows report it as a different monitor. Select that display and save its layout again.
- **Zoning stops working:** exit ScreenSplit from the tray and reopen it. Your saved layouts will be reloaded. Screen reconnection, sleep/resume, and Remote Desktop are still being tested in this preview.

Preview builds are unsigned, so Windows may show a security warning when opening them.

## Updating

Exit ScreenSplit from the system tray before replacing the application files, then open the new version. Your settings are stored separately and will be kept.

For an npm installation, exit ScreenSplit and rerun `npm install -g --install-links github:vicancy/screensplit` to update. Use `npm list -g --depth=0` to see installed packages. To remove it, turn off **Start when I sign in**, exit the app, and run `npm uninstall -g @vicancy/screensplit`.

If you move the application folder and use **Start when I sign in**, turn that option off and back on from the new location.

## Privacy

ScreenSplit works locally. The app has no telemetry or network access, and does not capture your screen or read window contents. The npm installer connects to GitHub to download and verify the app.

Settings and diagnostic logs are stored in `%LOCALAPPDATA%\ScreenSplit`. They may contain monitor identifiers and local file paths, so review them before sharing.

## License

[MIT](LICENSE).
