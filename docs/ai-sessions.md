# AI sessions

See on your deck what your AI coding agents are doing, and answer what they ask for.

Install **AI Sessions** from the store, or its package with **Install plugin…** ([Plugins and the store](plugins.md)).

![AI Sessions keys: a Codex session that needs you, a finished Claude Code session, and Allow and Deny showing the command](images/ai-sessions.png)

| App | Status on a key | Allow and Deny | New session |
| --- | --- | --- | --- |
| Claude Code (terminal, IDE, desktop app) | Working, needs you, finished | Yes | Yes |
| Codex | Working, needs you, finished | Yes | Yes |
| GitHub Copilot CLI | Working, needs you, finished | No | No |
| Cursor | Working, finished | No | No |
| Google Antigravity | Working, finished | No | No |

Ordinary chats (claude.ai, ChatGPT, the Gemini app) and sessions that run in the cloud don't report what they do, so they don't show.

## Connect your apps

1. Put **Connect AI Apps** on a key. Its page shows in the editor; pressing the key opens it in your browser.
2. Click **Connect** next to an app. **What is added** shows the hooks and the file they go in.
3. Put **AI Session** on another key.
4. Start a new session in the app and ask it something: the key shows **Working** and then **Finished**. Restart sessions that were already open. Codex asks you to review the new hooks when it starts: choose to trust them.

This only shows sessions. To let an AI app change your deck, connect it in DeckHost settings → **Local API and AI**.

**Disconnect** takes the hooks out again and leaves the rest of the file as it was. Do that before you uninstall the plugin.

## Keys

- **AI Session**: one session with its app, project folder and state. Put several next to each other: they share out your sessions, the ones that need you first. With a **Project folder**, the key stays on that project. Press it to mark a finished session as seen (a Codex session opens in the ChatGPT desktop app); hold it to take the session off the deck.
- **Needs You**: how many sessions wait for you. Press to step through them.
- **Allow** and **Deny**: show what Claude Code or Codex wants to do and answer that one request.
- **New AI Session**: opens Claude Code or Codex in its desktop app with your folder and prompt filled in. You send it yourself.

Workflows can use the variables `ai waiting`, `ai working` and `ai finished` (the number of sessions) once one of the keys was in view.

## Allow and Deny

- **Allow** works once the whole request was in view on that key. A long command is shown in parts, one after the other. One that is too long for a key can only be allowed in the app.
- For a file change, the key shows which file, not what changes in it.
- Claude Code shows its own question at the same time and takes the first answer.
- Codex shows its own question only after the deck had its time (**Codex waits for the deck**, 20 seconds), and right away when no Allow or Deny key is in view.
- When you allow something in the app itself, the deck notices once that command is done.
- Copilot CLI runs its permission hook for every tool, also when it wouldn't ask you, and Cursor and Antigravity only offer a check of every command. An Allow key could then approve things you were never asked about, so for these apps the deck only shows the status.

## What it does on your computer

The hooks run a small script (`ai-sessions` in DeckHost's data folder) that passes the report to DeckHost with `curl`, on this computer only and with a key that changes at every start. DeckHost keeps the project folder, the state and an open request in memory; it doesn't store or log prompts and answers. Before changing an app's settings file it puts a copy in `ai-sessions/backups`. Without DeckHost running, the script does nothing.
