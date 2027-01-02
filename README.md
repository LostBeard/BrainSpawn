# BrainSpawn

Run, serve, train and share AI models on your own devices, in a browser tab or as a desktop app.

> **Status: early preview.** You can already chat, create assistants, connect your devices into a hive, and make pictures, short videos, 3D objects and speech. All of this works both in the browser and in the
> Windows app, with small and medium-sized models. Training models requires the desktop app. See [the plan](Plans/PLAN-BrainSpawn.md) for what comes next.

![A chat with five assistants: the last one has painted a little fox beside an old lighthouse at night, with a crystal on a compass and a pile of books](docs/media/hive-five-devices-picture.png)

*Five devices in one chat: a Windows PC, a laptop, two Macs and an iPhone. Each assistant runs on a different device and adds to the story of Felix the fox. The PC, with a GeForce RTX 2060, painted the picture in about 23 seconds.
[Watch the video](https://brain.spawndev.com/film/hive-five-devices.webm) (one minute, real time).*

![The desktop app: Qwen 4 has written a Python program that rolls two dice 10,000 times, and a bar chart shows the results](docs/media/qwen4-window-dark.png)

*Qwen 4 wrote this program on a PC with a GeForce RTX 2060, and BrainSpawn drew the chart. Watch [Qwen 4 in the desktop app](https://brain.spawndev.com/film/qwen4-dice.webm) or
[Dory 2.0 in Chrome](https://brain.spawndev.com/film/dory-chart-in-chrome.webm) (half a minute each, real time).*

## Get it

- **In a browser:** go to [brain.spawndev.com](https://brain.spawndev.com). There is nothing to install. On an iPhone or iPad, you need iOS or iPadOS 26 or later.
- **On Windows 10 or 11:** download and run [the installer](https://github.com/LostBeard/BrainSpawn/releases/latest/download/BrainSpawn-win-Setup.exe). It doesn't need administrator rights, and the app
  keeps itself up to date. The preview isn't signed yet, so Windows will warn you about an unknown app. Click *More info*, then *Run anyway*.

You can uninstall BrainSpawn like any other app. Your chats and models are kept in `%LOCALAPPDATA%\BrainSpawnData`. Delete that folder if you want to remove them too.

## What it can do

### Chat and assistants

- **Chat with local models.** The browser version uses WebGPU. The desktop app uses CUDA, OpenCL or the processor. Models that support it can think before they answer. If a chat gets too long for
  the model, BrainSpawn passes on the most important sentences. You still keep every message.
- **Ask about pictures.** Attach a photo, drop it into the chat or paste it, and a model that understands pictures can answer questions about it. The smallest one we recommend, Qwen3.5 0.8B, is a 738 MB
  download. On a graphics card with 6 GB or more, try Gemma 4 E4B: it described our test photo well and read the text in a picture
  without a mistake, in a few seconds. Qwen 4 can do that too, but takes much longer.
- **Run small programs.** An assistant can write a Python program and use its result, for counting, dates and sums. You can also run the Python and JavaScript in an answer yourself. Programs can work
  with the tables you add to a chat, draw charts and write files for you to save. They can't reach your other files or the internet.
- **Search the web.** Use your own Tavily key, your own SearXNG server or, in the desktop app, your own Brave key. For bigger questions, BrainSpawn can run a few searches, read the pages and write an answer
  with numbered sources.
- **Keep things together in projects.** All chats of a project know its instructions, files and notes.
- **Save instructions as skills.** Write them yourself or import them from other programs, then choose one by typing `/` in a chat. BrainSpawn can also pick a fitting one for you.
- **Turn recordings into text.** Choose a recording or a video, read what was said with the time of each part, save it as subtitles, and ask questions about it in a chat.
- **Schedule tasks.** The desktop app can ask a question every morning, on chosen days or every few hours, even while its window is closed. You pick which tools it may use.
- **Create assistants**, each with its own personality, model, voice, memory and tools. You can see what an assistant remembers and which tools it used, and undo either. You can also put several
  assistants in one chat, where they take turns answering. Or create characters with a picture and a greeting, and import character cards from other programs.
- **Give them tools** from any MCP server. You choose the tools for each assistant. BrainSpawn asks before a tool changes something or sends data off your device, unless you tell it not to.
- **Teach them** (desktop app). Mark good answers and correct bad ones. After ten or more, the assistant's model can learn from them. The new version is only used if it does better on chats it
  hasn't seen, and you can always switch back. If you delete a chat, you can also have the assistant forget what it learned from it.
- **Translate** texts, documents and subtitles in 45 languages, with both versions side by side.
- **Back up your data.** Save your chats, assistants, projects and settings to a file, and restore them in the browser or in the desktop app. You can include what you made on the Create page, too.
- **Bring your chats along.** Import your chats from ChatGPT, Claude or Open WebUI, and continue them here with a model on your own device.

| ![A recording of 26 seconds as text, with times](docs/media/transcribe.png) | ![A task that teaches one Spanish word every morning, with its first result](docs/media/scheduled-task.png) |
|---|---|
| *Transcribe turns a recording into text or subtitles.* | *A scheduled task asks Qwen 4 for a new word every morning.* |

### Your devices together

- **Build a hive.** Your PC, laptop and phone can use each other's models. To add a phone, scan a code with its camera and check that the six digits match. The connection between your devices is
  end-to-end encrypted.

### Create

- **Pictures.** Describe what you want, or change a picture you already have: "the same fox, in summer". Assistants can draw in a chat, too. We recommend a graphics card with 6 to 7 GB of memory. In a
  browser, the smaller model needs about 5 GB. Changing pictures requires the larger model. With the desktop app, another PC in your hive can do the drawing.
- **Short videos.** Up to five seconds, without sound, from a description or starting from one of your pictures. The model is a 10 GB download and needs about 5 GB of graphics memory.
- **3D objects.** Turn a picture into a 3D object, view it from all sides, and save it as a GLB file for games, films and 3D software. The models are an 11 GB download and need about 4 GB of graphics
  memory. One of them doesn't allow commercial use.
- **Speech.** Talk instead of typing, have answers read aloud in a natural voice, or turn text into an audio file. You can also use your own voice: just record two sentences, which include your
  consent. It all happens on your device.

### Models

- **Start with a recommended model**, from Qwen3 0.6B for almost any device to Qwen3 4B and Dory 2.0 4B for a PC with a strong graphics card.
- **Run Gemma 4 and Qwen 4**, in the browser or in the desktop app. We tested Gemma 4 E4B and Qwen 4 35B-A3B on a GeForce RTX 2060 with 12 GB. Qwen 4 is a 37.5 GB download in the version we tested and needs a PC with
  32 GB of memory, about 26 GB of it free. In the desktop app, on that card, it remembers about the last 24,500 words of a chat and writes 27 to 30 tokens per second. If you choose a longer chat in the settings, it can
  remember 196,500 words, but then it writes only 14 to 17 tokens per second. In the browser, an earlier version wrote about 4 tokens
  per second, and the smaller Qwen 4 (a 29 GB download) about 10. Gemma 4 E4B is a 6 GB download and writes about 13 there.
- **Find models** on Hugging Face. See what's popular, trending or new, and filter by memory, family, license and what a model can do. BrainSpawn shows which files should fit on your device and roughly how fast they'll run, and recommends one. Downloads continue in the background and resume if
  they're interrupted.
- **Try any model you like.** If a model may need more memory than you have, BrainSpawn warns you, but doesn't stop you.
- **Use the models you already have.** The desktop app finds models from Ollama, LM Studio, Unsloth and Hugging Face tools and uses them where they are, without making a copy.
- **Train models** on your own examples (desktop app), using a table of questions and answers or your own chats. You can see what the model learns from, test it on examples it hasn't seen, compare it with the
  original, and chat with it. The result is a small PEFT file that also works in other programs.
- **Run an AI server** for other programs on your computer. It's compatible with Ollama, OpenAI and Anthropic. See [Use it with other programs](#use-it-with-other-programs).

Not sure what your phone, tablet, headset or PC can handle? Run the [device check](https://brain.spawndev.com/#/device).

## Found a problem?

[Tell us on GitHub](https://github.com/LostBeard/BrainSpawn/issues), or use *Settings > About > Report a problem* in the app, which fills in your version. For questions, ideas and what you made with BrainSpawn, there are [Discussions](https://github.com/LostBeard/BrainSpawn/discussions).

**Early testers are very welcome.** BrainSpawn is a preview, and it runs on many more kinds of devices than we own. It helps us most to hear which device and graphics card you have, which model you used, what you did, and what
happened instead of what you expected.

## Made with BrainSpawn

| ![A bookshop on a rainy street](docs/media/made-bookshop.jpg) | ![A green ceramic dragon](docs/media/made-dragon.jpg) | ![A lighthouse in a storm](docs/media/made-lighthouse.jpg) |
|---|---|---|
| FLUX.2 klein, 1024 x 1024, in 59 seconds | FLUX.2 klein. TRELLIS.2 turned it into a 3D object in under 3 minutes. | SD-Turbo. One of four pictures made in 6 seconds. |

*All made on a GeForce RTX 2060 with 12 GB of memory.*

![The Hive page of a PC that is connected to an iPhone, a laptop and two Macs](docs/media/hive-five-devices.png)

*Under each answer, you can see which model wrote it, on which device, and how fast.*

Small models make mistakes. Always check anything important.

## How it's built

BrainSpawn is written in C# on top of [SpawnDev.AI](https://github.com/LostBeard/SpawnDev.AI), [SpawnDev.ILGPU.ML](https://github.com/LostBeard/SpawnDev.ILGPU.ML) and
[SpawnDev.Hive](https://github.com/LostBeard/SpawnDev.Hive). It needs no Python on your computer and has no native inference binaries.

SpawnDev projects are built and maintained by the SpawnDev team, which uses AI agents in its daily work.

## Use it with other programs

The desktop app has a built-in AI server at `http://127.0.0.1:11434`, the same address Ollama uses. If Ollama is already running, BrainSpawn tells you in its settings, where you can pick another port or
turn the server off. By default, only programs on your computer can use it, and requests from websites are blocked.

| Program | Setting |
|---|---|
| Programs made for Ollama, and `ollama` itself (`OLLAMA_HOST`) | `http://127.0.0.1:11434` |
| Programs made for OpenAI | Base URL `http://127.0.0.1:11434/v1`, with any text as the API key |
| Claude Code | `ANTHROPIC_BASE_URL=http://127.0.0.1:11434`, any text as `ANTHROPIC_API_KEY`, and a model in `ANTHROPIC_MODEL`, such as `qwen3:4b-q4_k_m` |

In the desktop app you can also start **Claude Code** with a local model from *Settings, Other programs*: choose a model and a folder, and nothing needs to be set up. It sends about 13,000 tokens of instructions, so your graphics card needs enough memory for a longer chat (*Settings, Longest chat*). On a slow graphics card, reading them takes minutes. The small
models currently on offer aren't good enough for the work Claude Code does.

### Downloading models

Other programs can use the models on your computer and download more by name:

| To get | Run |
|---|---|
| A model from BrainSpawn's list | `ollama pull qwen3:0.6b-q8_0` |
| A model from Hugging Face | `ollama pull hf.co/owner/repository:Q4_K_M` |
| A model from Ollama's library (desktop app) | `ollama pull llama3.2:1b` |
| A small model for searching text by meaning (46 MB, English) | `ollama pull all-minilm` |

- You don't need to have Ollama's own server running. You can also find all of these on the *Models* page.
- If BrainSpawn can't run a model, it tells you why before downloading it. Models that require a Hugging Face account aren't supported yet.
- `all-minilm` creates embeddings and can't chat. It's available at `/api/embed`, `/api/embeddings` and `/v1/embeddings`.

### Models from other programs

Models you've downloaded with Ollama, LM Studio, Unsloth or Hugging Face tools also appear on the *Models* page. Other programs can use them by the name shown there. For Hugging Face models, add `hf.co/` in front, just as
in Ollama. BrainSpawn only reads these files and never changes them.

Most popular types of models work, including Llama, Mistral, Qwen, Gemma, Phi and gpt-oss.
If BrainSpawn can't run a model yet, the *Models* page says so. To hide models from other programs, turn off *Settings, Use models of other programs*.

### Other devices on your network

To let a phone or another computer use your models, turn on *Settings, Allow other devices on your network*. The settings show the address to use. Each device needs its own key, which you create there and can
revoke at any time. Enter it wherever the program asks for an API key (`Authorization: Bearer` or `x-api-key`). Programs without a place for a key can't connect.

A device with a key can use your models, but can't download or delete any. The connection isn't encrypted, so only turn this on in a network you trust.

### Settings worth knowing

- **Runs on:** BrainSpawn picks the best hardware it finds: an NVIDIA graphics card (CUDA), another graphics card (OpenCL), or the processor. You can choose a different one here.
- **Folder for downloads:** models are large, so you can keep them on another drive. The ones you already have are moved for you.
- **Your own model files:** use GGUF files you already have, right where they are.

## Build and test

You need the .NET 10 SDK, the `wasm-tools` workload, Node on your `PATH`, and Git Bash to run the scripts on Windows.

```
tools/build-desktop.sh                                 # builds the web app and the desktop app into artifacts/
dotnet test tests/BrainSpawn.Web.Tests -c Release      # tests the published web app in Chromium
dotnet test tests/BrainSpawn.Server.Tests -c Release
dotnet test tests/BrainSpawn.Desktop.Tests -c Release  # tests the real desktop app (Windows)
```

Before you run the web tests for the first time, install their browser: `pwsh tests/BrainSpawn.Web.Tests/bin/Release/net10.0/playwright.ps1 install chromium`.

Pushing a tag such as `v1.2.3` builds the installer, tests installing, updating and uninstalling the app, and publishes the release.

## Privacy

Your chats, notes, audio files and models stay on your devices. BrainSpawn doesn't collect any data about you or how you use it. Two features can send what you write to somewhere else:

- **Tools:** a tool receives whatever the assistant passes to it. If the tool runs on an online server, that data leaves your device. BrainSpawn asks you first, unless you've allowed that tool to run without
  asking.
- **Your hive:** if you use a model on another of your devices, your chat goes to that device, end-to-end encrypted. The same is true for the text and pictures it uses to create something for you. It doesn't
  keep them, or the result.

BrainSpawn connects to the internet to:

- **Download models**, after you agree or when a program you use asks for one. They come from models.spawndev.com, or from Hugging Face if they aren't available there. As with any download, these servers see
  your IP address.
- **Search for models**, when you press *Search* or *Discover*. Hugging Face receives your search words, how you sort the results, and which model you select to see its files and description.
- **Connect your hive**, once you create or join one. hub.spawndev.com helps your devices find each other. It can see their IP addresses and that they belong together, but not what they send. If two
  devices can't connect directly, it passes along their encrypted data.
- **Check for updates.** The desktop app checks GitHub twice a day. You can turn this off in the settings.

## Code signing policy

Releases aren't signed yet. We're applying to SignPath Foundation for a certificate. Once we have it, the following will apply:
free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Committers, reviewers and approvers: [LostBeard](https://github.com/LostBeard)
- Only installers and programs built from this repository by its [release workflow](.github/workflows/release.yml) are signed.
- To see what data the app sends and where, read [Privacy](#privacy).

## License

[MIT](LICENSE.txt). AI models have their own licenses, and some don't allow commercial use. BrainSpawn tells you on the *Models* page.

One library in BrainSpawn has a condition of its own. The license of SIPSorcery, which connects the desktop app to your other devices, doesn't allow use or distribution inside Israel and the Occupied Territories. We are replacing it with our own code under the MIT license.
