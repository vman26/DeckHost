# The editor

The main window is laid out like the Stream Deck app: the device at the top, the selected control's editor below it, and the actions on the right.

![The editor: a profile on the N4 Pro, the selected key's settings below and the actions grouped by plugin on the right](images/editor.png)

## Putting actions on controls

- **Drag** an action from the list onto a control. A control that already has one gets the new action; a Multi Action or workflow gets it added.
- **Drag a control onto another** to move its whole setup; the two swap when the other one is taken. Hold **Ctrl** to copy.
- **Drag a control onto a page button** (under the device) to move it to that page, **onto a Folder key** to move it into the folder, and **onto the folder's Back key or Back button** to move it out again. It lands on the same key there, or the first free one of the same kind; when there is none (a full folder), it stays where it was and a message above the page buttons says why. Hold **Ctrl** to copy instead.
- **Hold a dragged control** on a page button, a Folder key, the Back key or button, or **+** for 3 seconds (a border fills around it; DeckHost settings → Editing → **Hold to open while dragging** changes the wait) to open that page or folder, or add a page, and drop it on the exact key you want there.
- **Cut, copy and paste** a control with Ctrl+X, Ctrl+C and Ctrl+V (⌘ on macOS) or by right-clicking it; paste on any control, on another page or in a folder. A cut control stays where it is, faded, until you paste it (Esc cancels the cut), and one undo takes back the whole move. A copy keeps all its settings; a copied Folder key gets a copy of its folder, a cut one takes its folder along. **Delete** (or right-click → Delete) removes a control's action.
- **Drag a control off the device** to remove its action.
- **Double-click** a control to try it. The real action runs.

### Several controls at once

Select more than one control to move, copy, remove or style them together:

- **Ctrl+click** (⌘ on macOS) adds a control to the selection or takes it out.
- **Shift+click** selects everything between the control you clicked last and this one.
- **Drag a rectangle** around controls, starting beside them. **Ctrl+A** selects all of them.
- **Esc**, or a click beside the controls, goes back to one.

Then:

- **Drag** any of them to move them all: they keep their places around the one you drag, and actions that were in the way move to the places that come free. Hold **Ctrl** to copy. Dropping them on a page button, a Folder key or the Back button moves them there. When they don't all fit, nothing moves and a message says why. Knobs and touch zones selected together with the key you drag stay where they are.
- **Ctrl+X, Ctrl+C, Ctrl+V and Delete** (and the right-click menu) work on all of them. Select where the first one goes and paste: they keep their shape, or fill the next controls in order when it doesn't fit. Copy a single control and select several to paste it on all of them.
- **Style them** in the editor below the device: text color, size, font and alignment, background, and picture fit. A field that isn't the same on all of them says **Different**, and only what you change goes to all of them; their texts, icons and settings stay their own.

Each of these is one undo step.

### With the keyboard

The device and the action list work without a mouse, and screen readers read each control as its name and action ("Key 3, Mute").

- **Tab** moves between the controls on the device and the actions in the list; a blue ring shows which has the focus.
- On a control: **Enter** opens its editor, **Space** presses it, **+** and **−** turn a knob, **Delete** removes its action, the **arrow keys** go to the control next to it (with **Shift** they select it too, and **Ctrl+Space** adds or takes out the one with the focus), and the **menu key** (or Shift+F10) opens its menu.
- On an action: **Enter** puts it on the selected control.

## Setting up a control

Click a control. Its editor opens below the device, and every change shows on the device right away; **Revert** puts back how the control was when you selected it.

**Light or dark:** DeckHost settings → Look → Theme (Dark, Light, or Same as the system).

**Undo and redo** (the arrows in the header, or Ctrl+Z and Ctrl+Y; ⌘ on macOS) step back and forth through what you did to controls: drops, moves and swaps, removes and edits. Typing in a field counts as one step. Undo covers the controls of the device you're editing; profiles and pages are changed on their own pages.

- **Action**: its settings. Some Stream Deck plugins bring their own settings page, shown next to the editor.
- **Display**: text (font, size, color, alignment), an icon (from your icon packs or Iconify's free sets), an image or animated GIF, and the background: transparent, the action's colored tile, or a color.
- **Light** (controls with an LED): its color when pressed, and its idle effect.

## Icons

**Choose…** next to Icon opens the icon picker: your installed icon packs (Stream Deck `.streamDeckIconPack` files, or any zip or folder of images) and a search of Iconify's free icon sets. Single-color icons follow the text color.
