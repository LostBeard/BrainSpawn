Try Dory 2.0, a new chat model for PCs with a strong graphics card.

- **Dory 2.0 4B** is now one of the recommended models. It can think before it answers, and it can use tools. In our test on a GeForce RTX 2060 it answered all eight questions correctly, just like Qwen3 4B. It writes more slowly, and it sometimes thinks for several minutes, but you can turn thinking off. It only knows English.
- **More model files work:** BrainSpawn can now read files that were compressed to 2 bits.
- **Line breaks:** when a model starts a new line, the chat now shows a new line.
- **Formulas** with spaces inside the dollar signs, such as `$ x + 1 $`, are now drawn as formulas.
- **Fixed:** if you opened another chat while an assistant was still answering, the tools it had used could show up in that chat.
- **Fixed:** for some models on Hugging Face, such as Gemma 4 by unsloth, BrainSpawn recommended a small helper file that can't chat. Such files are no longer listed.
- **Clearer wording** on the Train page.

You can find the changes in earlier versions on the [releases page](https://github.com/LostBeard/BrainSpawn/releases).

BrainSpawn is still a preview and isn't signed yet, so Windows will warn you about an unknown app when you run the installer. Click *More info*, then *Run anyway*. If BrainSpawn is already installed, it updates itself without this warning.
