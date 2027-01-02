BrainSpawn 0.5.1 fixes one problem in the desktop app.

- **Your Qwen 4 from Unsloth is used again:** if you already had our recommended Qwen 4 from Unsloth or Hugging Face on your computer, BrainSpawn didn't show it and offered to download all 37.5 GB again. Now it uses the file you have. Other programs that use BrainSpawn see the model as `hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q4_K_XL`.

Coming from 0.4.0 or earlier? Everything else that's new is in the [notes for 0.5.0](https://github.com/LostBeard/BrainSpawn/releases/tag/v0.5.0).

**Known problems**

- On an iPhone, the page can freeze if you open BrainSpawn's address again in the same tab and use a model that only just fits. Reloading the page instead avoids this.
- On the website, looking for a newer version of a large model may not finish. The model itself keeps working.

**A license to know about**

One library in BrainSpawn has a condition of its own. The license of SIPSorcery, which connects the desktop app to your other devices, doesn't allow use or distribution inside Israel and the Occupied Territories. We are replacing it with our own code under the MIT license.

You can find the changes in earlier versions on the [releases page](https://github.com/LostBeard/BrainSpawn/releases).

BrainSpawn is still a preview and isn't signed yet, so Windows will warn you about an unknown app when you run the installer. Click *More info*, then *Run anyway*. If BrainSpawn is already installed, it updates itself without this warning.
