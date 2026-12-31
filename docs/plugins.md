# Plugins and the store

**Plugins** in the list on the left shows the plugins you installed as cards: DeckHost, Stream Deck and OpenAction plugins. Each card has a switch to turn the plugin off without removing it, and one line that says how it is doing: how often you use it, that an update is ready, or that it stopped after a crash (with a **Restart** button). **Open**, or a click on the card, opens [everything about the plugin](#a-plugins-page) in a window over the list.

**Built in and device support** below the cards has what comes with DeckHost: its own actions and what connects your devices. It is closed until you open it. Your devices themselves, with their firmware and settings, are under [Settings → All devices](devices.md#devices-you-no-longer-use); the **N devices…** button goes there.

The search box looks through your plugins. When none of them matches, **Search in Discover** looks for the same words in all plugins.

![The Plugins page: your plugins as cards, then what comes with DeckHost](images/plugins.png)

## Discover

**Discover** lists plugins from the [DeckHost plugin catalog](https://github.com/vman26/deckhost-plugins), OpenAction, and the Elgato community archive, with their icons. A click on a card opens its page with its README. Install with one click; DeckHost checks a catalog download against its checksum, and shows what a plugin may do (use the network, start programs, …) before you install it.

A plugin's page shows the systems it's made for: green when it runs on yours, red (with **Install** greyed out) when it doesn't, grey when nobody listed them. Many Stream Deck plugins are made for Windows and macOS only. The systems filter shows **Works on** your system (the default: made for it, or not listed), **Made for** your system (only the ones known to run), or **Any system**. DeckHost plugins run everywhere DeckHost does unless they say otherwise; for OpenAction and Elgato plugins the systems come from each plugin's manifest, read by the [plugin repository](https://github.com/vman26/deckhost-plugins) every week. When you install a plugin whose systems nobody listed, DeckHost reads them from its manifest and remembers them: the store shows them from then on (also after you uninstall it), and so does the page of the installed plugin.

Some plugins are **paid**: **Buy** opens the author's page; install the file you get with **From a file**. **More places to get plugins → Your own sources** adds catalogs of your own (a web address, a catalog file or a folder of packages).

Writing a plugin? See [Writing a plugin](maintainers/plugins.md) and the [plugin catalog](maintainers/plugin-store.md).

## Stream Deck, OpenAction and MiraBox plugins

DeckHost runs Stream Deck plugins in their own processes and speaks their protocol, so they work as in the Elgato app: their actions, their images, and their settings pages, which show next to the editor.

- Native and Node.js plugins run on every system they ship a build for.
- Node.js plugins need nothing extra. DeckHost uses your own Node.js when it is version 20 or newer, and otherwise
  downloads a long-term support version from nodejs.org the first time a plugin needs it (about 60 MB). That copy is only for DeckHost's
  plugins: it isn't added to your PATH, and DeckHost looks for a newer one now and then. It is in `%LocalAppData%/DeckHost/node`
  (Linux: `~/.local/share/DeckHost/node`, macOS: `~/Library/Application Support/DeckHost/node`).
  A plugin that keeps stopping on a newer Node.js than it was made for offers **Try with Node.js 20** (or whichever version it names):
  DeckHost then keeps using that version for this plugin, and downloads it if you don't have it.
- HTML plugins (that run in a web page) run on Windows.
- MiraBox StreamDock plugins use the same format: install the file you download from MiraBox's
  Space with **From a file**. Their knob actions go on knobs; plugins made with MiraBox's older
  Node.js template are started the way they expect.
- Settings pages need WebView2 (Windows, built in), WKWebView (macOS) or WebKitGTK (Linux, `libwebkit2gtk-4.1`; else they open in your browser).
- A plugin that goes online is a program of its own: your firewall needs to allow it, not only DeckHost ([details](troubleshooting.md#a-stream-deck-plugins-picture-doesnt-change)). Setting up the Discord plugin: [The Discord plugin keeps asking for access](troubleshooting.md#the-discord-plugin-keeps-asking-for-access).

## Other stores

The store lists the DeckHost catalog, OpenAction and an archive of the Elgato store (for open-source plugins DeckHost also keeps a checksummed copy in its plugin repository, which the store prefers when it has one). **More
places to get plugins** at the bottom of Discover opens the Elgato Marketplace, MiraBox Space and OpenAction in your browser:
download a plugin there and install the file with **From a file**. Some Elgato Marketplace files
are [locked to Elgato's app](troubleshooting.md#a-plugin-is-locked-by-the-elgato-marketplace).

**From GitHub**, in the same place, takes a GitHub repository's address (`https://github.com/owner/plugin`) and
installs the plugin file of its newest release (`.streamDeckPlugin`, `.dhplugin` or `.zip`; a stable
release before a pre-release), checked against the checksum GitHub publishes for it.

## A plugin's page

Click a plugin's card, or right-click an action or a plugin in the action list, or a control that has an action, and choose
**Plugin documentation**. The page has the plugin's switch, what needs doing (an update, a restart, an error), **Uninstall…**, how it runs and
where it came from. It also shows what the plugin is, its actions with what they do, its links (website, source code, folder;
DeckHost's own plugins link to this documentation) and its README: the one in the plugin's folder,
else the one in its GitHub repository.

## Installing a package

**From a file** takes a DeckHost plugin package (`.zip`, `.dhplugin`) or a `.streamDeckPlugin`. Icon packs are installed from the icon picker. Plugins run with your user's rights: only install what you trust. A DeckHost plugin says what it may do (use the network, start programs, …); that is shown when it's installed and on the Plugins page.

## Plugins in their own process

DeckHost plugins run in their own process: if one crashes or hangs, DeckHost and your devices keep working, and DeckHost restarts it (up to three times; then it stays stopped, see below). The plugin's page shows this as **Run in its own process**, with the process it runs in.

You can turn it off for a plugin, after a warning: it then runs inside DeckHost, which is a little faster but means a crash or hang takes DeckHost and your devices with it. Only do that for a plugin you trust, or when its author asks you to. Stream Deck and OpenAction plugins always run as programs of their own, so they don't have the setting; the plugins that come with DeckHost always run inside it.

Stream Deck and OpenAction plugins are restarted the same way when their program ends unexpectedly, and get back what they had on your devices; their pages show their process too. A plugin that runs for a few minutes between crashes starts the count again.

**When a plugin stays stopped:** after several crashes in a row DeckHost stops restarting a plugin. Its keys are then dimmed with a red mark, on the device and in the editor. Select one of them and click **Restart plugin** above its settings, or use **Restart** on the Plugins page.

## Loading keys

A key that waits for its plugin is dimmed with three dots; blue dots mean your press was seen and is waiting. DeckHost remembers the last picture of every Stream Deck key (in its data folder on this computer), so after a restart the keys look as you left them, dimmed until the plugin sends a new picture.

## Updating plugins

DeckHost checks the store catalogs for newer versions of the plugins you installed a minute after it
starts and every 6 hours. The list on the left then says how many there are, and the Plugins page has **Update**
on the plugin and one button for all of them. **⋯ → Check for updates** asks right away. With **Install plugin
updates automatically** on, DeckHost installs them by itself. DeckHost's own plugins update with
DeckHost.

## Going back to an earlier version

When a plugin is updated, DeckHost keeps the version before it. If the new one misbehaves, **Back to v…** on the plugin's page brings the earlier one back (and keeps the newer one, so you can switch again).
