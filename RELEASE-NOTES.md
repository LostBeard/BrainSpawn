This version closes a security hole: a model file made for that purpose, downloaded with another program, could make BrainSpawn crash or hang when it looked at it. Such files are refused now. If you have BrainSpawn 0.2.0, it updates itself.

BrainSpawn can chat now.

- **Chat** with small models that run on your own device. A model is downloaded once, after you agree. In the browser it runs on WebGPU, in the desktop app on CUDA, OpenCL or the processor.
- **Other programs can use the desktop's models**: those made for Ollama, OpenAI or Claude, on the same computer, at `http://127.0.0.1:11434`. Settings has a switch and the port. If Ollama is running there, BrainSpawn says so and you can choose another port.
- **Models** page: what fits your device, what is downloaded, delete.
- **Models you already have**: those that Ollama, LM Studio or Hugging Face's tools have downloaded are on the Models page as well, and are used where they are. BrainSpawn never changes or deletes them.
- **Longest chat** in Settings: how much of a chat a model sees, by itself as much as your graphics card has room for.
- **Folder for models** in Settings: keep them on another drive. The ones you have are moved there.

The models offered now have 0.4 to 2.5 GB. Small models make things up, so check what matters.

BrainSpawn is still a preview, and not signed yet, so Windows warns that it does not know the installer: choose *More info*, then *Run anyway*. An installed copy updates itself without that warning.
