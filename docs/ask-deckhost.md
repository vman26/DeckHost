# Ask DeckHost

Say what you want, and DeckHost sets it up: "Put media controls on the empty keys", "Make a page with a clock, a timer and a counter", "What does key 5 do?". You stay in DeckHost and see each change on the device picture as it happens.

![The Ask DeckHost panel next to the device: a question, the changes it made, the answer and an Undo button](images/ask-deckhost.png)

Click the chat button at the top right of the window. The panel takes the place of the action list; click it again to get the list back.

## Choose which AI answers

DeckHost has no AI of its own. The first time, you choose one:

| | What you need | Cost | Where your questions go |
|---|---|---|---|
| **Claude, with your API key** | A key from the [Claude Console](https://platform.claude.com/settings/keys) | You pay Anthropic for what you use | Anthropic |
| **A model on your computer** | [Ollama](https://ollama.com), [LM Studio](https://lmstudio.ai) or llama.cpp, with a model that can use tools | Free | The server you fill in, normally your own computer |
| **Your Claude plan** (Pro, Max), in Claude Code | [Claude Code](https://code.claude.com/docs/en/setup) on this computer | Counts toward your plan | Anthropic |

### With Claude Pro or Max

Anthropic doesn't let other apps use those plans, so you ask in Claude Code instead, and your deck changes in DeckHost. Click **Open in Claude** in the panel. It:

1. turns on DeckHost's [local API](api.md) and adds **Claude Code** to the list of apps, allowed to use your deck and change keys;
2. adds DeckHost to your Claude Code, for all your folders;
3. opens Claude Code in a terminal. The first time, you sign in there with your Claude account. After that, a first question is already filled in; press Enter to send it.

Claude Code asks you before it uses a DeckHost tool. The list of changes and the **Undo** button below are only in the panel; Ctrl+Z in DeckHost works for both. To take the access back, remove Claude Code in DeckHost settings → **Local API and AI**. For Claude Desktop and other AI apps, see [AI control](api.md#ai-control).

### In the panel

**For Claude**, paste the key, choose a model and click **Connect**. Opus gives the best results; Sonnet and Haiku cost less. Opus 5.6 needs an account that lets Anthropic keep requests for 30 days, which is the normal setting.

**For a local model**, start its server, fill in the address, click **Find models**, pick one and click **Connect**. Set its context length to at least 16,000 tokens; Ollama's own default can be lower. Without a fast graphics card it can take minutes per answer, and small models make more mistakes.

**Connection** in the panel changes this later. **Remove connection** there deletes the key from your computer.

## What it may do

It can look at your layouts, put actions, texts, colors and workflows on controls, clear them, and make profiles and pages.

- **Every change is listed** above the answer, and **Undo** under the answer takes them all back. Something you changed yourself in the meantime stays as you made it. Ctrl+Z works too.
- **It asks you first** before it presses a key for real, sets a variable, or puts something on a control that runs a program, opens a file or address, types, or starts by itself. You see exactly what would run.
- **Stop** ends an answer half way. What it already changed stays, with the Undo button.

It can't change folders, fill in passwords (type those in the editor yourself), or finish Stream Deck plugin actions that have a settings page of their own.

An AI can be wrong. Look at the result before you rely on it.

## What it sees

With a question go the profile and control you are looking at. While it answers, the AI can also read names, texts, settings, variables and, with Claude, key pictures. Passwords and other secret settings are never sent. The chat isn't saved: it is gone when you click **New chat** or close DeckHost.

Your API key is in `assistant.json` in DeckHost's data folder. Only your user account can read it, and on Windows it is encrypted. It isn't part of support bundles or exported profiles.

## If it doesn't work

| It says | Do this |
|---|---|
| Claude doesn't accept this API key | Check the key under **Connection**, or make a new one |
| Your Claude account reached a limit | Wait, or check your credit and limits in the Claude Console |
| Claude Code isn't installed | [Install it](https://code.claude.com/docs/en/setup), then click **Open in Claude** again. An installation inside WSL isn't found |
| Nothing answers at the address | Start Ollama, LM Studio or your own server |
| The local model couldn't take the request | Pick a model that can use tools, and set a longer context length |
