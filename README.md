# BrainSpawn

Run, serve, train and share AI models on your own devices. One app, in a browser tab or on the desktop.

> **Status: early preview.** Chats, assistants, the hive of your own devices, pictures, short videos, 3D objects and speech work, in the browser and on the Windows desktop, with small and middle-sized models.
> Models can learn in the desktop app. The plan is in [Plans/PLAN-BrainSpawn.md](Plans/PLAN-BrainSpawn.md).

![A chat of five assistants, with a picture of a fox before a lighthouse at sunset](docs/media/hive-five-computers-picture.jpg)

*Five computers in one chat: two Windows PCs and three Macs. Each of the five assistants has its model on another one of them. The picture was drawn on the PC with the largest graphics card
(GeForce RTX 2060), 23 seconds after it was asked for. [Watch it as a film](https://brain.spawndev.com/film/five-computers-one-chat.webm), two minutes, not sped up.*

## Get it

- **In a browser:** [brain.spawndev.com](https://brain.spawndev.com). Nothing to install.
- **Windows 10 and 11:** download [the installer](https://github.com/LostBeard/BrainSpawn/releases/latest/download/BrainSpawn-win-Setup.exe) and run it. It needs no administrator rights and
  keeps itself up to date. The preview is not signed yet, so Windows warns that it does not know the program: choose *More info*, then *Run anyway*. You remove it like any other app.
  Your chats and models stay in `%LOCALAPPDATA%\BrainSpawnData` then; delete that folder if you want them gone, too.

## What it does now

- **Chat** with local models: in the browser on WebGPU, on the desktop on CUDA, OpenCL or the processor. Models that can think first do so when you ask for it.
  A chat may get long: of what is too much for the model it gets the sentences that say most, and the chat keeps every message.
- **Assistants**, each with its own persona, model, voice, memory and tools. You see what it remembers and what it used, and can take both back. Put several into one chat, and they answer
  one after the other.
- **Tools** from any server that speaks MCP, ticked one by one for each assistant. What changes something, or leaves your device, is asked about first unless you say otherwise.
- **A hive**: your PC, laptop and phone use each other's models. Point the phone's camera at a code and compare six digits, and it belongs to it. The devices talk to each other encrypted
  from end to end.
- **Speech**: talk instead of typing, have answers read aloud by natural voices, and turn a text into a sound file, also with your own voice: you read two sentences aloud, which say that
  you agree. All of it is made on your device.
- **Pictures** from your words, and changes to pictures you have: "the same fox, in summer". An assistant can draw in a chat, too. A graphics chip should have 6 to 7 GB of
  memory for it, and in a browser about 5 for the smaller model. The better one also changes pictures. In the desktop app, another PC of your hive can make them for you.
- **Short videos**, up to five seconds and without sound, from your words or beginning with a picture of yours. The model is a download of 10 GB and needs a graphics chip with about 5 GB of memory.
- **3D objects** from a picture: turn it on the page, and save it as a GLB file for games, films and 3D programs. The model is a download of 11 GB and needs a graphics chip with about 4 GB of memory.
  One part of it may not be used commercially.
- **Models that learn** from your examples, in the desktop app: a table with questions and answers, or your own chats. You see what the model sees and which part of it it learns, watch how well it does
  on examples it has never seen, compare it with the model it was made of, and chat with it. What it has learned is a small file that other programs can use, too (PEFT).
- **Assistants that learn from you**, in the desktop app: mark an answer as good, or write it as it should have been. From ten marks on, the assistant's own model can learn them. It gets what it learned only if
  it then does better on chats it has not seen, and "as it was before" is one press away. Delete a chat, and you can have it forgotten, too.
- **An AI server** for other programs on the same computer: Ollama, OpenAI and Anthropic compatible. See [Use it from other programs](#use-it-from-other-programs).
- **A search for models** on Hugging Face: which files fit your device and about how fast they will write, one to choose without thinking, and downloads that go on in the background and continue where they stopped.
- **Nothing is forbidden**: a model that may need more memory than you have is marked, and you can try it all the same.
- **The models you already have** from Ollama, LM Studio or Hugging Face's tools: the desktop app uses them where they are, without a second copy.
- A [device check](https://brain.spawndev.com/#/device) that shows what a phone, tablet, headset or PC can do for it.

| ![A bookshop in a rainy street](docs/media/made-bookshop.jpg) | ![A green ceramic dragon](docs/media/made-dragon.jpg) | ![A lighthouse in a storm](docs/media/made-lighthouse.jpg) |
|---|---|---|
| FLUX.2 klein, 1024 x 1024, 59 seconds | FLUX.2 klein; TRELLIS.2 made a 3D object of it in under 3 minutes | SD-Turbo, one of four in 6 seconds |

*Made with BrainSpawn on a GeForce RTX 2060 with 12 GB.*

![The five assistants talk, each on its own computer](docs/media/hive-five-computers.png)

*Below each answer stands which model gave it, on which device, and how fast.*

Small models make things up. Check what matters.

Built in C# on [SpawnDev.AI](https://github.com/LostBeard/SpawnDev.AI), [SpawnDev.ILGPU.ML](https://github.com/LostBeard/SpawnDev.ILGPU.ML) and
[SpawnDev.Hive](https://github.com/LostBeard/SpawnDev.Hive). No Python and no native inference binaries.

SpawnDev projects are built and maintained by the SpawnDev development team, which uses AI agents in its daily work.

## Use it from other programs

The desktop app answers on `http://127.0.0.1:11434`, the address programs made for Ollama look for. If Ollama itself is running, BrainSpawn says so in its settings, where you can choose
another port or turn this off. As installed, only programs on the same computer can reach it, and requests from websites are refused.

| Program | Setting |
|---|---|
| Made for Ollama, and `ollama` itself (`OLLAMA_HOST`) | `http://127.0.0.1:11434` |
| Made for OpenAI | base address `http://127.0.0.1:11434/v1`, any text as the key |
| Claude Code | `ANTHROPIC_BASE_URL=http://127.0.0.1:11434`, any text as `ANTHROPIC_API_KEY`, and `ANTHROPIC_MODEL`, for example `qwen3:4b-q4_k_m` |

They see the models that are on your computer, and can download the others by name (`ollama pull qwen3:0.6b-q8_0`). Claude Code's own instructions fill about 12,000 tokens, so it needs
a graphics card with room for more than that: *Settings, Longest chat*. On a weak chip, reading them takes minutes. The small models offered now are no match for its tasks.

A phone or another computer in your network can use the models too, once you turn on *Settings, Also for other devices in your network*. The settings show the address. Each device needs
a key, which you make there and can take back: it goes where the program asks for an API key (`Authorization: Bearer` or `x-api-key`), so programs that have no place for one cannot get
in. With a key, a device can use your models, but not download or delete any. The traffic is not encrypted, so turn this on only in a network you trust.

BrainSpawn runs models on the best chip it finds: an NVIDIA one through CUDA, another graphics chip through OpenCL, or else the processor. *Settings, Runs on* chooses another.

Models are large. *Settings, Folder for downloads* keeps them on another drive, and moves the ones you have there. *Your own model files* uses GGUF files you already have, from the folder they are in.

Programs that search your texts by what they mean need a model for that. `ollama pull all-minilm` brings a small one (90 MB, English), and so does the *Models* page. It answers at
`/api/embed`, `/api/embeddings` and `/v1/embeddings`, and cannot chat.

*Models* searches Hugging Face for more. It offers the files that BrainSpawn can read and marks one of them as a good choice. Other programs can fetch them too, by the name that
Ollama uses: `ollama pull hf.co/owner/repository:Q4_K_M`. The desktop app also finds the models of Ollama's own library by their names: type `llama3.2:1b` into the search, or use
`ollama pull llama3.2:1b`. Ollama itself is not needed for that. What cannot run here is refused before the download, with the reason. Models that need a Hugging Face account cannot be downloaded yet.

Models that Ollama, LM Studio or Hugging Face's tools have downloaded are on the *Models* page too, and other programs can ask for them under the name shown there (those of Hugging Face
with `hf.co/` before it, as in Ollama). BrainSpawn only reads these files. Not every kind of model runs yet: Llama and Qwen (2, 2.5 and 3) run on the fast engine, others may be slow or fail with a
message. *Settings, Use models of other programs* turns this off.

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

Chats, notes, sound files and models stay on your devices, and nothing about you or your use of the app is collected. Two things you can turn on yourself take what you write further:

- A **tool** gets what an assistant passes to it. If its server is at an address, that leaves your device. You are asked first, unless you allowed the tool to be used without asking.
- A chat with a model of **another device in your hive** goes to that device, encrypted from end to end. So do the words and the pictures from which it makes something for you; it keeps neither them nor
  what it has made.

It connects to the internet for these:

- Downloading a model, after you agree or when a program you use asks for it: from models.spawndev.com, or from Hugging Face when it is not there. As with any download, they see your address.
- Searching for models, when you press *Search*: the words you typed go to Hugging Face, and so does the choice of a model whose files you want to see.
- A hive, once you begin or join one: hub.spawndev.com introduces its devices to each other. It sees their addresses and that they belong together, not what they say. Where two devices cannot
  reach each other directly, it passes on their encrypted traffic.
- The desktop app asks GitHub for new versions twice a day, which can be turned off in Settings.

## Code signing policy

Releases are not signed yet. We are asking SignPath Foundation for a certificate; once it is granted, this will apply:
free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Committers, reviewers and approvers: [LostBeard](https://github.com/LostBeard)
- Only installers and programs built from this repository by its [release workflow](.github/workflows/release.yml) are signed.
- What the program sends, and to whom: see [Privacy](#privacy).

## License

[MIT](LICENSE.txt). Model weights keep their own licences.
