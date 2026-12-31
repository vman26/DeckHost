# Getting started

## Install

Download the package for your system from the [Download](download.md) page (the latest release on GitHub). `SHA256SUMS.txt` lists the checksums.

| System | Package | Install |
|---|---|---|
| Windows 10/11 (x64) | `DeckHost-<version>-win-x64-install.exe` | Run it. It installs for your user, without administrator rights, with a Start menu entry and an uninstaller, and starts DeckHost. For every user of the computer, use the `.msi` instead. Another folder: see [Install in another folder](download.md#install-in-another-folder). |
| Linux (x64) | `DeckHost-<version>-linux-x64.tar.gz` | Unpack and run `./install.sh`. It installs to `~/.local/share/deckhost` with a menu entry, and (with sudo, once) the device rule that lets DeckHost use the N4 Pro and Stream Decks without root. `./install.sh --uninstall` removes the app; your profiles and the udev rule stay ([remove those too](devices.md#linux-uninstalling)). |
| Linux (x64), no install | `DeckHost-<version>-linux-x86_64.AppImage` | `chmod +x` it and run it; it updates itself. The device rule has to be installed once by hand: see [the AppImage notes](devices.md#linux-appimage). |
| macOS 12+ (Apple Silicon) | `DeckHost-<version>-osx-arm64.zip` | Unzip and move **DeckHost.app** to Applications. |

!!! warning "The first start: DeckHost isn't code-signed yet"
    Your system asks once before it opens DeckHost ([why, and how to check the file](download.md#first-start-and-signing)):

    - **Windows** says "Windows protected your PC": choose **More info → Run anyway**.
    - **macOS 14 and older:** right-click DeckHost.app → **Open**. **macOS 15 and newer:** open it once, then **System Settings → Privacy & Security → Open Anyway**. Or run `xattr -dr com.apple.quarantine /Applications/DeckHost.app`.

    Your antivirus program blocks it? See [If your antivirus blocks DeckHost](troubleshooting.md#if-your-antivirus-blocks-deckhost).

## The welcome guide

The first start opens a short guide over the real window. It lights up what each step is about, and what you do there stays.

1. **Your device**: found, or help when it isn't. DeckHost says why when it can (on Linux a missing device rule, with the commands to copy; elsewhere the Elgato or MiraBox app holding the device), and notices your device as soon as you plug it in. No device? Try DeckHost **on this screen**, **on your phone** or **with the simulator**.
2. **Your programs**: the ones you use most on this computer, most used first. Tick the ones you want and click **Put … programs on your keys**: each gets a key with its name and icon that starts it. A page without an empty key gets a new page next to it, and **Undo** takes them off. DeckHost reads what your system already keeps for its own menus (the Start menu's counts on Windows, Spotlight and the Dock on macOS, GNOME's or KDE's on Linux), only when this step opens, and it stays on your computer.
3. **Something useful on it**: click **Media**, **Streaming** or **Work** in the middle of the device, or look on the right first what is in them. Coming from the Stream Deck app, or from the StreamDock app of MiraBox or Ajazz? **Import from the Stream Deck or StreamDock app** shows your `.streamDeckProfile` or `.streamDockProfile` on your device before it is added, and lists the plugins it needs that you don't have, with **Install**.
4. **Actions**: everything a key or knob can do is under **Actions**, next to Setup. Click one to put it on the selected key, drag it onto any key or knob, or find it by name with the search at the top (**Ctrl+K**). The **+** gets more with plugins.
5. **Change a key**: click one, and its Setup opens on the right. **Press twice** and **Hold** can each do something else, in one step or several.
6. **Ask DeckHost**, if you want it: say what you want and an AI sets it up, with a plan you already have, an API key or a model on your own computer. Nothing goes to an AI until you connect one. See [Ask DeckHost](ask-deckhost.md).
7. **The last few things**: start when you sign in, keep running in the tray, check for updates, offer to report crashes, and the look.

**Esc** or **Skip the guide** ends it. **More → Show tips** brings it back.

## Your first key

1. Click a key, then **Choose what it does** on the right (or open **Actions** there and drag an action onto any key).
2. Search, or open a plugin's group, and click the action. The device shows it right away.
3. Set it up on the right: the action's settings, the text, icon and background, and the light.
4. Double-click the key to try it.

Drag an action off a key to remove it, or right-click → **Delete**.
