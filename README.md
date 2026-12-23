# BrainSpawn

Run, serve, train and share AI models on your own devices. One app, in a browser tab or on the desktop.

> **Status: just started.** [brain.spawndev.com](https://brain.spawndev.com) has the empty app and a [device check](https://brain.spawndev.com/#/device) that shows what a phone, tablet,
> headset or PC can do for it. There is no chat and nothing to install yet. The plan is in [Plans/PLAN-BrainSpawn.md](Plans/PLAN-BrainSpawn.md).

What it will be:

- **Chat** with local models, in the browser on WebGPU or natively on CUDA and OpenCL.
- **Assistants** with their own persona, voice, tools and memory.
- **An AI server** other apps can use: Ollama, OpenAI and Anthropic compatible, plus MCP.
- **Create** images, video and speech.
- **Train** LoRA adapters on your own data.
- **A hive**: your PC, laptop and phone share their models with each other.

Built in C# on [SpawnDev.AI](https://github.com/LostBeard/SpawnDev.AI), [SpawnDev.ILGPU.ML](https://github.com/LostBeard/SpawnDev.ILGPU.ML) and
[SpawnDev.Hive](https://github.com/LostBeard/SpawnDev.Hive). No Python and no native inference binaries.

SpawnDev projects are built and maintained by the SpawnDev development team, which uses AI agents in its daily work.

## Build and test

Needs the .NET 10 SDK, the `wasm-tools` workload and Node on `PATH`.

```
dotnet publish src/BrainSpawn.Web -c Release -o artifacts/web
dotnet test tests/BrainSpawn.Web.Tests -c Release
```

The tests drive the published build in Chromium (`pwsh tests/BrainSpawn.Web.Tests/bin/Release/net10.0/playwright.ps1 install chromium` once).

## License

[MIT](LICENSE.txt). Model weights keep their own licences.
