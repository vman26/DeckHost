# Ask DeckHost

Say what you want, and DeckHost sets it up: "Put media controls on the empty keys", "Make a page with a clock, a timer and a counter", "What does key 5 do?". You stay in DeckHost and see each change on the device picture as it happens.

![The Ask DeckHost panel next to the device: a question, the changes it made, the answer and an Undo button](images/ask-deckhost.png)

Click the chat button at the top right of the window. The panel takes the place of the action list; click it again to get the list back.

## Choose which AI answers

DeckHost has no AI of its own. The first time, you choose one:

| | What you need | Cost |
|---|---|---|
| **An AI service** | An API key of [Claude](https://platform.claude.com/settings/keys), [DeepSeek](https://platform.deepseek.com/api_keys), [Google Gemini](https://aistudio.google.com/apikey), [Grok](https://console.x.ai), [Mistral](https://console.mistral.ai/api-keys), [OpenAI](https://platform.openai.com/api-keys) or [OpenRouter](https://openrouter.ai/settings/keys) | You pay that company for what you use; some have a free part |
| **A model on your computer** | [Ollama](https://ollama.com), [LM Studio](https://lmstudio.ai), llama.cpp or another server like them, with a model that can use tools | Free |
| **Another service** | The address of any service or company server with the OpenAI Chat Completions API and tools | Up to that service |
| **A plan you already have** (ChatGPT, Claude, GitHub Copilot, Google AI) | The company's own app, see [below](#with-a-plan-instead-of-a-key) | Counts toward your plan |

Your questions go to the service you choose, and nowhere else.

**For a service**, pick it in the list, paste the key and click **Connect**. DeckHost checks the key and suggests a model. **Find models** lists the others your key can use; larger ones give better results, smaller ones cost less. Claude Opus 5.6 needs an account that lets Anthropic keep requests for 30 days, which is the normal setting.

**For a local model**, start its server, fill in the address and click **Connect**. Set its context length to at least 16,000 tokens; Ollama's own default can be lower. Without a fast graphics card it can take minutes per answer, and small models make more mistakes.

**Connection** in the panel changes this later. DeckHost remembers the key of each service, so you can switch between them. **Remove connection** deletes all keys from your computer.

### With a plan instead of a key

AI companies keep an API key and a plan such as ChatGPT Plus or Claude Pro apart, and a plan works in their own apps. So you ask there, and your deck changes in DeckHost. Under **No API key, but a plan?**, choose yours and click **Open**:

| Plan | App |
|---|---|
| ChatGPT | [Codex](https://developers.openai.com/codex/cli/) |
| Claude | [Claude Desktop](https://claude.com/download), on Windows and macOS |
| Claude Pro or Max | [Claude Code](https://code.claude.com/docs/en/setup) |
| GitHub Copilot | [Copilot CLI](https://docs.github.com/en/copilot/how-tos/copilot-cli/install-copilot-cli) |
| Google AI | [Antigravity CLI](https://antigravity.google/docs/cli/install) |

Except for Claude Desktop, these run in a terminal, and they are different programs from the desktop apps with nearly the same names. If you only have the desktop app, see [below](#desktop-apps).

For an app in a terminal, DeckHost then:

1. turns on its [local API](api.md) and adds the app to the list of apps, allowed to use your deck and change keys;
2. adds DeckHost to the app, for all your folders;
3. opens the app in a terminal. The first time, you sign in there with your account. Then ask for something, such as "Use DeckHost to tell me what is on my deck".

#### Desktop apps

**Claude Desktop** takes DeckHost as an extension. You need to be signed in to claude.ai there.

1. Choose **Claude (Claude Desktop)** and click **Open Claude Desktop**. DeckHost turns on its local API, adds Claude Desktop to the list of apps, and Claude shows the DeckHost extension.
2. Click **Install** there. Claude may warn that the extension isn't verified: DeckHost made it on your computer, and it only starts DeckHost.
3. Click **Open Claude Desktop** again. A new chat opens with a question filled in. From then on you can also open Claude yourself and ask.

If Claude doesn't show the extension, open Settings → Extensions in Claude (or Settings → Desktop app → **Manage** next to Extensions) and drag in the file `deckhost.mcpb` from DeckHost's data folder (`%AppData%\DeckHost` or `~/Library/Application Support/DeckHost`). Without **Extensions** in the settings, your organization has turned them off. If you removed the extension from Claude and want it back, first remove Claude Desktop in DeckHost settings → **Local API and AI**, then start again at step 1.

For the **ChatGPT**, **GitHub Copilot** and **Antigravity** desktop apps, and for Claude Desktop on Linux, add DeckHost [by hand](api.md#ai-control). If you have the terminal app too, let the panel connect that one: the desktop app uses the same settings.

The list of changes and the **Undo** button below are only in the panel; Ctrl+Z in DeckHost works for both. To take the access back, remove the app in DeckHost settings → **Local API and AI**. Other AI apps work too, see [AI control](api.md#ai-control).

## What it may do

It can look at your layouts, put actions, texts, colors and workflows on controls, clear them, and make profiles and pages.

- **Every change is listed** above the answer, and **Undo** under the answer takes them all back. Something you changed yourself in the meantime stays as you made it. Ctrl+Z works too.
- **It asks you first** before it presses a key for real, sets a variable, or puts something on a control that runs a program, opens a file or address, types, or starts by itself. You see exactly what would run.
- **Stop** ends an answer half way. What it already changed stays, with the Undo button.

It can't change folders, fill in passwords (type those in the editor yourself), or finish Stream Deck plugin actions that have a settings page of their own.

An AI can be wrong. Look at the result before you rely on it.

## What it sees

With a question go the profile and control you are looking at. While it answers, the AI can also read names, texts, settings, variables and, with Claude and OpenAI, key pictures. Passwords and other secret settings are never sent. The chat isn't saved: it is gone when you click **New chat** or close DeckHost.

Your API keys are in `assistant.json` in DeckHost's data folder. Only your user account can read it, and on Windows the keys are encrypted. They aren't part of support bundles or exported profiles.

## If it doesn't work

| It says | Do this |
|---|---|
| … doesn't accept this API key | Check the key under **Connection**, or make a new one |
| Your … account reached a limit or has no credit | Wait, or check your credit and limits on the service's website. A plan such as ChatGPT Plus gives no credit for the API |
| This API key can't use this model | Click **Find models** under **Connection** and pick another |
| … isn't installed | Get the app with the link next to the button, then try again. An installation inside WSL isn't found |
| Nothing answers at the address | Start Ollama, LM Studio or your own server |
| The local model couldn't take the request | Pick a model that can use tools, and set a longer context length |
