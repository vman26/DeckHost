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
| **The Claude app**, not this panel | Claude Desktop or Claude Code | Counts toward your Claude plan | Anthropic |

**Do you have Claude Pro or Max?** Anthropic doesn't let other apps use those plans, so this panel can't. The Claude app can do the same things to your deck: [connect it to DeckHost](api.md#ai-control) and ask there.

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
| Nothing answers at the address | Start Ollama, LM Studio or your own server |
| The local model couldn't take the request | Pick a model that can use tools, and set a longer context length |
