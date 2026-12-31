# Several actions on one control

A key can do more than one thing. **What it does** in Setup is one list with a row for each way you use the key:

- **Press**: what a press runs.
- **Press twice**: what two quick presses run.
- **Hold**: what holding the key down runs.

On a knob the first row is **Turn or press**, since the same action handles both.

For conditions, loops and branches, use a [workflow](workflows.md).

## Adding an action

- **Add a step** or **Add an action** in a row opens the search; the action you choose goes in that row. **Show all actions** there has the whole list.
- Or drag an action from **Actions** and **hold it over the key** for 3 seconds. Setup then shows the places it can go: **Press** (replaces what a press does), **Then** (runs after it), **Press twice** and **Hold**. Drop it on one. Dropping it on the key itself replaces everything the key did, and a message offers **Undo**.
- Or drag a **key of your deck** and hold it over another one: **Switch places**, or run it from that key under **Press**, **Press twice** or **Hold**. It leaves its own key, unless you hold **Ctrl** when you let go.

## Steps

A row can have several steps, which run in order. Click a step to see its settings. Drag **⠿** to put it at another place or in another row, or use **⋯** next to it. Point between two steps and choose **Set delay** to let the second one wait (also in its **⋯** menu); the device keeps working meanwhile. A Stream Deck plugin's step has **Plugin settings…** for the plugin's own page, and each step has settings of its own, also when the same action is there twice.

## Actions that do two things

Some actions can do more than one thing. Under **What it does** in the step you choose which:

- **Timer**: start or pause, or reset.
- **Counter**: count, or back to zero.
- **Launch App**: start the app, or close it.

Each works under **Press**, **Press twice** and **Hold**. A new Timer or Counter comes with both: a press starts or counts, and holding resets. Remove or change either one as you like; a Timer you add under **Hold** later is the reset again. The reset uses the settings of the Timer it belongs to, so you set those once.

**Launch App** under **Hold** on a key that starts an app closes that app; you only choose a program there to close another one.

## Taking turns

With two steps or more under Press you can choose **Take turns** instead of **Same every time**: the first press runs the first set, the next press the second, and so on. Made for pairs such as mute and unmute. Each set can show its own title.

## When a press runs

A press runs at once. When the key also has something under **Hold**, it runs when you let go; with something under **Press twice** it runs a moment after that, to see whether a second press follows. Setup says so below the list.

## Actions that work alone

**Folder** and **Back** can't share a key with other actions. Neither can **App Volume** when it fills itself or shows volume keys next to it; set to anything else, it can be a step like any other action.

## Multi Action, Multi Action Switch and Key Logic

These were actions of their own before 0.2.0. Your keys with them work as they did, and so do the ones in Stream Deck profiles you import: they open in the same list.

## Turning it into a workflow

**Open as workflow** below the list makes a workflow that does exactly the same, which you can then extend. **Undo** takes it back.
