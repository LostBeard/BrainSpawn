# Notes for the version after 0.5.0 (draft)

Goes into RELEASE-NOTES.md when the version is raised. Add a line with each finished feature, and check every sentence in the app before the release.

**Online models**

- **Use models that run somewhere else:** at a company you have an account with, or in another program such as LM Studio or vLLM. Add a provider on the Models page and choose the models you want. It works with Anthropic and with every provider that has an OpenAI-compatible API. While you use such a model, the chat shows where your words are sent. Your own models stay the default, and BrainSpawn never switches to an online one by itself.

**The website**

- **Use models you already have:** choose the folder of Ollama, Unsloth or LM Studio, or any other model files, in Chrome or Edge. They are read where they are, without a download or a copy. (Still on the test branch.)

- **Install it as an app:** BrainSpawn gets its own window and icon. The button is in Settings, and on an iPhone it's Share, then Add to Home Screen.
- **The screen stays on** while a model is downloaded, or while BrainSpawn answers or makes something. A phone that shares its models with your hive can keep its screen on all the time if you want it to.
- **Recordings and videos in a chat:** add one like any other file and ask about what is said in it. BrainSpawn writes it down on your device first.
- **Search long files by meaning:** ask "Can I keep a dog?" and find "Animals are not allowed". Switch it on in Settings. It needs a small model (46 MB) and understands English only; files in other languages are searched by their words, as before.
- **Correct a transcription:** on the Transcribe page, change any line, or replace a name that was misheard everywhere at once. Then save it as subtitles, or translate them.
- **Conversations with a voice for each person:** on the Create page, begin each line with a name ("Ann: Good morning!"), and everyone speaks with their own voice. A chat model can write the conversation for you from a topic or a text. You can give people in it your own recorded voice, too.
- **You decide which websites models can open:** in the desktop app, under Tools, list the websites the web reader can open, or the ones it can't.
- **Pictures from tool servers (MCP):** when a tool sends a picture or a file, such as a screenshot, you see it in the answer and can save it.
- **Token limits for other devices:** in the desktop app, each key for a device on your network can have a limit for each day, week or month.
- **Qwen 4 from Unsloth is found again:** if you already had our recommended Qwen 4 in Unsloth or the Hugging Face folder, the desktop app didn't show it and offered to download it again (0.3.9 to 0.5.0). Other programs now see it under the name `hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q4_K_XL`.
- **Check for updates** works for large models, too, and always says what it found.
- **Phones without WebGPU:** the Models page says why models can't run there. A download that fails there no longer fails silently.

**Long chats**

- **Switch between long chats without waiting:** the desktop app saves what the model has read of a chat while you use another one, so it doesn't have to read everything again when you go back. This takes up to 8 GB on your disk, or 16 GB if there is plenty of room. It's deleted when you delete the chat and when you quit BrainSpawn, unless you choose to keep it in Settings. Temporary chats are never saved. (Still only on the branch try-meanings.)
- **Half the memory for long chats:** in a model's settings, "Chat memory" can now be 8-bit. It takes about half as much memory as 16-bit, which leaves more room on your graphics card for the model. (Still only on the branch try-meanings.)

## Open before the release

- Final versions of SpawnDev.AI (1.8.3-local.8), SpawnDev.ILGPU.ML (5.8.91-local.7) and SpawnJS (3.0.26-local.2). Only on the branch try-meanings so far.
- Opening the website without internet: TJ decides about the service worker (PLANS.md).
- Known problems of 0.5.0 that stay: see RELEASE-NOTES.md, and add: Chrome can't use WebGPU on some phones, for example a Galaxy S24 with Samsung's own chip (Xclipse 940, Android 14, tried on 01-02).
