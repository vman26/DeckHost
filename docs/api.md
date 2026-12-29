# Local API and AI control

Other programs on your computer can use DeckHost: scripts, home automation, and AI assistants such as ChatGPT, Claude or Gemini. They can look at your layouts, press keys, switch profiles, set variables, start workflows and, if you allow it, change what keys do.

## What you can do with it

| Who | For example |
|---|---|
| **An AI assistant** | "What does every key on this page do?", "Make a Streaming page with start, stop, mute and a clock", "Build a workflow that mutes my microphone and pauses the music when I press Ctrl+Alt+M", "Clear the bottom row" |
| **A script** | Show the status of your build on a key, switch profiles when a job starts, press a key every morning, save a picture of a key |
| **A webhook** | The doorbell, Home Assistant or a shortcut on your phone starts a workflow |

This page was made through the AI tools: seven keys and a workflow that starts from the key, a hotkey or a webhook.

![A deck with a clock, media keys, a microphone key, a Focus workflow, a counter and a build status](images/api-deck.png)

![The Focus workflow in the editor: three When nodes lead to Microphone Mute, a wait and Play / Pause](images/api-workflow.png)

## Give an app access

It is **off** until you turn it on in ☰ → DeckHost settings → **Local API and AI**. After that, still no app has access until you add it.

