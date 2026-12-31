# Changelog

What changed in each DeckHost release, written for the people who use it. The newest release is at
the top. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions
follow [Semantic Versioning](https://semver.org/).

Add a line under **Unreleased** in the same pull request as the change, in the group that fits
(Added, Changed, Deprecated, Removed, Fixed, Security). The release takes its notes from here; see
[Releasing](https://github.com/vman26/DeckHost/blob/develop/docs/maintainers/releasing.md#release-notes).

## [Unreleased]

### Added

- **Plugins that need Node.js just run.** Many Stream Deck and StreamDock plugins are written for Node.js, which you had to install yourself. DeckHost now uses yours when it is version 20 or newer, and
  otherwise downloads it from nodejs.org the first time a plugin needs it. Only DeckHost uses that copy, and it stays up to date by itself. The plugin's keys show dots until it is ready, and its page on the Plugins page shows how far the download is.
  A plugin that keeps stopping because it was made for an older version, such as Node.js 20, offers to try just that one.
- **Ajazz decks work without a plugin** (preview): the AKP153, AKP05 and AKP03, and the same decks from Soomfon, Mars Gaming, VSDinside, Redragon and other brands. Keys, small displays, touch strip,
  knobs, knob lights and brightness are written from the published protocol and not tried on a real deck yet, so please [report](https://github.com/vman26/DeckHost/issues/new?template=device-report.yml) how yours does.
  If you use an OpenAction plugin for the deck, turn it off first. On Linux, install the device rule again. See [Devices](https://vman26.github.io/DeckHost/devices/#ajazz-and-rebranded-decks-preview).
- **Import your layouts from the StreamDock app** (MiraBox, Ajazz): **+ → Import a profile…** lists the profiles the app has on this computer, or takes a `.streamDockProfile` file. You see every page on your device first, with what needs a look, and nothing changes until you import it.
- **Find a key you set up**: the search (**Ctrl+K**, ⌘K on macOS) now also looks through the keys and knobs of every profile, page and folder, on all your devices.
  Type a key's text, its action, or what is in its settings, such as a program, a website or a hotkey. **Enter** goes to the key and opens its Setup.
- **The welcome guide puts your own programs on your keys**: its second step shows the programs you use most on this computer, with the first ones ticked. One click gives each a key with its name and icon that starts it,
  and **Undo** takes them off again. **More → Show tips** opens the guide again if you have seen it.
- **Ready-made layouts for your apps**: Discord, Microsoft Teams, Zoom, Photoshop, Premiere Pro, DaVinci Resolve, PowerPoint, Visual Studio Code and web browsers are now
  under **Ready-made**, next to Media, Streaming and Work. Put one on the page you are on, or make a new profile that opens when the app is in front.
- **Share your own page or profile**: right-click it in the list on the left and choose **Share…**. DeckHost first shows what goes along, and leaves out passwords, texts to type,
  pictures and files of your computer. It is looked at on GitHub, and then everyone can find it.
- **Ready-made → More, made by other people** has the layouts that people shared. Before you add one, you see the plugins it uses and everything its keys start, open or send.
- **DeckHost recognizes USB devices that other people taught it.** Plug in a pedal, button box or pad that is in the shared list, press its keys to check, and it is a deck. **Share…** in the device creator puts yours in the list
  after it was looked at on GitHub, one entry per real device. See [Devices](https://vman26.github.io/DeckHost/devices/#devices-other-people-taught-deckhost).

### Fixed

- A new USB device with the same name as one you already have no longer replaces it.
- The search finds your profiles by name, not only their other pages and folders.

## [0.2.0] - 2026-12-31

### Added

- **A new main window.** Your deck is in the middle and grows with the window. On the right is one panel: **Setup** for the key you
  selected, with **What it does** and **How it looks**, next to **Actions** and **Ask**. Click a key and then an action to put it there, or drag it as before.
  A button at the top right keeps Setup and Actions open side by side.
- Your profiles are in a list on the left, with their pages and folders under them. Every level collapses, and right-click renames, copies,
  moves or deletes. Drag a key onto a page or folder in the list to move it there.
- A **knob and its touch screen** are set up next to each other: two buttons at the top of Setup go from one to the other, and a dashed line on the deck shows that they belong together. A screen shows the knob, or an action of its own with the knob in a strip along the edge if you like.
- **What a key does is one list**: **Press**, **Press twice** and **Hold**, each with one action or several steps, on every key and knob. Point between two steps to **set a delay**, and **Take turns** makes
  each press run the other of two sets. This takes the place of the separate Multi Action, Multi Action Switch and Key Logic actions; the keys you have with them keep working and open in the same list.
- **Timer, Counter and Launch App let you choose what each step does**: start or pause, or reset; count, or back to zero; start the app, or close it. Each works under Press, Press twice and Hold, and
  the list shows both from the start. Launch App's setting **Hold the key to close it** is now a step under Hold, which closes the app that the key starts unless you choose another; keys that used it keep working.
- Drag an action and **hold it over a key that is in use**: Setup shows where it can go (Press, Then, Press twice, Hold), and you drop it on one.
- Hold a **key of the deck over another key** in the same way: they switch places, or the dragged one becomes a step there, or what pressing twice or holding does.
- **Search for anything** with **Ctrl+K** (⌘K on macOS) or the box at the top: actions for the key you selected, your profiles, pages and folders, and DeckHost's own pages.
  Enter puts an action on the key. When nothing fits, the same words go to the plugin store or to Ask DeckHost. An empty key also shows the actions most people use.
- **Automations** in the list on the left shows every workflow of every device: what it does, what starts it and when it last ran. A switch turns one off
  without losing it, a click opens it, and **+ New** makes one. The values (variables) they use are on the same page.
- **The Plugins page is easier to read**: your plugins are cards with a switch and one line that says how each is doing: how often you use it, that an update is ready,
  or that it stopped. **Open** (or a click on the card) shows everything about one plugin in a window over the list, which stays where it was: its actions, README, version and how it runs.
  **Discover** finds new plugins with the same search box, and the list on the left says when there are updates.
- **One Settings page** for everything: a page for each device with its brightness, lights and firmware, and DeckHost's own sections. **Search settings** finds
  the page by any word on it. Device settings apply by themselves; there is no Save button any more.
- **Ready-made** setups are on top of the actions, not only in the welcome guide: pick Media, Streaming or Work, see what goes on your device, and put it on the empty keys
  of the page in one go. Keys that have an action keep it, and a full page gets a new page. **Undo** takes it off again.
- **A new welcome guide** on the first start: six short cards over the real window instead of a page of their own: your device, something useful on it, actions, a key's Setup, Ask DeckHost if you want it, and a few settings. Each lights up what it is about,
  you use the real thing, and what you do there stays. **More → Show tips** brings it back; the separate tips that followed the tour are part of it now.
- **The workflow editor has a guide of its own**: five short cards on the real canvas the first time you open it, and later under **⋯ → Show the guide**.
- The bar for **swiping** says what a swipe does. **Try** in Setup runs a control right away.
- Click a **profile** in the list and its name, background, apps, copying and exporting are in Setup. **+** adds a profile or imports one.
- Click a **page or folder** and its name and background are in Setup too. Each can now have a background, and a look for its sound app keys, of its own.
- An **empty page** has buttons for Media, Streaming and Work, to fill it in one click.
- **Right-click the undo or redo arrow** for a list of what you did, and go back several steps at once.
- Pages can have a **name**. They are in the list on the left, where **New page** adds one: type its name right away, or drop a key on New page to make a page for it.
- **The device looks like the real thing**: a body with depth, black glass around the screens, and knobs with a glowing light ring and a mark that turns along. This goes for every model, also in the
  desktop deck and the device simulator. A white line around a key shows that it is selected.
- Deleting a profile, page or folder, and replacing or clearing a key, offers **Undo** right away. Undo brings a deleted profile back with everything on it.
- **A new look**, dark and light: calm grays, blue only for what is selected, larger text, and the same cards, buttons and fields on every page.
- **Colored tile** as a background works for Show Variable, Counter, Timer, Clock, App Volume and the system readouts too. It is only offered where it can be shown.
- **Show Variable** also shows DeckHost's own values: CPU, memory, the app in front and its window title.
- A plugin's settings page says whose it is while it loads, and offers your browser when it takes long.
- Every search box has a ✕ that clears it.
- **No system bar above the window any more**: DeckHost's own header moves the window and has minimize, maximize and close, in the same look, on Windows, macOS and Linux.
  **Settings → Look and language → Use the system's title bar** brings the system's bar back.
- **Going back is the same everywhere**: Esc, the mouse's back button, ✕ or a click beside a window closes what is on top, and leaves a folder on the deck.
- The list of profiles **follows you**: the levels above the page or folder you are on open by themselves, and close again when you leave. Settings → Editing turns this off.
- DeckHost remembers the window's size and place, the width of the panel and what you collapsed in the list.
- Work on several controls at once: select them with Ctrl+click, Shift+click, a rectangle or Ctrl+A, then drag, cut, copy, paste or delete them together,
  or give them the same text style, background and picture fit in one go. Copy one control and select several to paste it on all of them. Each is one undo step.
- DeckHost now speaks Dutch, German and French besides English. It follows your system's language; choose another under
  Settings → Look and language → **Language**.
- Anyone can add a language or improve one without building DeckHost: a language is one file you edit and try in your own
  DeckHost. See [Translate DeckHost](https://vman26.github.io/DeckHost/translating/).
- **App Volume** (Media Controls): the volume of one app, on a knob or a key. Windows and Linux. First choose which app:
  - **Any app with sound**: the key fills itself, so put it on several. Each shows an open app with its icon and volume. The **Master volume** comes first,
    and the sounds Windows makes itself are called **Alert sounds**. Tap an app to pick it, and the keys next to it become volume down, mute and up;
    hold a key to hide its app. With more apps than keys, the last key shows the next ones. This is what a new key does.
  - **One app**, **the app in front** or **the app you picked last**: a press mutes it, turns it up or down, or sets a level. A key for one app can also show the volume keys next to it.
  - On a knob, turn to change the volume and press to mute.
  - Settings → **Sound apps** has what a key shows (the app's icon, its name, a volume bar, a border that fills with the volume, and the percentage, in any
    combination) and the hidden apps. A profile can have a look of its own (click the profile in the list, then Keys with sound apps).
  - Release candidate 1 had a second action for this, **Sound App**. Its keys keep working and are App Volume now.
- Importing a Stream Deck profile shows a preview first: each page and folder on your device, and a list of the keys that
  aren't ready yet with the reason. Nothing is added until you click **Import**.
- Steps of a Multi Action that run a Stream Deck plugin have a **Plugin settings…** button, so you can set up each step's plugin
  in DeckHost. The same action twice in a Multi Action has its own settings each time.
- **Install all** on the list of plugins an imported profile is missing. The list now says which ones DeckHost can install and which
  it can't, with the reason: paid, made for another system, not in the store, or the store couldn't be read.
- Hotkeys can use the punctuation keys: semicolon, slash, backquote, quote, backslash and the square brackets.
- Your device can dim and then turn off when you don't use it: Settings → Sleep and lock → **When you don't use the device**, each from
  1 minute to 1 hour (both off by default). A dimmed device works as usual; on one that is off, the first press only wakes it.
- **When the PC locks**: the lock background has its own brightness.
- Stream Deck dial actions show their full Stream Deck + layout on the touch zone above the knob: icons, pictures, one or two bars,
  gradients and layouts the plugin made itself, instead of only a title, a value and a bar. When the zone has its own action, the
  knob's line below it now has the icon and the bar too.
- **AI Sessions**, a new plugin: see on your keys what Claude Code, Codex, GitHub Copilot CLI, Cursor and Google Antigravity are doing,
  and allow or deny what Claude Code and Codex ask for. See [AI sessions](https://vman26.github.io/DeckHost/ai-sessions/).
- **Workflows start on more things:** a hotkey on your keyboard, a webhook from another program, or a device being plugged in or
  unplugged. They work whichever profile is shown, or only while their own is. Hotkeys work on Windows, macOS and Linux with X11.
- **Local API:** scripts and other apps on your computer can press keys, switch profiles, set variables and, if you allow it, change
  what keys do. It is off until you turn it on in Settings → **Local API and AI**. There you add each app, choose what it may do,
  see when it last used DeckHost, and remove it again; every app has its own key. **See what the API can do** there opens a page with
  every request, where you pick a device, page and key by name and try them.
- **AI control:** connect ChatGPT's Codex, Claude, GitHub Copilot, Cursor or another assistant that supports MCP and ask it to set up a page, build a workflow or explain what
  a key does. The settings page has the text to paste. It can only change keys if you allow that app to, and Ctrl+Z takes changes back.
  It can say what a key would do without running it, change one step of a workflow, move or swap keys, tidy up profiles, pages and variables,
  and make or restore a backup.
- **Counter:** keep the count in a variable, so other keys and workflows can read and set it.
- **Ask DeckHost:** open **Ask** on the right and say what you want on your keys, pages and workflows. You see each change
  as it is made and can take all of them back with one click. It asks you first before it presses a key or adds something that runs a program.
  You choose which AI answers: Claude, DeepSeek, Gemini, Grok, Mistral, OpenAI, OpenRouter or another service with your own
  API key, or a model on your computer (Ollama, LM Studio). With a ChatGPT, Claude, GitHub Copilot or Google AI plan,
  DeckHost connects that company's own app, shows the steps that are left and says when it works, so you can ask there.

### Changed

- Dropping an action on a Multi Action's key now replaces what the key did, like on every other key, with **Undo**. Hold it over the key to add it as a step instead.
- Installing a Stream Deck plugin that the Elgato Marketplace locked with copy protection (DRM) now says so, and points you to the
  author's own download, instead of only saying that its manifest can't be read.
- A Stream Deck profile import keeps more of what you set up: the key combinations of hotkeys, the settings of plugins' keys
  (also of plugins you install later), the steps and waits of Multi Actions (each step with its own plugin settings), the page of Go to Page keys,
  and the arguments of programs. A step whose plugin isn't installed is kept and skipped until you install the plugin or remove the step.
- While the PC is locked and the device is turned off, the screen's backlight goes off too, not only the picture.
- DeckHost notices that you lock the PC, wake it up or switch to another app from the system's own events instead of checking
  every second or half second: it reacts sooner and does less while you don't use it.
- Workflows on a timer start on time instead of up to a second late.

### Fixed

- Another language shows as soon as you choose it. DeckHost no longer restarts for it: your deck and plugins keep running,
  and what you did can still be undone.
- Windows: a window that a Stream Deck plugin's settings page opens, for example to sign in, opens as a window that can report back to the page instead of a tab in your browser.
- The workflow editor shows the whole workflow when it opens, and its buttons fit on one row; exporting, importing and going back to the start are under **⋯**.
- The notice about safe mode no longer covers the top of the window.
- Plugin documentation is readable in the light theme.
- After the PC wakes from sleep, every device gets its keys, background and lights again, also when its USB connection only comes
  back a moment later. Keys could stay blank or show an old picture.
- An Elgato Stream Deck or USB device that briefly lost its connection works again by itself instead of only after plugging it in again.
- Undo after removing a Folder key brings its folder back with everything in it; before, the key came back without its folder.
- Linux: `install.sh` no longer says that giflib is missing for device support. DeckHost doesn't need it.

## [0.1.1] - 2026-12-29

### Added

- When you lock the PC, your device turns off: the keys and lights go dark and pressing them does nothing until you sign in again.
  Settings → Sleep and lock → **When the PC locks** can show a background of your own instead (a color, picture, GIF or layers), or keep the device on.
- **Restart plugin**: when a plugin keeps crashing and DeckHost stops restarting it, its keys are dimmed with a red mark.
  Select one and click **Restart plugin** to try again; the Plugins page has the button too.

### Changed

- After DeckHost starts, the keys of Stream Deck plugins show their last picture, dimmed with the loading dots, until the plugin
  sends a new one, instead of the action's standard icon.
- Keys of DeckHost plugins such as OBS show the loading dots too when their first picture takes a moment, or while the plugin restarts.
- Web Request shows "Running…" on its key while it waits for the answer.
- Stream Deck plugins are told when the PC wakes up from sleep, so those that support it reconnect by themselves.

### Fixed

- The action list's checkbox to show only fitting actions works for plugin actions again: it hides those made for another kind
  of control, such as dial actions while a key is selected. It is now called **Only actions made for the selected control**;
  turn it off to put any action anywhere.
- A Stream Deck plugin now gets a key press only after the keys that were still loading have appeared.
  In Audio Mixer, an app you picked while a folder was still loading no longer disappears again a moment later.
- Stream Deck plugins whose package was zipped with Windows-style paths can now be installed on Linux and macOS.
- Going in and out of a folder quickly no longer makes a Stream Deck plugin load the folder's keys again afterwards,
  with your next press waiting behind it. A plugin that is still busy with one key gets the next only after it answers.
- Keys of a Stream Deck plugin that is still setting them up are dimmed with three dots, and a press that waits for them turns
  the dots blue, so a folder of Audio Mixer keys no longer looks ready before it is.
- Switching profiles, pages or folders and coming back no longer loads the keys of Stream Deck plugins again: they stay ready,
  so Discord, Home Assistant and Audio Mixer keys work at once.
- Stream Deck plugins load the keys of your other profiles, pages and folders in the background, so they're ready when you
  open them. The loading dots only show when a key's first load takes longer than half a second.
- The first time a folder of Audio Mixer keys opens, its keys no longer stay empty, and picking an app no longer makes the volume
  keys disappear: DeckHost sent all keys at once while the plugin was still starting.

## [0.1.0] - 2026-12-22

The first release.

### Added

- Hold a dragged control or action on a page button, a Folder key, the folder's Back key or button, or **+** for 3 seconds:
  a border fills around it, then the page or folder opens (or a new page is added) so you can drop it on the key you want.
  Settings → Editing → **Hold to open while dragging** sets the wait (half a second to 10 seconds).
- A cut control stays where it is, faded, until you paste it; Esc cancels the cut, and undo takes back the whole move in one step.

- New built-in actions: **Play Sound** and **Stop All Sounds** (a soundboard), **Microphone Mute** (toggle, mute, unmute or
  push to talk, and the key shows whether the microphone is muted), **Timer** (a countdown or a stopwatch: press to start or
  pause, hold to reset, a sound at zero), **Run Command** (a program with arguments, its result on the key and its output in a
  variable) and **Web Request** (GET/POST/PUT/PATCH/DELETE for webhooks and local APIs).
- **Hotkey** has presets (copy, paste, screenshot, new tab, …) with the right keys on Windows, macOS and Linux.
- **Launch App** shows a green dot while the app runs, and can close it when you hold the key.
- Profiles can switch by window title and by app patterns: `chrome | *YouTube*`, `* | *Zoom Meeting*`, `steam_app_*`.
- **Desktop deck** (☰ and the tray): a small window, on top of the others if you like, with a deck you click.
- The Web Deck shows a **QR code** for phones, with the pairing code in it.
- DeckHost lets go of Stream Decks and USB devices you removed on the Devices page, so Elgato's app or Bitfocus Companion can use
  them while DeckHost runs.
- Stream Deck Neo: the info screen and the two touch points (with their lights) work. The Stream Deck Mini Discord edition and
  the Stream Deck Modules (6, 15, 32) are supported; a Stream Deck Studio is recognized (not driven yet).
- Keyboard and screen readers: Tab to the controls on the device and the actions in the list; Enter, Space, +/−, Delete and the
  arrow keys work on them, and screen readers read each control's name and action.
- A **Device report** issue form and a tested-hardware table in the docs.
- The welcome tour follows your devices live and says "Found your …" when one connects; it hides the N4 Pro entry nobody
  plugged in, explains a missing Linux device rule or another app holding the device (with the exact commands to copy), and
  offers **Open a deck on this screen**, **Use my phone** and **Try the simulator** when there is no device.
- Three starter layouts (Media, Streaming, Work) with a preview; the starter goes on your plugged-in deck. The tour also imports
  a Stream Deck profile and asks whether closing the window keeps DeckHost in the tray.
- After importing a Stream Deck profile, DeckHost lists the plugins it uses that you don't have, with **Install** from the store.
  Their keys keep the plugin's action and work by themselves once it's installed.
- A control whose plugin is missing or turned off is marked on the device; selecting it offers **Install** (from the store),
  **Turn it on** or **Remove**, and dropping another action replaces it.
- Three short tips over the window after the tour (☰ → Show tips), and a hint on an empty layout.
- The first time you close the window, DeckHost asks whether to keep running in the tray or quit.
- **What's new** opens once after DeckHost updated, with that version's notes.
- Plugin actions made for another device (a Stream Deck + dial, a Neo or StreamDock information display, a key) can go on
  any key, touch zone or knob, and their pictures fit the control: shown whole when the shape is very different (no more
  cut-off clocks on a touch zone). Customize → Display → **Picture fit** picks automatic, fill, whole or stretch, also for
  your own image. When an action was made for another kind of control, the action list marks it with ⚠ and Customize says
  what doesn't work there (a dial action on a key can't be turned). A wide plugin picture on a knob also shows in the knob's
  strip when its touch zone has an action of its own.
- Move controls between pages and into or out of folders: drag a control onto a page button, a Folder key, or the folder's
  Back key or Back button (Ctrl copies). Cut, copy and paste controls with Ctrl+X, Ctrl+C, Ctrl+V or the right-click menu,
  and remove one with Delete; a copy keeps all its settings, and a copied Folder key gets its own copy of the folder.

- Device support is now plugins like the others: MiraBox, Elgato Stream Deck, Web Deck, generic USB devices and the device simulator
  ship as bundled plugins in the Plugin Manager (you can turn each off there), and device plugins from other developers can be
  installed as packages (`"kind": "device"` in plugin.json).
- The store shows which systems each plugin is made for, filters on them (by default it hides plugins that can't run on
  your system), and greys out **Install** for one that can't run here. Systems DeckHost reads from a plugin's manifest when it's
  installed are remembered for the store and shown on the Installed tab, and the store can uninstall plugins too.
- The Devices page shows each device with what it is and can do, its firmware and **Settings…**, and asks before **Remove**;
  the Plugins page links to it instead of listing the devices too, and its sections fold up.
- Troubleshooting explains what the Discord plugin's messages mean and how to fix each, and that a Stream Deck
  plugin that goes online needs its own firewall permission.

- Updates install through a new installer (Velopack): **Install and restart** shows the download from 0 to 100 %,
  then DeckHost restarts into the new version, which is put in place as a whole, never file by file. Updates are
  small (only what changed), the AppImage and the Windows zip update themselves too, and DeckHost installed for all
  users asks for administrator rights when it updates. Windows now has a per-user installer (`-install.exe`) and an
  MSI for all users; a DeckHost from the older setup offers **Switch to the new installer** once.

- Backgrounds: gradients can have more than two colors (add, reorder, set where each starts) and there are radial
  gradients; the CPU glow preset is visible at ordinary load (full at 60 %) and the CPU value is read right away.

- A **Layout** button next to Back (and Ctrl+Home) closes every open page and returns to the device, instead of
  clicking Back page after page.
- **Variables** on the Automations page: DeckHost's own variables (CPU, memory, the app in front) and the ones your workflows set,
  with scope, type and live value; create, change and remove your own.
- Variable names are picked from a list (or typed) in workflow nodes, Show Variable and the background that follows a
  variable.

- USB device creator: controls snap to each other's edges, centers and even spacing while you drag (hold Alt to
  place freely), Ctrl or Shift and a click select several to line up or spread evenly, and **Arrange** keeps every
  key and knob on its own number. Right-click the device in the editor for **Add a USB device**.

- USB device creator: right-click the canvas (Add key, Add knob, Arrange, Select all) or a control (Learn push,
  Remove), and Shift and drag over the empty canvas selects what the rectangle touches.
- The action list dims the actions the selected control can't use (hover for why), and **Only actions that fit the
  selected control** hides them.

- A **Devices** page (☰): every device DeckHost knows, plugged in or not, with **Remove**; new devices can wait
  under **Found** (Add or Keep ignoring) instead of being added by themselves, and a removed device that is plugged
  in again is offered again.

- The list of variables publishes CPU and memory while it is open (they used to show nothing unless a background followed
  them), once a second and in percent, in step with the System Info action.
- When the built-in browser can't start, the plugin settings page tries again by itself (up to three times) before it says why and
  offers **Try the built-in browser again**; a view that is only torn down while it starts no longer turns the browser off; a "failed" mark left by an older DeckHost that was only a view torn down while starting is forgotten.

- Plugin store: open-source Elgato plugins can come from a checksummed copy kept in DeckHost's plugin
  repository instead of the community archive (the copying itself stays off for now).
- Linux: an AppImage next to the tar.gz, one file that runs without installing. DeckHost doesn't replace it
  by itself: the update screen offers the new file, and **Start with the system** starts the file you ran.
- Plugin updates: DeckHost checks the store for newer versions of your installed plugins, and you
  can update one, all, or let them update by themselves (Plugins page).
- DeckHost can install its own updates by itself when it closes (Settings → Updates).
- A documentation page for every plugin, with its links, actions and README: from the Plugins page
  or by right-clicking a control, an action or a plugin group.
- Install a plugin straight from a GitHub repository address (Store → Install from GitHub).
- Links from the store to the Elgato Marketplace, MiraBox Space and OpenAction.
- MiraBox StreamDock plugins run: their knob actions go on knobs, and older plugins that expect
  their start-up arguments by position get them.
- The Plugins page shows device plugins and action plugins apart, each plugin with its picture,
  and each device with its manufacturer, model, connection and what it can do.
- A Download page on the documentation site that always points at the newest release.
- For plugin authors: the plugin API as the `DeckHost.Contracts` NuGet package and a
  `dotnet new deckhost-plugin` template.
- Every StreamDock model in MiraBox's SDK, as a preview: N4, 293, 293s, M18, XL, M3, N3, N1,
  K1 Pro and Mini, with their keys, buttons, knobs, side switches and small displays. A model
  you've plugged in once stays in the device picker.
- **Forget this device** in Device settings removes an unplugged MiraBox or Stream Deck from the
  device picker (also the N4 Pro shown before anything is plugged in); its profiles are kept.
- A device simulator (a developer option in DeckHost settings, then ☰ → Device simulator): a window that acts like any device DeckHost supports,
  with its keys, knobs, touch strips, images, LED colors and vibration, so you can set up and try a
  device without having it.

- Devices from OpenAction device plugins (the Mirabox, Ajazz and other plugins made for OpenDeck):
  install the plugin like any other and the devices it finds appear in the device picker, with
  their keys and knobs, images, brightness and input.

- Workflow editor: drop a node onto a link to put it in between, right-click nodes and links for a
  menu, the actions are grouped by plugin, a Wait fills up while it waits, Repeat can run a number
  of times from a variable or while/until a variable has a value (with a pause between rounds), and
  a workflow can be named, exported to a `.deckhostworkflow` file and imported.

- Workflows can start by themselves: when the profile comes onto the device, when an app comes to
  the front, when a variable changes (optionally to a given value) and every so many seconds.
- Workflow action nodes have an **On error** output for when the action did not run, and can try
  again (up to 5 times, with a wait) before going on.
- Dropping a node into a link in the workflow editor moves the nodes after it to the right to
  make room.
- Workflow variables can belong to one profile or one control (**Shared by** on Set variable, If,
  Repeat and the variable trigger), not only to every workflow.
- Workflow expressions: **Calculate** in Set variable and an **An expression** check in If, with
  variables in brackets, text, number and time functions, and a **Store as** type (number, true /
  false or text) that refuses a value that doesn't fit.
- The Web Deck can be served over HTTPS (a certificate DeckHost makes for the computer, with its
  fingerprint shown in Device settings) and can be installed as an app where the browser allows
  it.
- Background layers (Profiles page): gradients across the whole layout, images and solid colors
  with an opacity, drawn over the profile's color and image, and layers that follow the CPU load,
  the memory load or a workflow's variable.
- A **Switch** workflow node: any number of cases, each with its own output, and Else; cases keep
  their links when you move or rename them.
- Shared workflows: save a named workflow once and run it from others with a **Call workflow**
  node; profile exports take the shared workflows they call along.
- Debugging workflows: breakpoints (F9), **Continue** and **Step** for a run that is held in front
  of a node.
- The workflow editor lists the variables that are set right now and can set one, to see why a
  workflow went the way it did.

### Changed

- **Turn into a workflow** is offered for every action that can be in a workflow, also Counter, Timer, Clock, System Info and
  Volume Knob. The workflow does what the action did (a Counter still counts presses and turns and resets when held) and the
  control keeps showing the action. In the workflow editor an action node can **Run the action as a long press** and be
  **shown on the control**.
- A Stream Deck plugin's log no longer starts empty when DeckHost restarts the plugin after a crash: the run
  before is kept as `<plugin id>.previous.log`, and each run starts with a line saying when it started.

- The download page explains how to install DeckHost in a folder of your choice: the MSI's window only asks
  "for me or for everyone", so the folder is given on the command line (`VELOPACK_INSTALLDIR=` for the MSI,
  `--installto` for the installer).

- The download page no longer says the Windows packages are signed: they aren't yet. The download page, Getting
  started and the release notes now explain what Windows and macOS (including macOS 15's **Open Anyway**) show the
  first time, and how to check a download. Troubleshooting has a new section for when an antivirus program blocks
  DeckHost: how to check the file, restore it, allow DeckHost's folders and report the false positive. Each release's
  notes link a VirusTotal report for every Windows download.

- Moving from the older Windows setup no longer starts a hidden PowerShell window to remove the old install (a
  pattern antivirus programs distrust): the new DeckHost removes it itself before it starts.

- DeckHost uses much less CPU while it waits: lights and live keys only wake it when something has to change
  (before, it woke up about 40 times a second all day), and the app is precompiled, so it starts faster and doesn't
  spend its first minutes compiling. Every pull request and release is now measured on Windows, Linux and macOS
  ([Performance](https://vman26.github.io/DeckHost/performance/)).

- Backgrounds: the default background has its own section in the Profile Manager, and a profile only shows its background
  settings after you tick **Use a background of its own**; backups moved to their own section too.

- Workflows: debugging only works while a workflow editor is open (a held run goes on when the last editor closes);
  deleting a node links what led into it to what it led to (and asks when it has several branches); Arrange keeps
  a Switch's branches in the order of its cases; a Call workflow node can create a new shared workflow; new workflows
  start over when triggered again while running, and runs in parallel each show their own wait.

- DeckHost is one public repository under GPL-3.0-or-later; issues, releases and source are in the
  same place.
- Devices describe themselves in more detail (identity, displays, capabilities, limits), the basis
  for supporting more hardware.

### Fixed

- Dragging a control into a full folder (or onto a page with no free key) no longer puts it on a knob or touch zone where
  it seemed to vanish: it stays where it was and a message says the folder is full. Controls only land on the same kind of control.
- N4 Pro touch zones now report a release after each tap, so **Released** triggers, Key Logic and workflow double presses
  and Stream Deck key actions (keyUp) work there. The touch screen itself only reports the end of a tap, so it has no long press.
- Releasing a Folder, Back or Page key no longer reaches the action that the new layout has under it. Stream Deck plugins
  such as Audio Mixer got a key release without a press there, so its Application Placeholder in a folder selected itself
  as soon as the folder opened.
- Stream Deck plugins that save their settings often no longer slow down: DeckHost skips saves that change nothing and
  writes the rest together shortly after. Audio Mixer saved every key's settings once for each key that appeared, so a folder
  full of its keys stayed blank or unresponsive for a while the first time it opened.
- When several keys of a Stream Deck plugin appear at once (opening a folder or page), DeckHost now hands them to the
  plugin one at a time and lets it settle in between. Audio Mixer drew icons from several threads at once otherwise, failed
  and reset its settings, so its keys stayed unresponsive.
- Stream Deck and OpenAction plugins no longer lose their saved settings when the plugin saves them while its
  settings page reads them: DeckHost could hand the plugin empty settings, so the Discord plugin forgot its Client ID
  and Secret right after Discord asked for access and asked again on every press. Settings files are now written
  whole, so a crash can't leave one half written either.

- `DeckHost --check-plugin` checks Stream Deck plugins too (their `manifest.json`, actions and program) instead of
  failing with "No plugin.json at the root of the package"; it reads them but doesn't start them.

- Switching controls while a plugin's settings page was still loading no longer shows an "unexpected error" notice or
  writes a crash report (Windows: the web view was closed while it started, `E_ABORT`).
- macOS and Linux: DeckHost no longer closes at start when its temporary folder has a long path (the single-instance
  pipe's path was too long for the system).
- macOS: DeckHost no longer closes at random a few minutes after it starts. The StreamDock device support set up
  macOS's USB device watcher on a thread that could end, and the next device check then crashed.
- macOS: DeckHost keeps App Nap from slowing it down while it runs in the background or in the menu bar, so keys and
  knobs keep answering at once.
- DeckHost no longer closes when the built-in browser (the plugin settings page) can't start, for example without
  the Microsoft Edge WebView2 runtime: unexpected errors in the window are recovered from with a crash report and a
  notice, and the browser stays off on that computer until the runtime is updated.
- After repeated crashes at start DeckHost comes up in **safe mode** (no browser, no extra plugins, no open editor)
  with a button to restart normally, instead of crashing every time.

- Windows no longer reports DeckHost (or one of its plugins) as preventing shutdown: with DeckHost
  running in the tray its window refused every close, also the one Windows sends when shutting
  down. It now only stays when you close the window yourself, and stops its plugin processes
  together instead of one after another.
- Right-clicking a control offers **Try it** (runs its action) instead of a Customize entry that
  did nothing, since clicking a control already opens its editor.
- The Plugins page says what each device plugin supports (the Elgato one said "Supports .").
- The plugin store's search no longer freezes while you type: it waits for you to pause, shows a
  page of results at a time (**Show more** adds the next) and matches every word you type.
- Add a USB device: a key you pressed to look at what the device sends could not be added with
  **Add key** afterwards (it counted as noise, and nothing said so). It can now, and when you press
  a key right before clicking Add key the page tells you to wait a moment.
- The N3's knobs are on the right of its keys, and the editor draws a device the way the simulator
  does (a body, the screens in the profile's color, side wheels on the edge) instead of a blue box.
- Selecting a key after another one could turn its tile off or change its Run when setting, and
  merely selecting a control added an undo step.
- The text you set in Customize → Text now shows on every action, including plugins and readouts
  such as Show Variable.
- Stream Deck plugins that are web pages (such as an analog clock) no longer freeze while DeckHost's
  window is in the background (Windows).
- Outside Windows, such plugins now say why they don't run instead of staying blank.

## [0.1.0-rc.1] - 2026-11-15

The first public pre-release.

### Added

- Backgrounds: gradients can have more than two colors (add, reorder, set where each starts) and there are radial
  gradients; the CPU glow preset is visible at ordinary load (full at 60 %) and the CPU value is read right away.

- Devices: the MiraBox StreamDock N4 Pro, Elgato Stream Decks (preview, no Elgato software needed),
  generic USB HID devices you describe yourself, and the Web Deck on a phone, tablet or browser.
- An editor like the Stream Deck app: drag actions onto keys, knobs and touch zones, customize text,
  icons, colors and tiles, with undo and redo.
- Profiles, pages and folders, switching automatically with the app in front, with backups, export
  and import (including `.streamDeckProfile` files).
- Multi Actions, Key Logic (press, double press, hold) and a visual workflow editor.
- Knob lights with effects, per device or per knob.
- Plugins: DeckHost plugins (each in its own process), Elgato Stream Deck and OpenAction plugins,
  a plugin store, and icon packs with Iconify search.
- Updates from GitHub releases, verified against their checksums.
- Windows, Linux and macOS (Apple silicon) packages.

[Unreleased]: https://github.com/vman26/DeckHost/compare/v0.2.0...HEAD
[0.2.0]: https://github.com/vman26/DeckHost/compare/v0.1.1...v0.2.0
[0.1.1]: https://github.com/vman26/DeckHost/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/vman26/DeckHost/compare/v0.1.0-rc.1...v0.1.0
[0.1.0-rc.1]: https://github.com/vman26/DeckHost/releases/tag/v0.1.0-rc.1
