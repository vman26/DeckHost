# The editor

Your device is in the middle of the window. On the left are the device, its profiles with their pages and folders, and DeckHost's own pages (Automations, Plugins, Settings and **More**). On the right is a panel with three tabs:

- **Setup**: the control you selected. **What it does** has its action and settings, **How it looks** its text, icon, background and light. The tab you chose stays when you select another control.
- **Actions**: everything you can put on a control, grouped by plugin.
- **Ask**: tell DeckHost what you want ([Ask DeckHost](ask-deckhost.md)).

![The editor: a profile on the N4 Pro, the profiles with their pages on the left and the selected key's settings on the right](images/editor.png)

## Putting actions on controls

- **Click a control, then Choose what it does**, or press **Ctrl+K** (⌘K on macOS), and type what you want: "mute", "open website". **Enter** puts the first action on the control, and Setup shows its settings. An empty control also has buttons for the actions most people use on one like it.
- **Click a control, then an action** under **Actions**, the whole list by plugin.
- **Fill a page in one go** with **Ready-made**, on top of **Actions**: open Media, Streaming, Work or one of the apps (Discord, Teams, Zoom, Photoshop, Premiere Pro, DaVinci Resolve, PowerPoint, Visual Studio Code, web browsers) to see what goes on your device, then **Put these on this page**. Controls that already have an action keep it, actions the page already has are not added twice, and a page without room gets a new page next to it. **Undo** takes it off again. For an app, **New profile that opens with** the app makes a profile that comes up when you use it. The keys of an app press its standard keyboard shortcuts, so they only work while that app is in front, and not where you changed its shortcuts. **More, made by other people…** opens the [layouts people shared](profiles.md#sharing-with-everyone). On an empty page Media, Streaming and Work are buttons in the middle of the device.
- **Drag** an action from **Actions** onto a control. A control that already has one gets the new action, and a message offers **Undo**; a workflow gets it added. The actions stay open, so you can drag the next one.
- **Hold the action over a control that has one** for 3 seconds (a border fills around it) and Setup shows where it can go: **Press**, **Then**, **Press twice** or **Hold**. Drop it on one of them. See [Several actions on one control](multi-actions.md).
- **Side by side** (the button at the top right) keeps the actions open next to Setup, on a window that is wide enough. DeckHost remembers it, and the window's size and place, for the next time.
- **Drag a control onto another** to move its whole setup; the two swap when the other one is taken. Hold **Ctrl** to copy. **Hold it over** a control in use for 3 seconds and Setup shows what else can become of it there: the action runs from that control too, as the next step or for pressing twice or holding.
- **Drag a control onto a page in the list on the left** to move it to that page, **onto New page** there to make a page for it, **onto a Folder key** to move it into the folder, and **onto the folder's Back key or Back button** to move it out again. It lands on the same key there, or the first free one of the same kind; when there is none (a full folder), it stays where it was and a message under the device says why. Hold **Ctrl** to copy instead.
- **Hold a dragged control** on a page in the list, **New page**, a Folder key, or the Back key or button for 3 seconds (a border fills around it; Settings → Editing → **Hold to open while dragging** changes the wait) to open that page or folder, or add a page, and drop it on the exact key you want there.
- **Cut, copy and paste** a control with Ctrl+X, Ctrl+C and Ctrl+V (⌘ on macOS) or by right-clicking it; paste on any control, on another page or in a folder. A cut control stays where it is, faded, until you paste it (Esc cancels the cut), and one undo takes back the whole move. A copy keeps all its settings; a copied Folder key gets a copy of its folder, a cut one takes its folder along. **Delete** (or right-click → Delete) removes a control's action.
- **Drag a control off the device** to remove its action.
- **Double-click** a control to try it. The real action runs.

![Ready-made open in the actions: the Work setup with what it puts on the page, and the button that does it](images/ready-made.png)

### Getting around

Automations, Plugins and Settings open next to the list on the left; click a profile, page or folder to go back to your deck. What you open from there, such as one plugin, is a window over the page: close it with **✕**, **Esc**, your mouse's back button, or a click beside it, and the page is as you left it. **Esc** and the mouse's back button also leave a page, and a folder on the deck. (While the pointer is over a plugin's own settings page, that page gets the back button.)

### Search for anything

**Ctrl+K**, or the box at the top of the window, searches more than actions: your profiles, pages and folders, and DeckHost's own pages such as Settings and Plugins. The arrow keys choose, **Enter** opens and **Esc** closes. When nothing fits, the same words go to the plugin store or to [Ask DeckHost](ask-deckhost.md).

It also finds the **keys and knobs you set up**, on every profile, page and folder of all your devices: by their own text, by what they do ("mute"), or by what is in their settings, such as a program, a website or a hotkey. Add the name of a profile or page to narrow it down ("mute streaming"). **Enter** goes to the key, on its own page, and opens its Setup. Passwords and other hidden settings are never searched.

### Several controls at once

Select more than one control to move, copy, remove or style them together:

- **Ctrl+click** (⌘ on macOS) adds a control to the selection or takes it out.
- **Shift+click** selects everything between the control you clicked last and this one.
- **Drag a rectangle** around controls, starting beside them. **Ctrl+A** selects all of them.
- **Esc**, or a click beside the controls, goes back to one.

Then:

- **Drag** any of them to move them all: they keep their places around the one you drag, and actions that were in the way move to the places that come free. Hold **Ctrl** to copy. Dropping them on a page in the list, New page, a Folder key or the Back button moves them there. When they don't all fit, nothing moves and a message says why. Knobs and touch zones selected together with the key you drag stay where they are.
- **Ctrl+X, Ctrl+C, Ctrl+V and Delete** (and the right-click menu) work on all of them. Select where the first one goes and paste: they keep their shape, or fill the next controls in order when it doesn't fit. Copy a single control and select several to paste it on all of them.
- **Style them** in Setup on the right: text color, size, font and alignment, background, and picture fit. A field that isn't the same on all of them says **Different**, and only what you change goes to all of them; their texts, icons and settings stay their own.

Each of these is one undo step.

### With the keyboard

The device and the action list work without a mouse, and screen readers read each control as its name and action ("Key 3, Mute").

- **Tab** moves between the controls on the device and the actions in the list; a blue ring shows which has the focus.
- On a control: **Enter** opens its Setup, **Space** presses it, **+** and **−** turn a knob, **Delete** removes its action, the **arrow keys** go to the control next to it (with **Shift** they select it too, and **Ctrl+Space** adds or takes out the one with the focus), and the **menu key** (or Shift+F10) opens its menu.
- On an action: **Enter** puts it on the selected control.
- In the list on the left: **Enter** opens, **←** and **→** collapse and expand, **↑** and **↓** go to the next one, **F2** renames and **Delete** deletes.

## Setting up a control

Click a control. **Setup** opens on the right, and every change shows on the device right away; **Revert** puts back how the control was when you selected it.

**Light or dark:** Settings → Look → Theme (Dark, Light, or Same as the system).

**Title bar:** DeckHost's header is the window's title bar: drag it to move the window, double-click it to maximize. To have your system's bar above it instead, turn on Settings → Look and language → **Use the system's title bar**. On a Linux desktop without a compositor the system's bar is always there.

**Undo and redo** (the arrows in the header, or Ctrl+Z and Ctrl+Y; ⌘ on macOS) step back and forth through what you did to controls: drops, moves and swaps, removes and edits. Typing in a field counts as one step. Undo covers the controls of the device you're editing, and the profiles, pages and folders you delete. **Right-click** an arrow for the list of what you did, the newest first: click a line to undo (or redo) everything up to it.

- **What it does**: what a press, pressing twice and holding run, each with its steps and their settings ([Several actions on one control](multi-actions.md)). Some Stream Deck plugins bring their own settings page, shown under it. While it loads you see whose it is; when it takes long, **Open in browser** shows the same settings there. **Wider** gives the page more room, and on Windows a window it opens (to sign in, for example) works as in the Elgato app.
- **Display**: text (font, size, color, alignment), an icon (from your icon packs or Iconify's free sets), an image or animated GIF, and the background: transparent, a colored tile (on keys; readouts such as Counter and Clock have one too), or a color.
- **Light** (controls with an LED): its color when pressed, and its idle effect.

## Icons

**Choose…** next to Icon opens the icon picker: your installed icon packs (Stream Deck `.streamDeckIconPack` files, or any zip or folder of images) and a search of Iconify's free icon sets. Single-color icons follow the text color.
