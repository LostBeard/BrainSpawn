See how fast a model should run before you download it.

- **Expected speed:** each chat model on the Models page now shows roughly how fast it should write on your device, for example "about 8 words a second, faster than you read". BrainSpawn works this out from the speed of your earlier answers. Before your first answer, it makes a rough guess based on your graphics card.
- **Measured speed:** models you've already used show how fast they actually were.
- **Sometimes no speed:** BrainSpawn doesn't show one if it can't make a reasonable estimate. That's the case for models that may not fit in memory and for "mixture of experts" models.
- **Correct sizes:** models you downloaded with another program, such as Ollama, now show their actual file size.

You can find the changes in earlier versions on the [releases page](https://github.com/LostBeard/BrainSpawn/releases).

BrainSpawn is still a preview and isn't signed yet, so Windows will warn you about an unknown app when you run the installer. Click *More info*, then *Run anyway*. If BrainSpawn is already installed, it updates itself without this warning.
