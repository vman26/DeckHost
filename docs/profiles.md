# Profiles, pages and folders

- A **profile** is what the whole device shows. Each device has its own profiles. They are in the list on the left: click one to open it, **+** adds one, and right-click it to rename, duplicate, move or delete it. Its background, its apps, exporting and backups are on the **Profiles** page (**More → Backgrounds, import and backups**).
- A profile has **pages**: they are under the profile in the list, and as buttons above the device, where **+** adds one. Give a page a name with right-click → **Rename** (or F2); an empty name brings its number back. Swipe the touch strip, or use a **Page** action, to flip through them.
- A **folder** is a key that opens a set of keys, with a Back key in the first place. Drop the **Folder** action on a key, then double-click it (or **Open folder**) to fill it. It is in the list under the page its key is on.

Every level collapses: with the arrow in front of it, a double-click, or **←** and **→**. The button above the list, and the right-click menu, collapse or expand all. DeckHost remembers it. Deleted a profile, page or folder by mistake? **Undo** brings it back with everything on it.

![The Profiles page: profiles, the background, backups and copy to another device](images/profiles.png)

## Switching by app

Give a profile one or more apps (Profiles page): it turns on by itself while one of them is in front, and DeckHost goes back to the profile you chose by hand when you leave it. Turn this off under **More**. On Linux this works for X11 and XWayland apps and needs `xprop`.

An entry can be more than a name:

| Entry | Switches when |
|---|---|
| `obs64` | OBS is in front |
| `steam_app_*` | any app whose name starts with `steam_app_` (`*` is any text, `?` one character) |
| `chrome \| *YouTube*` | Chrome is in front with a window title that contains YouTube |
| `* \| *Zoom Meeting*` | any app shows a window titled with Zoom Meeting |

An entry with a window title wins over one without, and an exact name over a pattern, so a YouTube profile and a Chrome profile can live side by side. Window titles are read on Windows and on Linux (X11); on macOS only app names are used. The focused window's title is also the variable `system.foregroundTitle` for workflows.

## Backgrounds

A profile can have a background color and an image or animated GIF that spans all keys, with gradient, image and solid **layers** on top that can even follow the CPU load or a variable ([Backgrounds](backgrounds.md)). **Default background for all profiles** applies to every profile without one of its own.

## Another device

**Profiles → Copy to** (shown when DeckHost knows more than one device) makes a copy of the selected profile, with its pages and folders, for another device. Keys keep their row and column where the other device has them; keys that don't fit go, in order, onto pages added to the copy; dials and touch zones the other device lacks are left out. Importing a profile made for another device places it the same way.

## Export, import and backups

- **Export…** saves a profile with its pages, folders and images as a `.deckhostprofile` file. **Import…** adds one as a new profile.
- **Import…** also takes `.streamDeckProfile` files from the Elgato app. A preview shows each page and folder on your device first, with the keys that aren't ready yet and why; **Import** adds the profile, **Cancel** changes nothing. Pages, folders, Multi Actions (with their waits), Multi Action Switches, hotkeys and the settings of plugins' keys come along. A plugin's account or password isn't in the file, so sign in again. Actions of plugins you haven't installed are kept with their settings and work once you install them. The Profiles page lists those plugins: first the ones DeckHost can install, with **Install** and **Install all**, then the ones it can't, with the reason and what to do (a paid plugin, one made for another system or one that isn't in the store); on the device such a key has a yellow **!**, and selecting it offers **Install**, **Turn it on** (for a plugin that's off) or **Remove**. Dropping another action on it replaces it. In a Multi Action only the step of the missing plugin is skipped: the other steps run, and **Remove step** takes it out so you can edit the rest.
- DeckHost keeps a copy of your profiles from each of the last days; **Backups** on the Profiles page lists them: **Restore** brings one back, **Back up now** makes one.
