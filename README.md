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

Needs the .NET 10 SDK, the `wasm-tools` workload, Node on `PATH`, and Git Bash for the scripts on Windows.

```
tools/build-desktop.sh                            # the web app and the desktop app, into artifacts/
dotnet test tests/BrainSpawn.Web.Tests -c Release      # drives the published web app in Chromium
dotnet test tests/BrainSpawn.Server.Tests -c Release
dotnet test tests/BrainSpawn.Desktop.Tests -c Release  # drives the real desktop window (Windows)
```

The web tests need their browser once: `pwsh tests/BrainSpawn.Web.Tests/bin/Release/net10.0/playwright.ps1 install chromium`.
A tag `v1.2.3` builds the installer, tests a real install, self-update and uninstall, and publishes the release.

## Privacy

BrainSpawn sends nothing about you or your use of it anywhere. If you ask the device check to test the connection with a server's help, hub.spawndev.com sees your
public address, as any website does. The desktop app asks GitHub for new versions twice a day, which can be turned off in Settings.

## License

[MIT](LICENSE.txt). Model weights keep their own licences.
