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

AI companies keep an API key and a plan such as ChatGPT Plus or Claude Pro apart, and a plan works in their own apps. So you ask there, and your deck changes in DeckHost. Under **No API key, but a plan such as ChatGPT or Claude?**, choose the app and click **Connect**. DeckHost turns on its [local API](api.md), lets that app use your deck and change keys, does what it can in the app itself, and shows the steps that are left. As soon as the app has connected, the panel says **It works**. The same is in DeckHost settings → **Local API and AI**.

| In the list | What DeckHost does | What you do |
|---|---|---|
| ChatGPT ([Codex](https://developers.openai.com/codex/cli/)), Claude Pro or Max ([Claude Code](https://code.claude.com/docs/en/setup)), GitHub Copilot ([Copilot CLI](https://docs.github.com/en/copilot/how-tos/copilot-cli/install-copilot-cli)), Google AI ([Antigravity CLI](https://antigravity.google/docs/cli/install)) | Adds itself to the app and opens it in a terminal | Sign in there the first time, and ask |
| Claude ([Claude Desktop](https://claude.com/download)), on Windows and macOS | Makes an extension for it and opens Claude | [Install the extension](#claude-desktop) once |
| [Cursor](https://cursor.com/downloads) | Adds itself to Cursor's MCP servers; the file from before stays next to it | Restart Cursor, and ask |
| [LM Studio](https://lmstudio.ai/download) and **Another AI app** | Shows what to add there, ready to copy | Follow the steps |

The apps in a terminal are different programs from the desktop apps with nearly the same names. If you only have the desktop app of ChatGPT, GitHub Copilot or Antigravity, see [Other AI apps](api.md#other-ai-apps).

#### Claude Desktop

Claude Desktop takes DeckHost as an extension, which only you can install. You need to be signed in there.

1. Choose **Claude (Claude Desktop)** and click **Connect Claude Desktop**. Claude opens, and DeckHost copies where the extension is.
2. In Claude, open **Settings → Desktop app** and click **Manage** next to **Extensions**. If your Settings has no
   **Desktop app**, open **Extensions** there. Then click **Advanced settings** and **Install Extension…**.
3. Claude asks for a file. On Windows, paste (Ctrl+V) in the box **File name** and press Enter. On a Mac, press ⌘⇧G, paste (⌘V) and press Enter twice.
4. Click **Install** and confirm. Claude may say that the extension isn't verified: DeckHost made it on your computer, and it only starts DeckHost.
5. DeckHost now says **It works**, and its button becomes **Open Claude Desktop**: that opens a new chat with a question filled in.

**After a DeckHost update**, quit Claude completely (on Windows also from the tray, on a Mac with ⌘Q) and open it again: it then gets DeckHost's new tools. You don't need to install the extension again, also not when DeckHost moved to another folder; start DeckHost there once.

**If you build DeckHost yourself on Windows:** AI apps start a small copy of DeckHost from `%AppData%\DeckHost\mcp`, so your build folder stays free while they are open. The copy starts the DeckHost you ran last when the app asks something, and closes it 10 seconds after the last question. An app that you connected before DeckHost did this needs **Set up again** once; Claude Desktop doesn't.

Don't double-click the extension or drop it on Claude's window: some versions of Claude for Windows then attach it to a chat instead of installing it. If you find **Extensions** in neither place, your organization may have turned them off. If you removed the extension from Claude and want it back, click **Set up again**.

The list of changes and the **Undo** button below are only in the panel; Ctrl+Z in DeckHost works for both. To take the access back, remove the app in DeckHost settings → **Local API and AI**. Other AI apps work too, see [Other AI apps](api.md#other-ai-apps).

## What it may do

It can look at your layouts, put actions, texts, icons, colors and workflows on controls, change part of a workflow, move, copy, swap or clear controls, and make, rename, reorder, copy or delete profiles and pages. It can also tell what a key would do without running it, and find what uses a variable before removing it.

- **Every change is listed** above the answer, and **Undo** under the answer takes them all back. Something you changed yourself in the meantime stays as you made it. Ctrl+Z works for changes to controls too. A deleted profile, page or folder comes back from the backup that DeckHost makes first (**Profiles** → backups).
- **It asks you first** before it presses a key for real, sets or deletes a variable, deletes a profile, page or folder, restores a backup, undoes a change, or puts something on a control that runs a program, opens a file or address, types, or starts by itself. You see exactly what would run.
- **Stop** ends an answer half way. What it already changed stays, with the Undo button.

It can rename or delete a folder, but not make or copy one. It can read the settings of a Stream Deck plugin's key but not change them, and it can't fill in passwords: do both in the editor yourself.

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
| Waiting for the app, and nothing happens | Do the steps that are shown, and ask the app something: some start DeckHost only then. DeckHost has to be open |
| … isn't installed | Get the app with the link next to the button, then try again. An installation inside WSL isn't found |
| Nothing answers at the address | Start Ollama, LM Studio or your own server |
| The local model couldn't take the request | Pick a model that can use tools, and set a longer context length |
