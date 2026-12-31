# Profiles, pages and folders

- A **profile** is what the whole device shows. Each device has its own profiles. They are in the list on the left: click one to open it and to see its own settings in **Setup**: name, background, apps, copying, exporting and deleting. **+** adds or imports one, and right-click it to rename, duplicate, move or delete it.
- A profile has **pages**: they are under the profile in the list on the left. **New page**, below the last one, adds one, and you can type its name right away. Later, right-click it → **Rename** (or F2); without a name it is called Page 1, Page 2 and so on. Swipe the touch strip, or use a **Page** action, to flip through them.
- A **folder** is a key that opens a set of keys, with a Back key in the first place. Drop the **Folder** action on a key, then double-click it (or **Open folder**) to fill it. It is in the list under the page its key is on.

Click a page or folder to open it; its name, background and how its sound app keys look are then in **Setup** on the right, like those of a profile when you click that. They are the same as the profile's until you choose **Its own**.

Every level collapses: with the arrow in front of it, a double-click, or **←** and **→**. The button above the list, and the right-click menu, collapse or expand all. DeckHost remembers it. The list follows you: a level you collapsed opens while you are on a page or folder in it, and closes again when you leave (**Settings → Editing → Show where I am in the profile list** turns this off). Deleted a profile, page or folder by mistake? **Undo** brings it back with everything on it.

![A profile clicked in the list on the left: its name, background and the apps that switch to it are on the right](images/profiles.png)

## Switching by app

Give a profile one or more apps (click it in the list, then **Switch to it by itself**): it turns on by itself while one of them is in front, and DeckHost goes back to the profile you chose by hand when you leave it. **Switch profiles automatically** there turns this on or off for all profiles. On Linux this works for X11 and XWayland apps and needs `xprop`.

An entry can be more than a name:

| Entry | Switches when |
|---|---|
| `obs64` | OBS is in front |
| `steam_app_*` | any app whose name starts with `steam_app_` (`*` is any text, `?` one character) |
| `chrome \| *YouTube*` | Chrome is in front with a window title that contains YouTube |
| `* \| *Zoom Meeting*` | any app shows a window titled with Zoom Meeting |

An entry with a window title wins over one without, and an exact name over a pattern, so a YouTube profile and a Chrome profile can live side by side. Window titles are read on Windows and on Linux (X11); on macOS only app names are used. The focused window's title is also the variable `system.foregroundTitle` for workflows.

## Backgrounds

A profile can have a background color and an image or animated GIF that spans all keys, with gradient, image and solid **layers** on top that can even follow the CPU load or a variable ([Backgrounds](backgrounds.md)). Click the profile in the list: under **Background** it uses **The default** or **Its own**. The default is the same for every profile without its own; **Change the default…** opens it.

## Another device

**Copy to another device** in the profile's settings (shown when DeckHost knows more than one device) makes a copy of the profile, with its pages and folders, for another device. Keys keep their row and column where the other device has them; keys that don't fit go, in order, onto pages added to the copy; dials and touch zones the other device lacks are left out. Importing a profile made for another device places it the same way.

## Sharing with everyone

**Share…** (right-click a page or profile in the list, or its settings) puts it under **Ready-made → More, made by other people** for everyone:

1. Give it a name, and say what it is for if you like. The page shows every key that goes along and what was taken out; turn a key off to leave it out.
2. **Share on GitHub…** opens a form in your browser with everything filled in. A large layout goes to your clipboard instead: paste it in the field **Layout**. Nothing is public until you submit the form, for which you need a free GitHub account.
3. A maintainer looks at it. Once it is approved, it is in the list in DeckHost.

What always stays on your computer: passwords, keys and tokens, texts to type, e-mail addresses, addresses in your home network, files and folders of your own, pictures, and the settings of plugins with a settings page of their own, since those can hold an account. DeckHost can't know what every text means, so read the list before you share.

**Adding one:** pick a layout to see it on your device, with the plugins it uses (and which you don't have yet), the shortcuts it presses, and every program, file, website, web request and command its keys start. Then add it to this profile as extra pages, or as a new profile. **Undo** takes it out again. Workflows that start by themselves come turned off; turn them on under **Automations**. Keys made for another device are placed the way **Copy to another device** does it, and Ctrl and Cmd are swapped between a Mac and Windows or Linux.

## Export, import and backups

- **Export…** in the profile's settings saves it with its pages, folders and images as a `.deckhostprofile` file. **+ → Import a profile…** adds one as a new profile.
- **Import a profile…** also takes `.streamDeckProfile` files from the Elgato app. A preview shows each page and folder on your device first, with the keys that aren't ready yet and why; **Import** adds the profile, **Cancel** changes nothing. Pages, folders, Multi Actions (with their waits), Multi Action Switches, hotkeys and the settings of plugins' keys come along. A plugin's account or password isn't in the file, so sign in again. Actions of plugins you haven't installed are kept with their settings and work once you install them. The page then lists those plugins: first the ones DeckHost can install, with **Install** and **Install all**, then the ones it can't, with the reason and what to do (a paid plugin, one made for another system or one that isn't in the store); on the device such a key has a yellow **!**, and selecting it offers **Install**, **Turn it on** (for a plugin that's off) or **Remove**. Dropping another action on it replaces it. In a Multi Action only the step of the missing plugin is skipped: the other steps run, and **Remove step** takes it out so you can edit the rest.
- **Import a profile…** takes the profiles of the StreamDock app (MiraBox, Ajazz) in the same way, preview included. With that app on the same computer the page lists its profiles, so you don't have to export them: click **Preview** next to one. Otherwise choose a `.streamDockProfile` file you exported there.
    - Keys, knobs, the N3's buttons, the small side displays and the touch strip go to the same place on the same device; on another device whatever has no place is left out, and the preview says so.
    - Websites, programs, texts, hotkeys (on a knob: one for each direction and one for the press), media keys, volume, sounds, pages, folders, Multi Actions with their waits and toggles of two actions become DeckHost's.
    - Passwords are not copied: such a key arrives as an empty Type Text and is marked.
    - Actions DeckHost has no match for (device brightness, random and carousel Multi Actions, mouse actions, …) keep their look and are listed in the preview.
    - If the StreamDock app on a Mac shows another model than you have (some versions work with a virtual 293S), keys can arrive in other places. Check the preview.
- DeckHost keeps a copy of your profiles from each of the last days; **Settings → Backups** lists them: **Restore** brings one back, **Back up now** makes one.
