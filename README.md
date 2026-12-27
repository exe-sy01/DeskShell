# DeskShell

A Windows 11 shell of its own: the taskbar is replaced by a **notch** at the top of the screen that grows into a Home panel, with an app drawer for a Start menu, instant file search across every drive, a file explorer, a Task Manager, a terminal, Alt+Tab, snap zones and a game mode that gets out of the way. Everything is in one dark, rounded style, and none of it needs administrator rights.

Choose **Settings → Bars and layout → Top bar → Shell** and save changes for a full-width bar inspired by [end-4’s illogical-impulse](https://github.com/end-4/dots-hyprland). Click a workspace number or scroll over the numbers to switch Windows virtual desktops. Right-click the numbers to see all desktops or create one. The highlighted number follows Windows across monitors. The full bar stays visible with its glow along the bottom edge. Hover over the clock for Home. Click the track, system meters, planner, tray, notifications, volume or quick settings for a small panel beneath that control. Click again to close it or use the expand icon for the full page. Compact screens hide some controls. Switch back to Clock notch or Classic island at any time. The dock is configured separately.

The **Animate workspace switches and window tiling** option under Bars and layout follows the Windows animation preference. On Windows builds 26100 and 26200, Shell requests a direct Explorer transition. Other builds use the Windows desktop shortcuts, so long jumps can pass through intermediate desktops. Tiling uses the motion speed from the floating layout settings.

### Workspace overview

In Shell, use the overlapping windows button beside the workspace numbers or press **Ctrl+Alt+Up** (default). Click a workspace to browse it, double-click to switch, or click a large preview to focus the app. Drag a large preview or a small thumbnail onto another workspace to move the window without leaving the current desktop. Scroll over the workspace strip for more destinations, including while dragging. Escape cancels the drag or closes the overview.

Number keys 1–9 browse desktops. Arrow keys select windows, Enter opens the selection and Page Up/Down changes pages. Windows supplies live DWM thumbnails. Minimised apps show a label, and inactive or protected surfaces may show a frozen or blank image. Moving other apps uses the Explorer interface on Windows builds 26100 and 26200. Use Win+Tab on other builds.

### Shell sidebars and tiling

Click the arrows at the outer ends of the Shell bar. The left sidebar lists eligible windows and offers three layouts. **Balanced** splits the work area into similar-sized tiles. **Master** gives the first window the larger section. **Off** restores normal windows that are still in their assigned tiles. Tiling starts off and the chosen mode is saved. It runs independently on each monitor of the current Windows desktop. Use Settings → Windows to adjust the snap zone gap.

Click a window title to focus it, the star to make it first, or the adjacent button to float or tile it. Moving or resizing a tile manually floats it for the session. **Retile all** clears those exceptions. Maximised and minimised windows, dialogs, hosted tabs, always-on-top windows and apps with placement rules stay separate. Very small layouts are skipped. Game mode pauses arrangement.

The right sidebar has playback controls, volume, mute, Do not disturb, upcoming plans and shortcuts to Home pages. Press Escape or click outside to close either sidebar.

![The notch's Home panel](docs/screenshots/notch-home.png)

| Search files: every file on every drive, as you type | The file explorer |
|---|---|
| ![Search files](docs/screenshots/search-files.png) | ![File explorer](docs/screenshots/file-explorer.png) |

| App drawer (tap the Windows key) | The terminal: PowerShell, Command Prompt and WSL in tabs |
|---|---|
| ![App drawer](docs/screenshots/app-drawer.png) | ![Terminal](docs/screenshots/terminal.png) |

## Install it

Needs Windows 10 (2004) or 11 and the [.NET 10 desktop runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Build it, then install:

```
.\build-release.ps1
dist\DeskShell.exe --install
```

This copies DeskShell to `%LOCALAPPDATA%\Programs\DeskShell` (no admin needed) and adds it to the Start menu and to Settings → Apps → Installed apps, where you can uninstall it. Settings → *Install DeskShell* does the same from a running copy. Uninstalling keeps your settings in `%APPDATA%\DeskShell`.

Or run it from source without installing: `dotnet run --project src/DeskShell`.

### First launch

DeskShell opens a separate setup window before it touches the taskbar, takes over shortcuts or starts background services. Existing profiles see the tour once with their saved choices selected.

![DeskShell setup showing the live layout and colour preview](docs/screenshots/setup.png)

1. Preview the notch or classic island, pick a theme and choose which bars appear on your monitors.
2. Choose which Windows controls DeskShell handles, whether to index file names and how to handle fullscreen games.
3. Check the Home, app drawer and Quit shortcuts. Clear any optional shortcuts you want to leave free.
4. Review your choices and decide whether to start at sign-in. **Enable DeskShell** saves everything together before the shell starts.

Closing setup or pressing Escape leaves the saved profile untouched and exits. If saving fails, setup stays open so you can retry. To repeat the tour, quit DeskShell first and run `DeskShell.exe --setup` or `dotnet run --project src/DeskShell -- --setup`.

**Getting the normal taskbar back:** `Ctrl+Alt+Shift+Q`, or the ✕ in the shell. If DeskShell crashes or is ended, a watchdog process brings the taskbar back. DeskShell waits for the watchdog before hiding the taskbar and restores it if the watchdog stops. DeskShell leaves Windows' taskbar settings such as auto-hide alone. To keep the Windows taskbar on screen alongside DeskShell, use the switch in Settings.

**Updates:** save a GitHub repository you trust (`owner/name`) under **Settings → General**. DeskShell checks its latest release once a day and offers newer ZIP releases that have a GitHub SHA-256 digest. It compares the download with that digest before extracting or running anything. To publish an update, bump `<Version>` in `src/DeskShell/DeskShell.csproj`, run `build-release.ps1`, and attach `release\DeskShell-<version>.zip` to a release tagged `v<version>`. With no repository set, nothing is checked.

## Optional parts

DeskShell is the notch (or the classic island), the drawer, the shell, Alt+Tab and the window tools. Everything else is optional: DeskShell works without it, and each part has a switch in Settings → General (or does nothing until you connect it).

| Part | Default | What happens when it's off |
|---|---|---|
| **File explorer** (Win+E) | On | Win+E, the drawer's folder links and "show in folder" use Windows' File Explorer. Opening *every* folder in DeskShell's explorer is a separate switch, off by default. |
| **Task Manager** (Ctrl+Shift+Esc) | On | Ctrl+Shift+Esc and the Tools menu open Windows' Task Manager. |
| **Search files** (Alt+F) | On | No index is kept (switching it off deletes it) and Alt+F is left to apps. The hotkey can be changed or cleared. |
| **Terminal** | On | Tools, the drawer's Terminal button and the explorer's *Open in Terminal* use Windows Terminal (or, without it, the shells' own console windows). |
| **Sage** (the author's PCAssistant voice assistant) | On, only if it's installed | DeskShell doesn't connect to it and its notch tab goes. Without PCAssistant installed there's nothing to switch off. |
| **Claude Code** | Not connected | Nothing is changed in Claude Code until you press *Connect Claude Code*, which adds DeskShell's hooks (and *Disconnect* removes them). |
| **Discord calls and DMs** | Waiting for AIChat | See **Settings → Bars and layout → Discord** for connection status. After updating AIChat, right-click Discord in the tray, choose **Quit Discord**, then reopen it. Reloading the window with Ctrl+R leaves the old pairing helper running. |
| **Planner and Quick settings** | Notch tabs | [Add tasks and calendars, control devices and use the mixer](docs/smooth-feature-plan.md#5-notch-activity-and-planning--implemented). Win+A, Win+B and Copy code are optional under **Settings → General**. |
| **Spotify details** | Optional | The [Spicetify extension](#spotify-details) adds album, progress, queue and playback details to Music. |
| **Voicemeeter** | Used if installed | The mixer tile shows Windows' own outputs only. |

## Look

Open **Settings → Appearance** to preview a theme. *Midnight*, *Pine*, *Ember* and *Porcelain* join *Black*, *Graphite*, *Light* and *Windows*. Use the Windows accent or set each colour with the swatch picker or a hex value. **Save changes** applies the theme to the notch, drawer, shell, explorer, Task Manager and settings.

The Windows-key drawer uses the same colours whether it grows from the notch or opens as a floating panel. For a smaller launcher, click **Apps** on the notch and start typing. Enter opens the first match and Escape returns to your previous window. Hovering over the notch keeps keyboard focus in your current app.

In the notch header, **Edit bar** lets you drag tabs into place on either monitor. You can also focus a tab and move it with **Alt+Left** or **Alt+Right**. **Done** saves the order across monitors. **Cancel** or **Escape** discards the draft. The notch reveal follows the Windows animation preference.

## Search and shortcuts

Open the drawer with the Windows key or use the notch's **Apps** tab. Try `(42 + 8) * 3` and press Enter to copy the result. Use `settings display`, `files report`, `timer 10` or `focus 25`. Durations are in minutes, from 1 to 180. Type `timer` during a session to pause, resume or cancel. Timer and focus share one slot and survive restarts.

Use `gh rust`, `yt lo-fi`, `wiki London` or `web weather` to search GitHub, YouTube, Wikipedia or Google. The browser opens only when you choose the action.

Hold Alt after pressing **Alt+Tab** and type letters to filter. Backspace edits the filter. Use **1–9** to switch to a numbered preview, **Delete** to request a normal close or Escape to cancel. In **Settings → General** you can enable **Win+1–9** for the dock. Add Shift or middle-click an app to request another window.

## Clipboard and stash

Drop files onto the notch to keep references to them. Open **Clipboard** to search, click to copy or drag items out. Use the arrow keys in the search field and press **Enter** to paste into the previous app. If focus changes, the item stays copied. **Ctrl+Enter** copies, **Ctrl+Tab** changes filters and **Ctrl+P** pins or unpins the selected item.

**Settings → General** controls clipboard capture, optional file and image history and optional **Win+V**. Recent items stay in memory. Pins are unencrypted under `%LOCALAPPDATA%\DeskShell\ClipboardPins`. Files are stored as paths. **Clear recent** keeps pins. Dragging a picture out creates a temporary PNG, scheduled for deletion after ten minutes or normal exit.

See the [staged Smooth feature checklist](docs/smooth-feature-plan.md) for coverage and remaining work.

## App customisation

Open **Settings** and select **Viewer**, **Explorer** or **Task Manager**. Each can follow DeskShell or use its own colour theme. The swatches preview the palette. **Save changes** applies your choices. Each page has its own reset button, and closing without saving discards the draft.

- **Viewer** controls the photo background, zoom and pixel scaling, gallery and filmstrip sizes, labels, sort order, comparison, wrapping, slideshow timing and playback. Starting volume, speed and loop apply to new windows. Existing videos keep playing at their current settings.
- **Explorer** controls file name and icon sizes, rows and tiles, details columns, preview width, Home sections and the recent file limit. The starting folder applies to the plus button and new windows without a specified path. Ctrl+T can duplicate the current folder or open the starting folder. Saved folder views take priority over the default.
- **Task Manager** controls the starting page, refresh interval, process sections and sorting, visible columns, row height, icons, details pane, heat map intensity and graph style. Search includes hidden sections. Changing the interval clears graph history to keep the time axis accurate.

## DeskShell Viewer

In **DeskShell Files**, right-click a folder, a picture, a video or a selection of media and choose **Open in DeskShell Viewer**. You can also use **Tools → DeskShell Viewer** or run `DeskShell.exe --viewer "C:\Pictures"`.

To make Viewer your default inside DeskShell, enable **Settings → Explorer → Use DeskShell Viewer by default for photos and videos** and save. The switch starts off. It affects opening supported files from DeskShell, including double-click, Enter, search results and the notch. Space still previews files with Quick Look. Windows file associations stay unchanged, and **Open with default app** in Viewer always uses Windows.

- A folder opens a gallery with filename search, type filters and sorting. A single file opens with neighbouring media in the filmstrip. Use the heart to keep a local favourites list. Opening two photos together starts a linked comparison.
- Use **G** for the gallery, **T** for the filmstrip, **F** for favourites, **F5** for a slideshow and **F11** for full screen. **Ctrl+O** opens files and **Ctrl+Shift+O** opens a folder. You can also drag files into the window.
- Scroll over a photo to zoom around the pointer. Drag to pan. Press **0** for fit, **1** for actual pixels, **C** to compare or **P** to sample a colour. In comparison mode the right image stays pinned as you browse on the left.
- Press **I** for file information, camera details when available and a brightness histogram. **E** opens the editor. Rotate, flip, crop, resize or adjust brightness, contrast and saturation. Use **Ctrl+Z** and **Ctrl+Y** for undo and redo. **Ctrl+S** exports a new PNG, JPEG or WebP without overwriting an existing file. Edits are local to the open collection. Exports contain rendered pixels without the original metadata.
- Use **Space** to play or pause a video or animation. Videos support scrubbing, speed, volume, mute (**M**) and looping. Playback uses the installed Windows codecs. If decoding fails, use **Open with default app**. The editor is for still images.

Images are decoded with Magick.NET. Still images are limited to 64 megapixels and 32,768 pixels per side. Large GIF and WebP animations can fall back to the first frame. Run `dotnet run --project tests/DeskShell.Smoke -c Release -- --viewer` to test local fixture images and silent MP4 playback.

## Control centre

Press **Ctrl+Alt+O**, use the Control centre button in the expanded notch, or open **Tools → Control centre**. Change or clear the four shortcuts at the bottom of **Customisation**.

- **Customisation** previews palette overrides, dock and notch backgrounds, glow, size and clock type size. Drag the six Home slots to swap their contents. Choose a larger span to cover adjacent slots, or enable freeform placement to drag and resize cards on the preview. A slot can open a tool, app or file. Name a preset and choose **Save & apply preset** to keep the look and card, tab and dock control layout. Loading a preset previews it until you apply.
- **Storage visualiser** scans a drive or folder on demand. Click a folder in the treemap to explore it. The map uses logical file lengths, counts hard links separately and skips reparse points and inaccessible files.
- **Quick sharing** makes text and link QR codes locally. For a file, choose a private IPv4 adapter and share one file. Keep this page open. The unencrypted HTTP link allows one download and expires after five minutes, including transfer time. Use a trusted LAN. DeskShell leaves your firewall unchanged.
- **Privacy mode** covers all displays with **Ctrl+Alt+Shift+P**. Escape or the same shortcut resumes. DeskShell suppresses its notch popups and temporarily disables Windows notification banners. Other overlays or a capture of a specific window may still show information. Use **Win+L** for a secure lock.
- **Window parking** minimises an app to a clickable edge tab. Press **Ctrl+Alt+P** or hold Alt while dropping a window at the left or right edge.
- **Quick translation** opens selected text in Google Translate in your default browser with **Ctrl+Alt+T**. The selection goes into the URL and may appear in browser history. Use the manual text box for apps without selection support or to choose a different target language.
- **App progress** lists progress published to the Windows taskbar. The notch clock shows the first task when activity indicators are enabled and a call or focus timer isn't taking priority.
- **Monitor controls** offer a 15-second display mode trial, HDR or advanced colour where supported, and DDC/CI controls for compatible external displays. Switching inputs may require the monitor buttons to get back.
- **Windows reliability** groups recent events by date and failure type. Expand an event to read the local description. Several records can refer to one incident.
- **Application tabs** groups two or more compatible windows in a resizable frame. DeskShell saves open groups locally, including tab order, active tab and frame placement. Restarting DeskShell reconnects matching windows. Startup only reconnects existing windows. For an unpinned group, open any missing apps and use **Control centre → Application tabs → Restore group**. **Detach** removes one window. In Shell, click **Application tabs** on the top bar. Enter a bar label when grouping windows, or use **Pin to bar** on an existing group. Click the label to launch missing applications and group their windows, or to bring an existing group forward. Click again to minimize the active group and once more to restore it. Launching starts the saved executable without document arguments. Right-click **Application tabs** for all shortcuts. Closing the frame releases the windows and keeps pinned shortcuts. Unpinned groups are forgotten on close. Custom window frames, games and elevated apps may resist grouping.

## What's in it

**Desktop widgets** live on the Windows desktop on either monitor. Open **Ctrl+Alt+R → Widgets**, choose a source and display, and click **Add to desktop**. Drag the title to move a widget or its lower-right corner to resize it. DeskShell saves the layout in `%APPDATA%\DeskShell\widgets.json`.

Pick a DeskShell tile for interactive controls, a picture to display it, or a file, folder, app shortcut or web address to open it.

For an app such as Tandem, choose **Live window**, select its window, and leave **Click and type inside the widget** checked. This moves the running window into the widget. Click its controls or type directly into its fields on the desktop. **Release** returns the app to its previous window position and leaves a preview. **Use here** turns an existing preview into an interactive widget and gives a small preview more room. Removing the widget or quitting DeskShell also releases the app. If Windows denies access to a higher-privilege app, use preview mode. Named workspace restores keep pinned apps in their widgets.

**Radial menu** opens at the pointer with **Ctrl+Alt+R**. Choose Widgets, Workspaces, Switcher, Review, Files or Apps. Arrow keys and Enter also work, and Escape dismisses the menu. Change its shortcut under **Settings → General**.

**Named workspaces** save the Tandem session and the editor window you choose, including each window's monitor, size and maximized state. In the notch's **Tandem workflow** tab, open **Workspaces**, name the layout and choose **Save layout**. **Restore** brings both windows forward and can relaunch closed apps. With Tandem closed at capture time, DeskShell places it on the other available monitor. For VS Code, Cursor, VSCodium and Windsurf, you can also choose the editor project folder to reopen. Workspace definitions live in `%APPDATA%\DeskShell\workspaces.json`.

**Quick switcher** opens with **Ctrl+Alt+K** or **Switcher** in the notch. Search by session, project folder, workspace or window title. Use the arrows and Enter to open the result, or Ctrl+Enter for a session's Changes view. The shortcut can be changed in DeskShell settings.

**Session review** shows files from the latest Tandem review snapshot and the checks recorded for that snapshot. Click a file for its saved patch or a check for its output. For sessions without a snapshot, DeskShell shows recorded tool diffs and check history. Review refreshes as Tandem commits changes to its local profile.

**Tandem workflow** opens recent sessions from the notch. Pick a session and choose **Resume chat**, **Changes** or **Project** to open that view in Tandem. **Open workflow** keeps the current session. The Workflow button in Tandem's toolbar also opens the native sidebar, where you can switch sessions and see whether the current one is working or awaiting approval. DeskShell reads session titles and folders from Tandem's local database. For a portable installation elsewhere, set `TANDEM_EXE` to the workflow-enabled executable and restart DeskShell. Both apps honour `TANDEM_DATA` for a custom profile.

**Settings → Clock notch** previews the clock at its actual size. Choose Classic, Minimal, Digital or Calendar, then adjust the width, height, corners, typeface, clock format and date. Under **Edge glow**, preview Breathing, Laser swipe, Scanner, Ripple, Aurora or Heartbeat. Adjust the colour and speed (0.5× to 2×), choose Steady or turn the glow off. The notch follows Windows’ animation preference. You can also change the hover delay or hide the pet and activity indicators. Right-click the clock and choose **Customise clock notch** to go straight there. Save changes to apply the face across monitors.

**Notch** (the island's default look): a small clock against the top edge of the screen, its edges slowly breathing in a colour you pick. Rest the mouse on it (or press `Alt+Space`) and it grows into **Home**: cards for screen time today, CPU / memory / disk, weather, Voicemeeter's VAIO / AUX / VAIO3 faders (with level meters and mute), what's playing (with back / play-pause / next) and quick notes, with a tab bar for bigger views of each plus Notifications, Background apps, open Windows, Clipboard, a Focus timer, Files and Apps. The palette button in its header picks the edge-glow and panel colours and turns breathing on or off; **+** on the tab bar chooses which tabs show. While a focus timer runs, the notch shows the time left. New notifications (and Discord DMs and mentions) pop out of the notch for a few seconds, and so does each new song, with its cover and back / play-pause / next buttons (click elsewhere on it for the Music tab; Settings → Bars and layout switches song pop-ups off); Settings → Bars and layout can switch off Windows' own banners for every app while DeskShell runs (each app's previous setting is restored when DeskShell quits). Screen time and notes stay on this PC (`%APPDATA%\DeskShell\screentime.json`, `notes.json`). Other programs can open Home by setting the `DeskShell.ToggleHome` event. Settings → Bars and layout switches back to the classic pill below.

**Telegram** — The paper plane on the Shell bar opens the unread total, recent notifications and **Open Telegram**. The default Desktop mode uses the window title and Windows notifications. Count alerts can include muted chats.

For a direct connection, use the gear in the Telegram flyout or **Settings → Bars and layout → Telegram → Connect or manage Telegram API**. Get your own API ID and hash at [my.telegram.org/apps](https://my.telegram.org/apps), enter them locally, and scan the QR code from **Telegram → Settings → Devices → Link Desktop Device** on your phone. If prompted, complete two-step verification. DeskShell is an unofficial client using [Telegram’s TDLib notification API](https://core.telegram.org/tdlib/notification-api). The connection creates a separate full account session. DeskShell uses it for unread counts and active notifications. It does not send messages or mark conversations read. Selecting an alert opens Telegram Desktop.

The TDLib database lives under `%LOCALAPPDATA%\DeskShell\Telegram`. Windows Data Protection protects the credentials and database key for the current user. Use **Sign out of DeskShell** to end the session and return to Desktop mode. You can also revoke it from Telegram’s Devices list. Disabling previews or notifications controls display and does not sign out.

**Notifications in the notch**: the **Notifications** tab lists Windows' recent notifications and unread Discord DMs and mentions, newest first, with the apps they came from on the left (click one to see only its own). Click a notification to open it (Discord at the message, other apps by starting them); middle-click or right-click → *Hide* takes it off the list, and **Clear** takes everything off. Windows doesn't let other apps dismiss its notifications, so they stay in Windows' own list, which the tab can open. It also has Windows' Do Not Disturb switch, and clicking a notification that pops out of the notch opens this tab. While the AIChat Discord plugin is connected, Discord's own Windows notifications are left out, so each DM or mention shows once, with the sender's profile picture (other Discord notifications, such as friend requests, are then only in Windows' list).

**Background apps in the notch**: the **Background apps** tab shows the tray icons the taskbar would (Discord, Steam, OneDrive…) as cards with each app's name and status. Clicking one is the same as clicking its tray icon: left-click usually opens the app (and the notch closes), right-click shows its menu (Quit, Settings…) with the notch staying open just below it until you pick something or click away.

**Voicemeeter in the notch** (if Voicemeeter is installed): the **Voicemeeter** tab is a small mixing desk for Voicemeeter, Banana or Potato. Every input with a device (microphones, line-ins) and every virtual input (VAIO, AUX, VAIO3) and output (A1…, B1…) gets a fader with a live level meter and a mute button; inputs also have a button for each output, lit when they're sent there. Drag or scroll a fader, double-click it for 0 dB; scroll elsewhere to move along the desk. *Restart audio engine* fixes crackling or a device that went missing, and *Open Voicemeeter* brings up its window (or starts it). It talks to Voicemeeter through its own remote API, and changes made in Voicemeeter show up here within a couple of seconds.

![The Voicemeeter tab](docs/screenshots/voicemeeter.png)

**Claude in the notch**: a little blob with a visor lives at the right of the closed notch. Its eyes follow the mouse, it blinks, scans while Claude Code is working, turns yellow with a "!" when Claude needs your OK, and hops when a job finishes (poke it three times quickly and it gets dizzy). The **Claude** tab lists your Claude Code sessions (desktop app, terminals, IDEs) and lets you **Allow**, **Always** allow, **Deny** or answer **In Claude** when Claude asks for permission; requests also pop out of the notch. If you don't answer within 45 seconds, Claude asks in its own window as usual. The right side is a plain chat with Claude, using your Claude subscription through the `claude` command; it has no tools and can't see or change files. Watching sessions needs **Connect Claude Code** (in the tab or Settings → Claude Code), which adds DeskShell's hooks to `%USERPROFILE%\.claude\settings.json` after backing it up; the same button disconnects. Inspired by [coucou](https://github.com/Louis-CFM/coucou); the pet is our own design.

**Sage in the notch** (optional): if Sage (PCAssistant, the author's own voice assistant) is installed and switched on in Settings, the **Sage** tab talks to it over the same private pipe its own window uses (your Windows account only, plus Sage's access token). It shows Sage as an orb that changes colour with what it's doing, has a mic button, switches for the wake word, spoken replies and starting Sage's window hidden, and lets you allow or deny what Sage asks for. The chat on the right goes into your latest Sage conversation (New chat starts one called "Notch"); things you say out loud show up there too. With the notch closed, Sage pops out of it when it hears its name, with what you said and then its answer as it comes in, and with anything it needs your OK for. **Open Sage's window** brings up Sage's full app. Sage keeps running as its own app; DeskShell just reconnects whenever it's there. Settings → General switches the connection and the tab off.

### Spotify details

Open **Home → Music** in the notch. When Spotify desktop is the current Windows player, the optional [DeskShell extension](spicetify/deskshell.js) adds the artists, album, elapsed and total time, playback source and next track when available. The Home card, classic island and Now playing tile also show the album. Artwork and the previous, play/pause and next buttons still use Windows.

- Click the heart to add a track to Liked Songs or remove it. Shuffle switches on and off. Repeat cycles through off, all and one.
- Click the timeline to jump or drag to preview a time. Releasing the mouse seeks once. A track change cancels the drag.
- Choose **Search** in the Queue header and type a song or artist. After a short pause or when you press Enter, Spotify returns matching tracks. Select **+** beside a result to add it to the queue. A check mark confirms Spotify accepted the request. Use the back arrow or Escape to return to the queue. Searches go to Spotify through the paired desktop client.
- Scroll **Queue** beside the player to see up to 100 upcoming entries supplied by Spotify. Click a row to jump directly to it in Spotify's existing queue. If the entry has moved, the list refreshes so you can choose again. Rows Spotify can't select individually are dimmed.
- Drag a song up or down to reorder the queue. Hold near the top or bottom of the list to scroll, or release outside the list to cancel. Click **×** to remove just that entry from the queue. This leaves the song in your playlists and Liked Songs. If Spotify can't distinguish duplicate entries, their edit controls are disabled.
- Spotify reports the active modes. The heart only appears for Spotify songs. Other media players keep their usual controls.

With [Spicetify](https://spicetify.app/docs/customization/extensions) already working, launch DeskShell. It checks for Spicetify at startup and every two minutes while waiting for it. DeskShell pairs, enables and applies its bundled extension automatically. If Spotify was already running during installation or an update, restart Spotify once to load the new code.

**Settings → General** shows setup status and a **Check now** button. Turn off automatic installation there to manage the extension yourself. This leaves your current copy in place. When sharing DeskShell, send the complete release ZIP with its unpaired `spicetify` folder.

For manual setup, run the following from the DeskShell folder. This restarts Spotify unless you add `-NoRestart`.

```powershell
.\spicetify\Install.ps1
```

The installer pairs the extension with DeskShell using a key in `%APPDATA%\DeskShell\spicetify.key`. Keep that file and the installed copy of the extension private. Copying the unpaired source file manually gives you metadata only. Playback details stay in memory and commands use a local WebSocket at `127.0.0.1:47391`. Check `%LOCALAPPDATA%\DeskShell\deskshell.log` for `Spicetify controls ready` and `Spicetify details matched`.

To disable the extension, turn off automatic installation in DeskShell and save, then run `spicetify config extensions deskshell.js-` followed by `spicetify apply`. If Spicetify is outside your PATH, use `& "$env:LOCALAPPDATA\spicetify\spicetify.exe"` in place of `spicetify`.

### Classic island

**Island, classic pill** (top of the main monitor): a black pill, like Apple's Dynamic Island, that never grows past its size. **‹ ›** or the mouse wheel flip between four pages:

- **Notifications**: the latest one and how many there are, including unread Discord DMs and direct mentions (from the AIChat Vencord plugin). Click a Discord message to open it in Discord, anything else for Windows' notification centre
- **Music**: what's playing, with previous / play-pause / next
- **Open windows**: their icons; click to switch, click again to minimise, right-click to pin, minimise or close
- **Programs**: your pinned apps, files and folders; drag files onto the island to pin them
- **Voice call** appears when you join a Discord call. Use **Mute** and **Deafen** on your own card, or mute individual participants for yourself. Undeafen before changing your microphone. Friend badges come from Discord, and participant status distinguishes local and server mutes. Click the classic island's call page for the same actions. The AIChat desktop plugin verifies DeskShell over the local connection on port 47390. Older plugins keep the read-only view.

**Double-click the island** and it grows into the shell (and shrinks back into it when the shell closes). It hides while a fullscreen or borderless window (a game, a video) fills its monitor, and maximised windows sit below it. Settings → Bars and layout can put one on every monitor or stop reserving the space. Its size, look, pages, peek mode, notification moments and the shell's animation are designed in Island Workshop (`design/island-workshop.html`, open it in a browser): press *Copy settings* there, then *Paste from Island Workshop* in DeskShell's settings (or run `DeskShell.exe --apply-island <file.json>`).

**Settings → Dock** turns on the bottom dock. Change its height, hide window titles and reorder pins. Under **Dock visibility**, choose **Keep visible**, **Auto-hide when maximised** or **Always auto-hide**. Move the pointer to the bottom edge to fade the dock in. **Reveal area** can limit this to the left, centre or right third of each monitor. The dock stays visible while you use its menus and fades out when you leave. Fullscreen games keep the dock hidden. Place system controls beside the apps or in a separate pill on the right. Drag buttons into order or hide ones you don’t use. The tray arrow opens background apps when DeskShell manages the tray. Right-click a tray icon for its own menu. Click the speaker for a volume slider, scroll over it to adjust volume or right-click to mute. Right-click the dock’s shell button to reopen these settings.

**Light and dark mode** switches Windows from the sun or moon beside **Edit bar** in the expanded notch or on the dock. Right-click it for **Settings → Dock**. If your dock has a custom layout, add **Light and dark mode** under **Button order**. Enable **Match DeskShell to Windows mode** to keep your Appearance colours in their matching mode and use Light or Black in the other.

**Sync Wallpaper Engine** is off by default. Choose a light and dark wallpaper by title or Workshop ID for each connected display, or select **Leave unchanged** for either mode. The picker shows local thumbnails. Hover over a wallpaper in the list for a larger preview. The list updates when screens are connected or removed. DeskShell remembers disconnected screens by their Windows monitor IDs. You can also save two layouts in Wallpaper Engine’s Displays menu and enter their names under **Display profiles**. Save your settings and keep Wallpaper Engine running. DeskShell sends a [Wallpaper Engine command](https://help.wallpaperengine.io/en/functionality/cli.html) when you switch modes from the shell, dock or Dark mode tile.

**App drawer** (tap the Windows key, the all-apps button on the island, *All apps* in the shell, or `Alt+Shift+Space`): DeskShell's Start menu. Search, pinned, recent and every app A-Z, plus Files, Search files, Terminal, Downloads, Documents, Settings and a Power menu. Works by keyboard alone: type to search, arrows to move, Enter to open, Ctrl+Shift+Enter to run as administrator, Esc to close. **Tools** (a button in the drawer and the shell, or right-click the island's all-apps button) has Terminal, Command Prompt and PowerShell, each also as administrator, plus Task Manager, Services, Device Manager, Disk Management, Event Viewer, Network Connections, Registry Editor and Run. Windows-key shortcuts still work, and during games the key goes back to Windows. Settings > General turns the Windows-key part off.

**Task Manager** (optional; `Ctrl+Shift+Esc`, or Task Manager in Tools): DeskShell's own, in the island's style. Processes are grouped by app into Apps, Background processes and Windows processes, with CPU, memory, I/O and GPU per app (click a column to sort, the arrow or a double-click to see each process). Delete or *End task* ends the selection; Windows' own processes ask for a second click, and ones running as administrator go through Windows' permission prompt. *Performance* graphs CPU, memory, disk, network and GPU over the last 60 samples, and *Startup apps* turns programs that start with Windows on and off. It only measures while it's open. Settings > General switches back to Windows' Task Manager, which is also used during fullscreen games and if DeskShell stops responding; Ctrl+Alt+Del's Task Manager is always Windows'.

**File explorer** (optional; `Win+E`, File Explorer in Tools, or Files, Downloads and Documents in the drawer): DeskShell's own, in the island's style, with tabs, a sidebar of pinned folders and drives, and Home (pinned folders, drives with free space, recent files). Folders show as a details list or as thumbnail tiles (pictures and videos open as tiles), and the address bar, back/forward/up, filtering as you type, and Enter to search all subfolders work as you'd expect. Copy, move and delete use Windows' own progress window, Recycle Bin and conflict questions; drag files in and out, cut/copy/paste with other apps, F2 to rename, Ctrl+T/W for tabs. Right-click gives a short menu, and *Show more options* (or Shift+right-click) Windows' full menu with everything apps add to it. It runs in its own background process (`DeskShell.exe --files`), so a crashing shell extension can't take the island down and windows open instantly. In **Settings → Explorer**, adjust row height and tile size or hide the sidebar, command bar and status bar. Saving applies changes to open DeskShell file windows. The same page switches Win+E back to Windows' File Explorer, and can also make Windows open every folder (desktop, other apps) in DeskShell's; turning that off puts back whatever opened folders before.

**Search files** (optional; `Alt+F`, the search button in the app drawer, Alt+Enter in the drawer or the explorer's search box, or `Ctrl+Shift+F` in the explorer): every file and folder on every fixed NTFS drive, like voidtools' Everything. Type part of a name and matches appear as you type, sorted by name, usually within a few dozen milliseconds even across millions of files. Words must all appear in the name, in any order; `"two words"` is a phrase, `!word` leaves out, `jpg|png` is either, `*.log` or `report??.docx` are wildcards against the whole name, `ext:jpg;png` filters by extension, `file:` / `folder:` (or the chips) show only one kind, and anything with a `\` is matched against the whole path (`projects\ readme`). Click a column to sort by name, folder, size or date (size, date and folder sorts are offered up to 250,000 results). Enter opens, Ctrl+Enter shows it in its folder in DeskShell's explorer, Space is Quick Look, Ctrl+Shift+C copies the path, Delete recycles; right-click gives the explorer's menu (Windows' own, with Open with, Send to, 7-Zip…), and results drag out to anything that takes files. It closes when you click elsewhere and opens again on the screen the mouse is on, with your last search. The Recycle Bin's contents are left out.

The explorer builds its search index without administrator rights. It reads the NTFS Master File Table when Windows allows it and walks the remaining drives in the background. Each drive gets a snapshot in `%LOCALAPPDATA%\DeskShell\search`. After 90 seconds without an open search, DeskShell releases the in-memory index even if folder windows are open. A build in progress finishes first. The next search loads the snapshots and catches up with each drive’s change journal. Results can appear in stages while the drives load. Drives without a journal are scanned again. Turning off Search files in Settings → General deletes the snapshots.

**Terminal** (optional; Terminal, PowerShell or Command Prompt in Tools, the terminal button in the app drawer, or *Open in Terminal* in the explorer and Search files): DeskShell's own terminal, in the explorer's style. It runs the real shells through Windows' pseudo console (ConPTY, as Windows Terminal does), so everything works as it does there: colours, prompts and PSReadLine, vim, ssh, progress bars and full-screen apps. Profiles: **PowerShell** (7 if it's installed, otherwise Windows PowerShell 5.1), **Windows PowerShell**, **Command Prompt**, **Git Bash** if installed, and every **WSL** distro on the PC; the arrow next to **+** opens any of them, starts PowerShell or Command Prompt **as administrator** (in a separate window, after Windows' permission prompt) and sets which one new tabs use.

- **Tabs**: `Ctrl+T` new tab (in the folder the current shell is in, when the shell says), `Ctrl+W` close, `Ctrl+Tab` / `Ctrl+Shift+Tab` next and previous, `Ctrl+Alt+1`…`9` a tab by number, middle-click a tab to close it, `Ctrl+Shift+N` (or Shift-click **+**) a new window. Typing `exit` closes the tab; a shell that ends with an error stays on screen, and Enter starts it again.
- **Copy and paste**: drag to select (double-click a word, triple-click a line, Shift-click to extend); `Ctrl+C` copies when something is selected and otherwise interrupts as usual; `Ctrl+V` or right-click pastes (right-click copies instead when something is selected). Multi-line pastes arrive as typed lines, or as one bracketed paste when the shell asks for it.
- **Find** (`Ctrl+F`): highlights every match in the scrollback, Enter and Shift+Enter go to the previous and next. **Zoom**: `Ctrl+plus` / `Ctrl+minus` / `Ctrl+0`, or `Ctrl`+wheel. **Scroll**: the wheel, the scrollbar, `Shift+PgUp` / `Shift+PgDn`, `Ctrl+Shift+Home` / `End`; typing jumps back to the bottom. 9,000 lines of scrollback.
- In full-screen apps (vim, less, htop) and in WSL and Git Bash, `Ctrl+T`, `Ctrl+W` and `Ctrl+F` belong to the app; `Ctrl+Shift+T`, `Ctrl+Shift+W` and `Ctrl+Shift+F` always do the above. Apps that use the mouse get it (hold Shift to select text instead).

How it works: the terminal runs in its own DeskShell process (`DeskShell.exe --terminal [--profile pwsh|powershell|cmd|gitbash|wsl:Name] [folder]`), so a stuck shell or a flood of output can't touch the island; it holds every terminal window and quits with the last one. Its VT parser and screen are DeskShell's own (256 and true colour, bold, italic and underline, the alternate screen, scroll regions, line drawing, mouse reporting, window titles), and the scrollback re-flows when the window is resized: wrapped lines are joined and wrapped again at the new width. Text is drawn a row at a time as glyph runs in Cascadia Mono (Consolas if it's missing), redrawing only rows that changed, with box-drawing and powerline shapes drawn to fill their cells so borders join up; characters the font lacks come from Windows' font fallback. Shells start with a fresh copy of your environment, so a PATH changed since DeskShell started is seen. The size, zoom and default shell are kept in `%APPDATA%\DeskShell\terminal.json`. Updating DeskShell leaves open terminals running.

**Shell** (double-click the island, or `Alt+Space`): type to search and launch any app. Tiles below, all movable and resizable with **Customise**:

| Tile | Notes |
|---|---|
| Pinned apps | Right-click a search result → Pin |
| Wi-Fi / network, Bluetooth | Click toggles, right-click opens Windows settings |
| Do not disturb | Windows' own Do Not Disturb (the same switch as in Settings → Notifications) |
| Dark mode | Switches Windows light/dark |
| Volume, Sound output | Output switches the default device for everything |
| Mixer | One row per output: Voicemeeter's VAIO, AUX and VAIO3 (their Voicemeeter faders) and any other device apps play through (its Windows volume). Right-click an output to show its apps, each with its own volume. Below: Voicemeeter's A/B outputs |
| Brightness | Laptop screens, and external monitors that support DDC/CI |
| Now playing | Whatever Windows sees playing (Spotify, browsers…) |
| CPU / memory / GPU | Updates every second while the shell is open |
| Weather | Set your city in settings (Open-Meteo) |
| Calendar, Screenshot, Window layout | |
| Clipboard history | 30 recent entries and up to 12 saved pins. Marked private copies are skipped. |
| Notifications | Read-only copy of Windows' recent notifications |
| Background apps | Your tray icons |

Open **Power** in either drawer for Lock, Sleep, Restart and Shut down. Confirm Restart or Shut down with a second click within three seconds. Closing the menu cancels confirmation.

**Open windows** sit either side of the shell: Monitor 1's windows in a panel on its left, Monitor 2's on its right (underneath the shell on narrow screens). Windows are grouped by app, each as a preview card with its full title. The window you were using is outlined. Click to switch, hover for ×, middle-click to close, right-click for Pin to dock / Minimise / Close.

**Games**
- The *Games* tile lists every installed game with box art where the launcher has it: Steam (all libraries), Epic, the Xbox app / Game Pass, and games registered by Battle.net, Ubisoft, EA, Riot and Rockstar. Click to play; games also show up in shell search.
- **Game mode**: while something runs fullscreen, DeskShell turns on Do Not Disturb (only if it wasn't already on, and switches it off again afterwards), closes the shell, pauses its background checks and frees memory. It ends 5 seconds after you leave the game. Both parts can be switched off in settings.

**Windows**
- **Alt+Tab**: DeskShell's own switcher with live previews, most recent first. Windows' own Alt+Tab is used while a fullscreen game runs.
- **Show all windows** (`Ctrl+Alt+Up`, or the button in the shell): every window side by side. Click to switch, middle-click or × to close.
- **Snap zones**: hold **Shift** while dragging a window, drop it on a zone. Each monitor has its own layout (pick in settings or with the Window layout tile). Gaps are adjustable.
- **App rules**: e.g. "Discord always opens on monitor 2, zone 1".
- **Reopen apps where they were**: window positions are remembered across restarts.
- **Active window border**: coloured border on the focused window (Windows 11).

## Settings

The gear in the shell opens the settings window. Under **Bars and layout**, drag notch tabs or classic island pages into order, or select an item and use the arrows. You can also show or hide tabs and pages. Home stays first in the notch, and pins under **Dock** share their order with the island’s Programs page. Everything is also in `%APPDATA%\DeskShell\settings.json`. Window positions are kept in `window-positions.json` next to it. Log: `%LOCALAPPDATA%\DeskShell\deskshell.log`.

For bug hunting, create an empty file named `debug` in `%LOCALAPPDATA%\DeskShell` and restart DeskShell: ManagedShell's detailed log then goes to `managedshell.log` there. Delete the file when done (that log grows quickly).

"Start DeskShell when I sign in" is off until you turn it on.

**Recovery:** if Explorer restarts, a monitor is plugged in or changes resolution, or the PC wakes from sleep, DeskShell rebuilds its docks, hides the taskbar again and asks tray apps to re-add their icons.

## Known limits

- Windows' notifications can't be dismissed from DeskShell (Windows doesn't allow it): the Notifications tab's *Clear* and *Hide* only take them off its own list, and the shell tile's button opens Windows' notification centre.
- Clipboard history keeps text only, not images.
- The terminal draws emoji in one colour (WPF has no colour fonts) and has no split panes. Keys go to the shell as plain VT, as in most terminals, so a few chords Windows Terminal passes through (Ctrl+Space, Shift+Enter, Ctrl+Enter) reach PSReadLine as their plain keys.
- Search files only sees folders your Windows account can open on the system drive (other users' profiles and a few system folders are skipped), and indexes fixed NTFS drives only (not USB sticks, network drives or FAT/exFAT).

## Built with

C# / .NET 10 / WPF and [ManagedShell](https://github.com/cairoshell/ManagedShell) (window tracking, tray icons, hiding the Windows taskbar).

Use `dotnet run --project tests/DeskShell.Smoke -c Release -- --glow` to check the animated edge. The probe compares rendered pixels, checks pause behaviour and reports WPF callback timings and CPU samples. Callback timings describe the app’s rendering loop and can differ from frames presented by the display.

Run the Windows smoke suite with `dotnet run --project tests/DeskShell.Smoke -c Release`. It exercises update integrity, a simulated Explorer taskbar replacement, mixed-DPI work-area calculations, fullscreen coverage, and the Settings controls. The suite leaves the running desktop shell alone.

## License

[MIT](LICENSE). ManagedShell, which DeskShell builds on, is under its own license (Apache 2.0).