- **An AI app:** choose it under **Connect an AI app** and click **Connect**. That also turns the API on. DeckHost does its part and shows what is left to do, see [AI control](#ai-control).
- **A script or a webhook:** turn on **Let other apps on this computer control DeckHost**. Under **Add a script or a webhook**, type a name, choose what it may do and click **Add and make a key**. You see its key, and an example you can copy and try right away.

![Local API and AI: a connected AI app, and a script with its key and an example to try](images/api-apps.png)

| It may | What that allows |
|---|---|
| **Only call webhooks** | Starting workflows that wait for a [webhook](#webhooks). For other services and devices. |
| **Use the deck** | Looking, pressing keys, switching profiles, variables and webhooks. Pressing a key runs its action for real. |
| **Use it and change keys** | That, and putting actions and workflows on keys, moving and clearing keys, making, changing and deleting profiles and pages, undo and backups. This includes actions that start programs, so choose it only for apps you trust. |

The list shows every app with access and when it last used it. You can change what an app may do at any time, give it a **New key**, or **Remove** it; both work at once and don't affect the others. DeckHost's log names the app for everything it changed or pressed. Treat a key like a password.

## AI control

To ask without leaving DeckHost, use the [Ask DeckHost](ask-deckhost.md) panel. This part is for AI apps you already have, and works with the plan you have there (ChatGPT, Claude, GitHub Copilot, Google AI).

DeckHost has an MCP server (Model Context Protocol), which Codex, Claude, GitHub Copilot, Google Antigravity, Cursor, LM Studio and other assistants can use.

Choose your app under **Connect an AI app** in DeckHost settings → **Local API and AI**, or in the Ask DeckHost panel, and click **Connect**. DeckHost says **It works** once the app has connected. [What happens per app](ask-deckhost.md#with-a-plan-instead-of-a-key).

### Other AI apps

Choose **Another AI app** and click **Show me how**. DeckHost shows the text for the app's MCP configuration, and the command with its arguments for an app that asks for those. This text belongs in the app's settings; pasting it in a chat does nothing. If the file already has `mcpServers`, add only the `deckhost` part to it. Then close the app completely, start it again and ask for something.

| App | Where it goes |
|---|---|
| ChatGPT desktop app | Settings → MCP servers → Add server, with the command and arguments |
| GitHub Copilot desktop app | Customize → MCP, with the command and arguments |
| Google Antigravity desktop app | The file `~/.gemini/config/mcp_config.json` |
| Claude Desktop on Linux | Settings → Desktop app → Manage next to Extensions → Local MCP servers → Edit config (older layout: Settings → Developer → Edit Config) |

If you also have the terminal app of ChatGPT, GitHub Copilot or Antigravity, connect that one instead: the desktop app uses the same settings.

The command has the id of the app in DeckHost's list (`--mcp 2005f3a2`), not its key. It stays the same until you remove the app from the list.

### Good to know

DeckHost has to be running. The assistant must say it wants to replace a key that already does something, and changes to the device you are editing can be undone with Ctrl+Z. Some limits: it can't fill in passwords for you unless you type them to it, set up Stream Deck plugin actions that have a settings page of their own (it can place them and read their settings; you finish them in the editor), or make folders. It makes a backup of all profiles before it deletes a profile, page or folder.

What the assistant reads (names, settings, pictures of keys, variables) goes to the company behind it. Passwords and other secret settings are never given out.

If the tools stop working after a DeckHost update, restart the AI app: the update closed DeckHost's side of the connection.

When you build DeckHost yourself: an AI app that uses it keeps `DeckHost.App.exe` running, also after you close DeckHost, and then a build can't replace the file. Close the AI app completely first, on Windows also in the system tray.

## Webhooks

A workflow can start when another program opens an address.

1. In the [workflow editor](workflows.md#workflows-that-start-by-themselves), set the When node to **A webhook is called** and give it a name, such as `doorbell`.
2. In DeckHost settings → Local API and AI, add the app that will call it with **Only call webhooks**, click **Copy example**, and change `my-hook` in the address to that name.
3. Open the address from the other program, with POST or GET.

```sh
curl -X POST "http://127.0.0.1:9124/api/v1/webhooks/doorbell?key=KEY" -d "Front door"
```

The text sent along (the body, or `?text=` in the address) goes into the variable the When node names, up to 64 KB. To call webhooks from a phone or a smart home hub, turn on **Take webhooks from other devices on my network**. From there DeckHost only takes keys that may only call webhooks, and nothing but webhooks. On your network the address isn't encrypted: use it on a network you trust.

## Using the API from a script

Add the script to the list and send its key with every request, as `Authorization: Bearer <key>` or in the `X-DeckHost-Key` header. Bodies and answers are JSON; a refused request answers `{"error": "…"}` with what is wrong.

```sh
KEY=…
curl -H "Authorization: Bearer $KEY" http://127.0.0.1:9124/api/v1/devices
curl -H "Authorization: Bearer $KEY" -d '{"layout":"Streaming"}' http://127.0.0.1:9124/api/v1/devices/web.deck/show
```

### The page with every request

**See what the API can do** in DeckHost settings → Local API and AI opens `http://127.0.0.1:9124/docs` in your browser: every request with its fields, made with [Swagger UI](https://github.com/swagger-api/swagger-ui). Paste the key of a script from the list to open it.

Pick a device, a profile, page or folder, a key or knob and a variable at the top, by name: every request below gets their ids. **Execute** then sends the request with that key, and shows the `curl` command for it. To see what a key would do without running it, click **Test a control without running it** in the yellow box.

![The page: a warning that it works on your real deck, lists to pick a device, a page, a key and a variable, and the requests in groups](images/api-page.png)

It works on your real deck: trying a request that presses, sets or changes something really does it. Give the script **Use the deck** if you don't want to change keys by accident.

The page comes from DeckHost itself, so it works offline, and only this computer can open it. `GET /openapi.json` gives the same description as OpenAPI, for tools that make a client from it.

### All requests

| Request | What it does |
|---|---|
| `GET /api/v1` | DeckHost's version, and whether this app may change keys |
| `GET /openapi.json` | This API as an OpenAPI description |
| `GET /devices` | Devices with their controls, what each can do, and the layout shown |
| `POST /devices/{device}/show` `{"layout"}` | Shows a layout, by id or a profile by name |
| `POST /devices/{device}/controls/{control}/input` `{"input","times"}` | `press` (default), `hold`, `turn-left`, `turn-right`, `swipe-left`, `swipe-right` |
| `GET /devices/{device}/controls/{control}/picture` | What the control shows now, as a PNG |
| `GET /devices/{device}/controls/{control}/values` | What the control keeps now, such as a Counter's number, and its last error |
| `GET /layouts?device=` | Profiles, pages and folders |
| `GET /layouts/{layout}` | What each control does |
| `GET /actions?search=` | Actions with their settings |
| `POST /layouts/{layout}/controls/{control}/test` `{"input"}` | What the control would do, [without doing it](#trying-a-control-without-running-it) |
| `GET /workflow-nodes` | The kinds of workflow nodes, with their settings and outputs, and how to write expressions |
| `GET /workflow-runs?device=&control=&limit=` | The last steps workflows took, with the reason when something failed |
| `GET /shared-workflows` | Workflows that others call, and what uses them |
| `GET /icons?search=` | Icons for a control's look: installed ones and those of Iconify |
| `GET /variables` | Variables with their values and [scope](#variables) |
| `GET /variables/{name}/uses` | The nodes, actions and backgrounds that read or set a variable |
| `PUT /variables/{name}` `{"value"}` | Sets a variable of yours |
| `DELETE /variables/{name}` | Removes one; refused while something uses it, unless you add `?force=true` |
| `GET /backups` | Backups of all profiles |
| `POST /webhooks/{name}?key=` | Starts the workflows that wait for this webhook |

These need an app with **Use it and change keys**:

| Request | What it does |
|---|---|
| `PUT /layouts/{layout}/controls/{control}` | Puts an action or a workflow on a control, or changes its settings or look |
| `PATCH /layouts/{layout}/controls/{control}/workflow` | Changes [parts of a workflow](#changing-part-of-a-workflow) |
| `POST /layouts/{layout}/controls/{control}/move` `{"control","layout","copy","replace"}` | Moves a control's binding, or copies it. Two controls that both do something swap places |
| `DELETE /layouts/{layout}/controls/{control}` | Clears a control |
| `POST /layouts` `{"device","name"}` | Adds a profile |
| `POST /layouts/{layout}/pages` `{"name"}` | Adds a page to a profile |
| `PATCH /layouts/{layout}` `{"name","position"}` | Renames a profile, page or folder, or gives a profile or page another place (from 1) |
| `POST /layouts/{layout}/copy` `{"name"}` | Copies a profile with its pages and folders, or a page |
| `DELETE /layouts/{layout}` | Deletes a profile, page or folder, after making a backup |
| `POST /undo` `{"redo"}` | Takes the last change to a control back, on the device open in the editor |
| `POST /backups` | Makes a backup of all profiles |
| `POST /backups/{name}/restore` | Replaces all profiles with a backup, after backing up what is there now |

Show the result of a build on a key that has the **Show Variable** action with the variable `build`:

```sh
curl -X PUT -H "Authorization: Bearer $KEY" -d '{"value":"Passed"}' http://127.0.0.1:9124/api/v1/variables/build
```

An action on a key:

```json
{
  "action": "deckhost.plugin.builtin:builtin.counter",
  "settings": { "step": 5 },
  "text": "Score",
  "backgroundColor": "#1E293B"
}
```

Icons, pictures and text layout go in `look`; what you leave out there stays too:

```json
{
  "look": { "icon": "mdi:microphone-off", "textSize": 18, "bold": true, "textPosition": "bottom" }
}
```

The other fields are `image` (the full path of a picture on this computer), `imageFit`, `font`, `italic`, `textAlign`, `wrap`, `tileFrom`, `tileTo` and `tileCorners`.

What you leave out stays as it is while the action stays the same. A control that has a different action is only changed with `"replace": true`. Secret settings read as `(hidden)`; sending that back keeps them.

A workflow that counts when a webhook is called:

```json
{
  "workflow": {
    "nodes": [
      { "id": "when", "kind": "trigger", "settings": { "on": "webhook", "hook": "doorbell" } },
      { "id": "count", "kind": "action", "action": "deckhost.plugin.builtin:builtin.counter" }
    ],
    "links": [ { "from": "when", "to": "count" } ]
  }
}
```

The answer's `note` says so when a link was left out because it can't be.

### Changing part of a workflow

`PATCH …/workflow` leaves everything you don't name as it is. A node with an id the workflow has is changed, and only in the settings you give; a new id adds a node:

```json
{
  "nodes": [ { "id": "reset", "kind": "set-variable", "settings": { "name": "taps", "op": "set", "value": "0" } } ],
  "links": [ { "from": "count", "to": "reset" } ],
  "removeNodes": [ "old" ],
  "removeLinks": [ { "from": "when", "to": "count" } ]
}
```

### Trying a control without running it

`POST …/test` works out what an input would do and lists the actions that would run, the steps of a workflow and the variables it would change. Nothing happens for real, so it is safe for a key that shuts the computer down. Actions aren't run, so what they would bring back isn't known.

### Variables

A variable is `global`, or belongs to one `profile` (the workflows of one layout) or one `control`. The names of DeckHost's own, such as the app in front, have the scope `system` and can't be changed. For `PUT`, `DELETE` and `uses`, say which one you mean in the address; global is the default:

- `?scope=profile&layout={layout}`
- `?scope=control&device={device}&control={control}`

Other keys can use a **Counter**'s number when you fill in a variable at its setting **Keep the count in**.
