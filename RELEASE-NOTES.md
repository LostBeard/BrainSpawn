Qwen 4 and Gemma 4 are on the recommended list, every model has its own settings, and the model search can be sorted and filtered.

- **Qwen 4 and Gemma 4, one click away.** The *Models* page now recommends Qwen 4 35B-A3B in two versions and Gemma 4 E4B, in the desktop app and in the browser. Qwen 4 is a large download (27.7 or 36.6 GB) and needs a lot of regular memory. In the browser it works but is still slow, so use the desktop app for it if you can. A faster version for the browser is on its way.
- **Settings for each model.** The new button beside a downloaded model lets you choose how long its chats can get, how precise its chat memory (KV cache) is, how much graphics memory its experts may use, and whether it predicts several words at once. Everything is on automatic until you change it. In the desktop app only, for now.
- **Sort and filter the model search.** Sort by downloads, likes, last update, size or name. Show only models that need a certain amount of memory, belong to a family such as Qwen3 or Gemma, come from a certain maker, or can handle long chats.
- **Choose a version.** The button that shows the different sizes (quantizations) of a model now says what it does.
- **No more guessing in the browser.** BrainSpawn no longer assumes how much graphics memory your browser can use. It tells you what a model needs and lets you try it.
- **Fixed:** after changing the chat length, a very large model such as Qwen 4 sometimes wrote much more slowly until BrainSpawn was restarted.
- **Deleting large models:** in the browser, BrainSpawn now unloads a model before it deletes it. It also asks first if the model is 1 GB or larger.

You can find the changes in earlier versions on the [releases page](https://github.com/LostBeard/BrainSpawn/releases).

BrainSpawn is still a preview and isn't signed yet, so Windows will warn you about an unknown app when you run the installer. Click *More info*, then *Run anyway*. If BrainSpawn is already installed, it updates itself without this warning.
