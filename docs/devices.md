# Devices

DeckHost shows every device it knows in the device button at the top left. Each device has its own profiles. You can set a device up while it's unplugged; it picks up its profile as soon as it's connected.

## MiraBox / StreamDock

### N4 Pro

Ten keys, a touch strip with four zones and swipes, four knobs with LED rings. Everything works on Windows, Linux and macOS: keys, touch zones, knobs, lights, brightness, vibration, the boot video and the idle screen (**Settings**, the device's own page).

- A knob without a display of its own shows its action on the touch zone above it. Click the touch zone and choose whether it shows **The knob** or **Its own action**; next to an action of its own the knob can keep a strip along the edge.
- A swipe over the strip without an action of its own flips through the profile's pages.

### Other StreamDock models (preview)

DeckHost knows every model in MiraBox's SDK. Their layouts come from that SDK and haven't been tried on the hardware yet: if a key shows its picture in the wrong place or a knob turns the wrong way, please report it (**More → Help and support → Report a problem**).

| Model | What DeckHost uses |
|---|---|
| N4 | 10 keys, touch strip with 4 zones and swipes, 4 knobs (no LEDs) |
| 293 (V2, V3) | 15 keys |
| 293s | 15 keys and 3 small displays (pictures only) |
| M18 | 15 keys and 3 buttons |
| XL | 32 keys and a wheel on each side (turn and press) |
| M3 | 15 keys and 3 knobs |
| N3 | 6 keys, 3 buttons and 3 knobs |
| N1 | 15 keys, 3 small displays (two are buttons, one shows the knob) and a knob |
| K1 Pro | the keyboard's 6 display keys and 3 knobs |
| Mini | 6 keys and 2 side switches |

- **Side wheels** (XL) and **switches** (Mini) act like knobs: turn (or push left/right) to turn, push in to press.
- The device's page in **Settings** has the screen brightness and the idle screen for every model. The LEDs of the M18, XL and Mini aren't driven yet.
- A model you've plugged in once stays in the device picker, so you can set it up unplugged.

## Elgato Stream Deck (preview)

DeckHost talks to Stream Decks directly over USB, without Elgato's software. **Close the Stream Deck app first**: only one program can drive a deck.

| Model | Status |
|---|---|
| Stream Deck MK.2, Original v2, MK.2 Scissor | supported |
| Stream Deck XL | supported |
| Stream Deck Neo | supported: 8 keys, the info screen and the two touch points with their lights |
| Stream Deck + (dials and touch strip) | supported |
| Stream Deck Pedal | supported |
| Stream Deck Module 15 and 32 | supported (same protocol as the MK.2 and XL) |
| First-edition Stream Deck, Stream Deck Mini (also the Discord edition), Module 6 | supported (older protocol) |
| Stream Deck Studio | recognized, not driven yet: the log says so |
| Stream Deck + XL, Network Dock, Galleon 100 SD | not yet |

This support was written from the protocol and isn't tested on every model yet. Please report what works and what doesn't with a [device report](https://github.com/vman26/DeckHost/issues/new?template=device-report.yml).

## Ajazz and rebranded decks (preview)

DeckHost drives Ajazz's decks directly over USB, and the same decks sold under other brands. No plugin and no vendor app is needed.

| Sold as | What DeckHost uses |
|---|---|
| Ajazz AKP153 / AKP153E / AKP153R, Mars Gaming MSD-ONE, Soomfon Stream Controller XF-CN001, Exibel XF-A3503A, Streonor S15, Mad Dog GK150K / GK150KN Neo, Risemode Vision 01, TMICE Stream Controller, Womier D15, Monstargear MonstarDeck TS115, Anko Shortcut Dock | 15 keys and 3 small displays (pictures only) |
| Ajazz AKP05 / AKP05E / AKP05E Pro / AKP05CN Pro, VSDinside N4 / N4 Pro, Mars Gaming MSD-Pro, Soomfon CN003, Streonor S10 Pro, Redragon SS-552 | 10 keys, touch strip with 4 zones and swipes, 4 knobs; the Pro models also have a light under each knob |
| Ajazz AKP03 / AKP03E / AKP03R, Soomfon Stream Controller SE, Mars Gaming MSD-TWO, TreasLin N3, Redragon Skyrider SS-551 | 6 keys, 3 buttons and 3 knobs |

- **Preview** means: this was written from the published protocol and what owners of these decks found out, and nobody has tried it with DeckHost on a real deck yet. Please send a [device report](https://github.com/vman26/DeckHost/issues/new?template=device-report.yml), also when everything works.
- **Did you use an OpenAction plugin for your deck** (OpenDeck's Ajazz plugins)? Turn it off or uninstall it on the **Plugins** page, and close the maker's own app: only one program can drive a deck. The deck shows up as a new device, so copy your profiles to it: click a profile, then **Copy to another device**.
- The first versions of the AKP153 and its rebrands, and of the AKP03, don't report when a key is let go. **Hold** can't be used there, and DeckHost says so on the device's card.
- The first versions of the AKP153 all have the same serial number. Two of them work side by side, but DeckHost can't always tell which is which after you unplug them.
- Decks that use MiraBox's own USB ids, such as Soomfon's Studio Control Deck, are recognized as the MiraBox model they are.

## Tested hardware

What people have checked on real hardware, from [device reports](https://github.com/vman26/DeckHost/issues?q=label%3Adevice-report). A model that isn't here works from its published protocol or SDK, and its Devices page card says *Preview*.

| Device | Windows | macOS | Linux | Notes |
|---|---|---|---|---|
| MiraBox N4 Pro | ✅ | ✅ | ✅ | keys, touch strip, knobs, LED rings, brightness, vibration, idle screen |

✅ works · 🟡 works with problems (see the notes) · ❌ doesn't work · blank: not reported yet

## When you lock the PC

By default your devices turn off while the PC is locked: black keys, dark lights, and the keys and knobs do nothing until you sign in again. **Settings → Sleep and lock → When the PC locks** has the choices:

- **Turn off** (the default). The screens, their backlight and the lights go off.
- **Show a lock background**: a color, a picture or GIF, and layers, spread over all keys like a [profile background](backgrounds.md). The lights show the device's own effect. The keys do nothing here either. **Brightness** makes it dimmer than the device normally is.
- **Keep on**: nothing changes and the keys keep working, so anyone near the device can use them while the PC is locked.

It applies to every device, the Web Deck on your phone included. On Linux it follows lock screens that tell the system about it (GNOME and KDE do).

## When you don't use the device

**Settings → Sleep and lock → When you don't use the device** has two steps, each after 1 minute to 1 hour without a touch and each **Never** by default:

- **Dim it**: the screen and lights go down to **Dimmed brightness**, a share of the brightness you set for the device (30% unless you change it). Everything keeps working, and the first touch makes it bright again.
- **Turn it off**: black keys, dark lights, and the backlight off. Choose a longer time than for dimming to get both, one after the other.

How it works:

- **To wake a device that is off**, press any key, turn a knob or swipe. That first press only wakes the device, so you don't start something you couldn't see. The next one works as usual.
- Each device has its own clock: using one doesn't keep another awake.
- It also wakes when you change a layout, unlock or wake up the PC, or plug the device in again. Closing DeckHost brings the brightness back. Working with your mouse and keyboard in other apps doesn't count as using it.
- DeckHost keeps running everything meanwhile: timers, workflows and profile switching go on, and the editor and the desktop deck keep showing the keys.
- The Web Deck in a browser has no backlight to dim: it only goes black.

## Devices you no longer use

**Settings → All devices** (also **Devices** under the device button at the top left, and **N devices…** under **Built in and device support** on the Plugins page) lists every device DeckHost knows, plugged in or not: what each one is and can do, the plugin that connects it, its firmware, and **Settings…** for its own page. It's also where you take one out of the list.

- **Your devices** are the ones behind the device button at the top left. **Remove** takes one out, whether or not it is plugged in, after you confirm. Its profiles are kept, so adding it again brings them back. DeckHost always keeps one device in the list.
- **Removed** devices stay out of the list. DeckHost lets go of a removed Stream Deck, Ajazz deck or USB device (from the device creator), so another app such as Elgato's Stream Deck app or Bitfocus Companion can use it while DeckHost keeps running; **Add back** takes it again. MiraBox devices are still held by MiraBox's SDK while DeckHost runs. A removed device that is plugged in again after you unplugged it shows up under **Found**, with **Add** and **Keep ignoring**. **Add back** is there for the others.
- **Found** devices are new devices waiting for your decision. By default DeckHost adds a new device by itself when it is plugged in; switch **Add new devices by themselves** off and a new device waits under **Found** instead (a **N new devices** button appears in the header).

DeckHost remembers every MiraBox, Stream Deck and Ajazz deck it has seen, so you can edit them unplugged (and lists an N4 Pro before anything is plugged in). **Forget this device** on a device's settings page still works for an unplugged device; Devices from the device creator are also removed on its page.

## Device simulator

Try DeckHost with any device it supports, without the hardware. It's a developer option: turn on
**Settings → Developer → Device simulator**, then **More → Device simulator** opens a window
that acts like the device you pick. DeckHost lists it as a connected device (**Simulated …**
in the device picker), sends it the same images and lights it sends the hardware, and takes its
input like the real thing.

![The simulator acting as an N4 Pro, with media keys, a clock, the CPU load, a counter and blue lights around the knobs](images/simulator.png)

- **Pick a model** at the top: every MiraBox model, every Stream Deck, the Web Deck and the devices
  you made in the device creator.
- **Click** a key, button or touch zone to press it (hold for a long press). The **mouse wheel**
  turns knobs and side switches. **Drag** across a touch strip to swipe.
- Knob rings show the **LED colors**, keys the **images**, the screen the profile's **background**.
  The simulated device's page in **Settings** has its brightness, and vibration on models that
  vibrate (the window shakes).
- A simulated device has its **own profiles**. To try your real device's profile on it, use
  **Copy to another device** in the profile's settings.
- Open as many simulators as you like, each its own device. Closing one removes the device from the
  picker; its profiles are kept, and opening the same model again brings them back. It reconnects by
  itself when DeckHost restarts. Turning the setting off closes every simulator's connection.
- From a terminal: `DeckHost --simulator` (or `DeckHost --simulator deckhost.device.mirabox/mirabox.xl`
  for a model).

## Firmware

**Firmware** on a device's page in **Settings** shows the version each device runs. DeckHost installs firmware for devices whose plugin supports it, after you confirm: it checks the download, and the device doesn't respond until it's done. The N4 Pro, Stream Decks, Ajazz decks and other USB devices only show their version: MiraBox has no update protocol, Elgato's and Ajazz's aren't public (use the maker's app with DeckHost closed), and other devices use their maker's tool.

## Other USB devices (device creator)

Button boxes, foot pedals, jog wheels, game controllers and other USB devices DeckHost doesn't know can be made into a deck: **Device button (top left) → Add a USB device**.

1. **Pick the device.** The list shows every USB HID interface on the computer; a device can have several. Pick one and press a key: **What it sends** shows the device's reports. If nothing changes when you press, try the device's other interface.
2. **Add its keys and knobs.** Click **Add key** and press the key; DeckHost works out where it shows up in the reports. **Add knob**, turn it to the right a few clicks and click **Done turning**. For a knob you can push, select it and click **Learn push**. Pressing a key you already added says so. Keys light up on the canvas as you press them, and knobs show their turns.
3. **Place them** where they sit on the device: drag them (they snap to the others' edges, centers and even spacing, with a guide line; hold **Alt** to place freely), or **Arrange** them in rows (each key and knob keeps its number). Ctrl or Shift and a click select several (so does **Shift and a drag** over the empty canvas), to **line up** (left, center, right, top, middle, bottom) or **spread evenly**. Right-click the canvas for Add key, Add knob, Arrange and Select all, or a control for Learn push and Remove. Right-click the device in the editor for **Add a USB device**. Keys are numbered by where they sit (left to right, top to bottom) and knobs left to right, so profiles copy cleanly between devices.
4. **Save device.** It joins the device picker with its own profiles, like any deck. **Edit** and **Remove** are on the same page.

What to know:

- These devices only send input. They have no screens or lights DeckHost could drive, so keys show their action's name on the canvas.
- **Windows keeps keyboards and mice to itself**: DeckHost can't read those interfaces. Many macro pads also have a vendor-defined interface (often listed as *vendor-defined*), which does work. A device that types keys will also keep typing them; DeckHost can't stop that.
- **Linux** needs a device rule, as for Stream Decks. The page shows the line and where to put it.
- **macOS** may ask to allow input monitoring for some devices.
- Descriptions are kept in `devices/hid/<name>.json`.

### Devices other people taught DeckHost

Somebody may have the same pedal or pad. DeckHost keeps one list of the devices people taught it and shared, so you don't have to teach it yours again:

1. Plug the device in. When it is in the list, the header shows **1 new device**, and the Devices page has it under **Recognized**.
2. Click **Check and add…**, press each key and turn each knob. They light up as they do when you teach a device yourself.
3. **Save device**. It is a deck now.

Cheap pads often use the USB ids of other pads. DeckHost then says which ones it can be, and you pick yours in the device creator under **DeckHost knows this device**. **Don't use it** stops DeckHost from offering a device.

DeckHost downloads the whole list and looks your device up on your computer; what you have plugged in isn't sent. To turn this off, use **Recognize USB devices that other people taught DeckHost** on the Devices page.

**Share yours:** when every key and knob works, click **Share…** next to your device in the device creator. Fill in the maker and the model as they are on the device, because that is its name for everyone. The page shows what goes along: the USB ids, the keys and knobs, and where they sit. Your own name for the device and your profiles stay on your computer. **Share on GitHub…** opens a form with everything filled in; nothing is public until you submit it, with a free GitHub account. A maintainer looks at it, and after that DeckHost recognizes the device for everyone. If it is in the list already, yours improves that one.

Your own device keeps working as it was when you share it. Devices that need screens or lights need a [device plugin](maintainers/device-plugins.md).

## Web Deck (phone, tablet or a window)

A deck in a web browser.

1. Choose **Web Deck** in the device picker.
2. Open its page in **Settings** (**Device settings** under the device button) and choose **This computer only** (a deck in a browser window here) or **Phones and tablets on this network**.
3. Set the number of columns and rows.
4. On the phone, open the address shown there (like `http://192.168.1.20:8765`) and enter the **pairing code** (like `K7QM-3XRD`; case and dashes don't matter). The phone remembers it unless you untick **Remember on this device**.

- **New pairing code** makes another code and disconnects every phone; they have to enter the new one. The link shown with the code in it skips typing, for a QR code or a message to yourself.
- **PIN (optional)** is asked once on each phone next to the code. Use it when others could see the code (a shared link, a screenshot). Changing it disconnects every phone too.
- After five wrong codes or PINs in a minute a phone has to wait a minute.
- On a phone, **Add to Home Screen** makes it a full-screen app. **Forget this device** (top right) removes the remembered code.

Allow DeckHost through your firewall when the system asks, or phones can't reach it.

### HTTPS and installing the deck as an app

Switch on **Use HTTPS (encrypted)** in the Web Deck's settings to serve the page and the deck over TLS, so the pairing code and what you press can't be read on the network. DeckHost makes a certificate for this computer (its name and network addresses) the first time and keeps it next to the deck's settings; it makes a new one when your network address changes or the old one is about to expire.

- The certificate isn't signed by anyone, so a phone or browser warns the first time. The fingerprint shown next to the setting is what to compare with the one the warning page shows before you continue.
- Browsers only offer to **install the deck as an app** (a full-screen icon of its own that opens the deck directly) over HTTPS or on this computer. DeckHost serves the app manifest, its icon and a small service worker for it; the worker only keeps the page itself and never the deck or the pairing. Chrome and Edge accept an app from a certificate you have clicked through only on some systems; Safari on an iPhone only does it once the certificate is installed and trusted in the phone's settings. Where the install button doesn't show up, **Add to Home Screen** still works.
- Plain HTTP stays the default, and a page at an `http://` address of the network can't be installed (that is the browsers' rule, not a DeckHost limit).

### A deck on your desktop

**More → Desktop deck** (also in the tray menu) opens a small window with a deck: click its keys like a Stream Deck's, scroll over a knob to turn it. It shows the Web Deck by default, so it works without any hardware (set its columns and rows in the Web Deck's settings); pick any other device at the top to click its keys from the screen. **On top** keeps it above other windows. On Windows the tray item opens it next to the mouse pointer.

### Connecting a phone with a QR code

With **Phones and tablets on this network** chosen, **Show a QR code for phones** on the Web Deck's settings page opens a page on this computer with a QR code. Point the phone's camera at it: the deck opens with the pairing code filled in. The page is only served to this computer, since it shows the code.

## Linux: the device rule

Linux only lets programs open USB devices they're allowed to. `install.sh` installs a udev rule (`70-deckhost-mirabox.rules`) for the MiraBox, Elgato and Ajazz devices (and Ajazz's rebrands); unplug the device and plug it in again afterwards. Without it, DeckHost lists the device as not connected.

### Linux: uninstalling

`./install.sh --uninstall` removes the app, its launcher and its menu entry. Your profiles and settings stay in `~/.config/DeckHost`. If **Start DeckHost when I sign in** was on, delete its entry too:

```bash
rm -f ~/.config/autostart/deckhost.desktop
```

The device rule stays as well, because it is system-wide. To remove it:

```bash
sudo rm /etc/udev/rules.d/70-deckhost-mirabox.rules
sudo udevadm control --reload-rules
sudo udevadm trigger
```

### Linux: AppImage

The `.AppImage` is the same DeckHost in one file: `chmod +x DeckHost-*.AppImage`, then run it. It needs FUSE 2 (`libfuse2`; on a system without it, run it as `APPIMAGE_EXTRACT_AND_RUN=1 ./DeckHost-*.AppImage`). It can't install the device rule itself, which needs root, so take the rule out of the file once:

```bash
./DeckHost-*.AppImage --appimage-extract usr/bin/70-deckhost-mirabox.rules
sudo install -m 0644 squashfs-root/usr/bin/70-deckhost-mirabox.rules /etc/udev/rules.d/
```

then unplug the device and plug it in again. The AppImage updates itself: **Install and restart** replaces the file with the new version (asking for your password when the file sits in a folder you can't write) and starts it. **Start with the system** writes an entry that starts the file you ran. (AppImages from before DeckHost's new installer kept the rule under `usr/share/doc/deckhost/`, and were replaced by hand.)

## Checking the device support

Run DeckHost with `--check-native`. It loads the N4 Pro's native support, lists the devices it finds and exits, without opening a window.
