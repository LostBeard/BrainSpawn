# Plan: BrainSpawn

Run, serve, train and share AI models on your own devices. A desktop app and a web app with one UI, on SpawnDev.ILGPU.ML and SpawnDev.AI:
no Python, no llama.cpp, no native inference binaries.

Status, 2026-12-27: the features of M0 to M5 and some of M6 are in `master`, together for the first time; not every "done when" below has been checked since. All work goes there as soon as it is finished, and from there to brain.spawndev.com and the installer: no feature waits on a branch
of its own. Feature-by-feature comparison with Unsloth Desktop: [PARITY.md](PARITY.md).

## What TJ asked for

This comes before the rest of the plan: when they differ, this counts. **Read it at the start of every session, and go through it before every release.** A new wish is added the same day, with its date. A point is done when it was seen
working in the released app, not when the code is written. A limit that is set "for now" is an open point, too.

| Since | What | State, 2026-12-28 |
|---|---|---|
| 12-23 | **Qwen 4 is the flagship.** It belongs on public pages: in BrainSpawn on the desktop AND in the browser. Say clearly what it needs, make it easy to use and easy to remove | On the recommended list from 0.3.8 on. Desktop: runs. **Browser: OPEN.** Runs in Chrome with the library's own page (UD-Q2_K_XL, RTX 2060 12 GB); Lore tries it in BrainSpawn's. SpawnDev.AI's worker gives it 6.3 GB at most, which Data changes in 1.8.0 |
| 12-23, 12-28 | **Near parity with Unsloth Desktop, in features and in speed** | Features: PARITY.md, to be gone through again. Speed: measured for Qwen 4 only |
| 12-28 | Qwen 4 as good as in Unsloth Desktop on the same PC: 256k context, about 23 tokens/s | OPEN: 256k works at about 9 tokens/s, 32k at 23. Needs the K/V store that grows (Tuvok) |
| 12-25 | A longer list of recommended models, among them Qwen 4 and Gemma 4 | Both are on it from 0.3.8 on (Gemma 4 E4B, Qwen 4 35B in two versions) |
| 12-28 | The popular models that Tuvok added support for are on the recommended list, too, for example Inkling 2 Mini | **OPEN**: Inkling 2 Mini gives llama.cpp's words since 12-28 (Tuvok, real file, about 10 tokens/s), its trial in BrainSpawn is to come (Lore). To try after it: Qwen3.5 0.8B, LFM2.5 1.2B, Gemma 4 E2B and 12B, Ministral 3 3B, Phi-4-mini, SmolLM3 3B, LFM2 8B-A1B, gpt-oss 20B |
| 12-25 | Search for models, choose the version (quantization), see if it works and fits | Done. TJ did not find the button for the versions (12-28), so it is called "Choose a version" from 0.3.8 on |
| 12-24, 12-28 | An estimate never blocks or limits anything. It may only warn. Only a real failure or a fact stops something, and then the app says exactly why | Desktop: done in 0.3.7. Browser: the assumed 4 GB are gone in 0.3.8. **OPEN** there: every chat has 4,096 tokens, and SpawnDev.AI's 6.3 GB (Data, 1.8.0) |
| 12-28 | Adaptive: use much memory when there is much, do the best with little | Partly: Automatic follows the memory, steps down after a failure. Chat memory is still reserved in one piece |
| 12-28 | Show what our ML stack can do, and push it as far as it goes. A limit that the libraries don't have is a fault | Go through it for each new library version |
| 12-23 | Pictures in a chat, as in Unsloth Desktop (part of the parity) | **OPEN**: BrainSpawn's chats are text only. The library reads pictures for Qwen 4, Qwen3.5, Gemma 4 and Inkling 2 |
| 12-28 | Settings for each model as in Unsloth: context, K/V type, memory for experts, MTP | In progress for 0.3.8 |
| 12-28 | Dory 2.0, Qwen 4 and Gemma 4 named in the README | Done |
| 12-23 | Easy to install, updates itself, light and dark follow the system, layout much like Unsloth Desktop | Done |
| 12-23 | Chat, server for Ollama's, OpenAI's and Anthropic's programs, training, pictures, video, sound, tools (MCP), assistants with memory, hive of several devices | Released with 0.3.0; compare PARITY.md |
| 12-23 | A weak device in the hive lets a stronger one do the work: a phone that joins uses the models of the desktop | Works between computers (five in one chat, 12-27). **OPEN: never tried on a phone.** TJ has an old one with Android 10, at times a newer one, a Quest 3 and a Lenovo tablet |
| 12-23 | Assistants with a name, a persona, a history and a memory of their own | Released with 0.3.0 |
| 12-23 | Starts with Windows, has a tray icon; find, download, load, manage and delete models | Done |
| 12-28 | Compare with Unsloth Desktop itself on NV1080: same model, same settings, side by side | Speed of Qwen 4 is measured against TJ's session there. **OPEN**: a comparison of the answers and of other models |
| by 12-28 | (told to Lore) The page: things overlap, things do not fit, and the chat does not scroll along by itself | **OPEN**: go through every page and the chat for it, and write down what was found. When and in which version TJ saw it is not known |
| by 12-28 | (told to Lore) Test the hive with several PCs here and two or more of BrowserStack. "Not a rush" | Done 12-27: NV1080, PIGEON and three Macs of BrowserStack in one chat |
| 12-28 | (seen in Lore's test) Qwen 4 takes about 2 minutes to its first word after each load, on NV1080 | **OPEN**: compare with Unsloth Desktop, then ask Tuvok what takes the time |
| 12-27 | Finished work goes to master, the website and an installer the same day | Rule |
| 12-27 | The best screenshots and recordings in the README, on the website and in posts | README has pictures; website: the video of five computers; posts OPEN |
| 12-28 | Plain, natural English everywhere | Rule |
| 12-24 | Models with non-commercial licenses may be offered, with their terms shown before the download | Done |
| 12-28 | Code that SpawnDev.AI's other users need belongs in SpawnDev.AI | Rule; FarHeader is to be replaced by the library's functions |

## What makes it different

Unsloth Desktop, LM Studio, Jan and Ollama all wrap native engines, so they stop at the machine they are installed on. Ours is C# down to the
kernels, so the same engine runs in a browser tab, in a phone's browser and natively on CUDA / OpenCL. Three things follow, and they are the
reasons to choose BrainSpawn:

1. **Nothing to install to try it.** brain.spawndev.com is the whole app, running on the visitor's GPU.
2. **The hive.** Every device you own joins by QR code. A phone can use the desktop's models, and lend its own GPU back.
3. **Assistants that are yours, and learn.** Persona, voice, memory and tools, stored on your devices. With your consent an assistant also trains its own adapter from how you
   use it, on your GPU, and only keeps a version that tests better. Vertex has shown this loop works.

## Projects

```
SpawnDev.SpawnJS -> SpawnDev.ILGPU -> SpawnDev.ILGPU.ML -> SpawnDev.AI(.Server) -> BrainSpawn.Brain -> BrainSpawn.Web
                     SpawnDev.Swarm -> SpawnDev.Hive -> SpawnDev.AI.Hive ---^              \-> BrainSpawn.Server -> BrainSpawn.Desktop
```

BrainSpawn.Server also serves BrainSpawn.Web's published files.

| Project | What it is | Must not contain |
|---|---|---|
| `src/BrainSpawn.Brain` | Headless library (net10.0, browser-safe). Composes SpawnDev.AI's engines and router; adds the model manager, jobs (training, image, video, audio), assistants, MCP connections, settings, and `BrainClient`, the typed client every UI uses. | ASP.NET, Photino, any UI |
| `src/BrainSpawn.Web` | Blazor WebAssembly app: the only UI. Rendered by SpawnDev.SpawnJS.RazorRenderer with no Blazor JS runtime, as SpawnGen's Studio and the SpawnDev.AI demo are, so the same build boots in a worker. | Engine code |
| `src/BrainSpawn.Server` | Native host for a Brain: Kestrel, both listeners, keys, stdio MCP servers. Runs by itself on a PC with no screen (Linux included), and is what the API tests start. | Window or tray code |
| `src/BrainSpawn.Desktop` | The app people install: Server in the process, plus a Photino window, tray icon, start with Windows and self-update. `--tray` starts with no window. | UI other than the tray menu |
| `tests/*` | PlaywrightMultiTest (desktop and browser lanes), plus desktop shell and update tests. | Mocks |

Anything another app could use goes into the library that owns it (Rule 2), not into BrainSpawn. See "Library work".

### How the Web app reaches a Brain

In a browser the Web app runs a Brain in its own workers; in the desktop app it uses the native Brain in the desktop process.

There is one protocol and one UI. `BrainClient` speaks routes, and a route does not know what carries it. All three carriers exist in SpawnDev.AI today:

| Where the UI runs | Brain | Carrier |
|---|---|---|
| Any browser (brain.spawndev.com) | In a worker of the page: SharedWorker, one Brain for all tabs; a dedicated worker where a browser has none | MessagePort (`AiWorkerClient`) |
| Desktop window | Native, in the desktop process | HTTP on loopback |
| Any member of a hive | Another device's Brain | A Swarm session over WebRTC (`HiveAiClient`) |

The desktop app writes a line into the page it serves (`meta name="brainspawn-host"`), so the page knows without asking. Without it the page starts its own worker.

**Why HTTP for the desktop, and not Photino message calls:** SpawnGen ships this shape, streaming and binary bodies work as they are, and a phone or second PC
uses the identical routes. Photino messages would be a second path to test for the same result.

## Desktop shell

- **Lifetime:** the process owns the server and the tray icon; the window is a view that comes and goes. Closing it leaves the tray (setting: exit instead).
  Settled in M0: Photino serves only the first window of a process, so BrainSpawn runs its own message loop. A new window then opens in about half a second,
  and closing one frees all of WebView2's memory.
- **Tray menu:** Open, model loaded now / unload, server on or off with its address, pause GPU work, check for updates, Quit. Photino has no tray support, so
  this is Win32 `Shell_NotifyIcon`. It belongs in our Photino library, where SpawnGen can use it too.
- **Start with Windows:** a per-user Run entry (`--tray`), off until the user turns it on. No admin rights, no service.
- **One instance:** a second start shows the first one's window.

### Install and self-update

[Velopack](https://docs.velopack.io) (MIT, .NET-native) makes the installer and the updates from one command: `Setup.exe` installs per user under
`%LocalAppData%\BrainSpawn` without admin rights, delta packages keep updates small, and it reads GitHub Releases directly, so there is no update server to run.

- A tag builds, tests, packs and publishes a GitHub Release. Installed apps find it.
- The app checks after start and daily, downloads in the background, and applies on restart. **Never while a job runs:** training or a video render finishes first.
- Settings: automatic, ask first, or off; stable or preview channel.
- **User data lives outside the install folder.** Velopack replaces that whole folder on install and removes it on uninstall, so models, chats and memories go in
  `%LocalAppData%\BrainSpawnData` (movable: models are large).
- Later: a winget entry, and the same pipeline for Linux and macOS.
- **The first public build must already be able to update itself**, or everyone who installs it is stranded. That is why updating is in M0.

**Signing.** An unsigned installer shows Windows' "unrecognized app" warning. Per Microsoft, signing alone does not remove it at once either: reputation builds with
downloads. SignPath Foundation signs open-source projects for free (public repo, OSI licence, built on CI, MFA for maintainers); Azure Artifact Signing is the paid
route. Both need an application in TJ's name. SignPath requires that the project **is already released** in the form to be signed, so an unsigned preview comes first.

## Server

Two listeners, so that nothing meant for the UI is ever reachable from outside:

| Listener | Serves | Who can reach it |
|---|---|---|
| App | the Web app, `/brain/*` (settings, jobs, assistants, files) | Loopback only, random port, session token |
| API | Ollama, OpenAI and Anthropic routes, `/mcp` | Loopback on 11434 by default; the local network only when switched on |

- If Ollama already holds 11434, say so and offer another port. Never fail silently.
- API keys: not needed on loopback, **required** on the network. Stored hashed, shown once, revocable. With one, a device can use the models, but not download or delete them.
- Tests are "another device" from 127.0.0.2: for the server not this machine, and no firewall asks about it. One opt-in test (`BRAINSPAWN_TEST_NETWORK=1`) uses the real network.
- Other programs use only what is on the disk, as with Ollama: a download happens when one asks for it ("pull"), never as a side effect of a question.
- Checked with the programs themselves, not only with requests we wrote: `ollama.exe`, OpenAI's .NET library, Claude Code. Each found faults no test of ours had. The toy model cannot call tools: `BRAINSPAWN_TEST_MODELS=<models folder with Qwen3 0.6B>` adds tests with a call, its result and the answer from it, and with a model that thinks first.
- Every web page a user visits can send requests to localhost. Both listeners check `Host` and `Origin`; the API listener has an allow list of origins.

## Models

- **Find:** Hugging Face search, the Ollama registry and models.spawndev.com, with a curated front page of models *we have verified*. Unverified architectures are marked,
  not hidden.
  Done for Hugging Face (`HubSearch`, on the library's `HuggingFaceModels`): results that do not chat and files in formats the engine cannot read are left out and counted. The library is asked which
  formats those are (`FusedDequantMatMul.Accepts`), because each version reads more: 5.8.62 refuses Q5_K, and with it Q4_K_S. The Ollama registry: item 8 below. Still open: models behind an account.
- **More models, and easier to install (TJ, 2026-12-25):** version 0.2.1 has five fixed models and no search. Wanted: a longer list of checked ones, a search with the versions (quantizations) of each model, and for each
  a sign whether it works with our engine and how well it fits the device. To do, in this order:
  1. Models can be looked through without a word to search for: the checked ones by size, then the most downloaded on Hugging Face, with filters (works here, fits, thinks, uses tools, reads pictures).
  2. One sign for "works": *checked*, *should work, not tried*, *not supported*. Not supported kinds cannot be downloaded: the library builds something for a kind it does not know, and the answers can be nonsense. ML will say
     it from the header alone (Tuvok); until then our own list: checked are qwen2, qwen3, llama, gemma3 (270M), qwen35 (0.8B) and gemma4 12B (slow); mistral is not tried, lfm2 is to be tried again; phi, gemma2, granite, deepseek2, qwen3moe
     and the rest are not to be offered.
  Done on `more-models` (2026-12-25): 1 without "reads pictures" (chats have no pictures yet), 2 with our own list (`ModelKinds`), and 3 in the desktop app from size and header; in a browser each model says how much memory it needs.
     Tried in the desktop app on the GeForce 940MX, seven questions each: Qwen2.5 0.5B 7, Qwen2.5 1.5B 7 and Qwen2.5 Coder 1.5B 7 (both now recommended), SmolLM2 1.7B 7 (a chat takes seven times the memory
     of Qwen2.5's), SmolLM2 360M Q8_0 7, TinyLlama 1.1B 7 and DeepSeek R1 1.5B 5 (both in the wrong chat format, see 5), Qwen3 1.7B Q4_K_M 6 (17 + 25 = 32: the file itself says so when it is computed exactly, as
     Tuvok did, and llama.cpp gets 42 only by its rounding. The engine is right; the recommended file of this model stays the one in 8 bits), Llama 3.2 1B 6 (it read "7315" as "73"), LFM2 1.2B 5 and Gemma 3 270M 4 (both failed with the long
     text), Qwen3.5 0.8B Q4_K_M 0 (parts in Q5_K; such files are left out). Llama 3.2 is to be recommended when it reads numbers right: ML 5.8.85 cuts them, and the indents of code, into other tokens than the models learned.
     ML's master does it exactly as the originals, except for several spaces in a row with Gemma 3 (Tuvok has it).
  3. One sign for "fits": *runs well*, *tight*, *too large*, on the model and on each version, for this device and for the one of the hive that is looked at. In a browser from the library's `GetFitAsync` (memory and storage, from the
     header alone), which comes with ML's next version.
  4. With ML's next version: Qwen4 35B-A3B (UD-Q2_K_XL, 27.7 GB: answers right on an RTX 2060 with 12 GB, 35 to 46 ms a token on the desktop and 110 to 127 in Chrome; Apple M6 with 16 GB 68 to 71; not on phones), Gemma 4 E2B and
     E4B, gpt-oss 20B (desktop). Qwen4 is cut into two files, which SpawnDev.AI opens from 1.6.0 on (branch `worf/split-models`, approved by Data on 12-25; merged when ILGPU.ML 5.8.86 is out). Cross-origin isolation of the page makes
     it faster (48 ms instead of 73 to 80 for the reads of a token) but is not needed; it takes a service worker on GitHub Pages and cuts the tie to pop-up windows, so it comes last, after a look at the sign-in to tool servers.
  5. **Chat formats** (gap in ILGPU.ML, Tuvok has it, 2026-12-25): the engine knows those of Qwen (ChatML), Llama 3 and Gemma, and gives every other model ChatML. Of 395 popular models of the kinds that work, about 126 want another
     one: `<|user|>` 50, DeepSeek 43, `[INST]` 31. DeepSeek R1 1.5B got 5 of 7 right and writes `<|im_end|>` into its answers; in llama.cpp the same file answers normally with its own format, and not with ours. Until ML
     knows them, such models are not to say *Works*: the search has to tell the format (SpawnDev.AI, with `worf/split-models`).
     Tuvok, the same evening: ML will run the template that each file carries (written, in tests, not in 5.8.86-local.1), and gets a call that judges a template without the file. 5.8.86 also brings 25 more kinds of
     models, so `ModelKinds` is to be asked of the library then, and right answers for LFM2: up to 5.8.85 the
     2,048 factors of its last norm are left out, so its most likely word is mostly right and not always, and a chosen temperature acts like 2.5 times as much.
  6. **With 5.8.86-local.1** (2026-12-25, GeForce 940MX, one run each): the six short questions and the one about 1,400 tokens of text again. LFM2 1.2B 7 of 7 (*Works* now),
     Llama 3.2 1B 7, Qwen3.5 0.8B Q4_K_M 7 (its Q5_K parts are read now), Gemma 3 270M 6 (17 + 25). No driver reset, so "for short chats so far" is gone. Before a download starts, the header of the
     chosen file is read, and a model that the engine cannot run is refused with the reason. The library is asked for each kind (`GgufSupport.OfKind`): of the 100 most downloaded models it builds 73
     (32 with 5.8.85), and *Popular models* has 559 to offer instead of 270, 306 of them for a device with 8 GB. Most of the new kinds say *Should work*: nobody has compared them with another engine
     yet. Models in several files work: Qwen3 1.7B in three files (fukayatti0) gives the same six answers as in one, on the same chip. In one repository of six several files share a quantization (549
     of 3,234), so each has a name of its own now. In a browser no chat model above 4 GiB is offered until Data has measured what it can have there; that kept Qwen4 out of browsers until 0.3.8 (see "What TJ asked for"), although
     ML ran it in Chrome. To try next, on a machine that is large enough: Qwen4 35B-A3B itself.
  7. **Smaller files** (2026-12-26, from the headers of 31 files of 3 makers): `IQ3_XS` and `IQ3_M` have only parts that the engine reads, and take 0.44 to 0.49 bytes a number instead of 0.61 (0.48 to 0.53 in models of 1 to 2 billion), so they are offered
     now. `IQ3_XXS` is not any more: all five looked at have parts in `IQ2_S`, two also in `IQ2_XS`, and one in `Q3_K`. Needed from ILGPU.ML for it: `IQ2_S`, `IQ2_XS`, `Q3_K`. A model counts as *Just fits* when only a smaller
     file than the usual one has room, and in a browser *Works here* leaves out what needs more than 4 GiB.
     Real files showed a fault: a model with an output of its own has its word table in `IQ3_S` or `IQ4_XS` too, and Qwen3 1.7B failed at the first question. Fixed in 5.8.86-local.4: `IQ4_XS` gets 5 of 6, like `Q4_K_M`, and
     `IQ3_XS` 4 of 6. That is the coarse file and not the engine (Tuvok: the same words as llama.cpp in 96 of 96 places), so the page says that such files answer worse. Open, and Tuvok's: `Q4_0` and `IQ4_NL` write 1.6
     and 1.3 tokens a second on the GeForce 940MX, `Q4_K_M` 9.8 (Qwen3 1.7B, same build).
  8. **Models by their names at Ollama** (2026-12-26, desktop app only): `llama3.2:1b`, `ollama run llama3.2:1b` or the address of a page there. The registry has no search and no list of a model's versions, and
     does not answer web pages, so it is asked for one name at a time, and only when the user presses the button for it. The header says before the download what the model is and whether it runs. `ollama pull` against
     BrainSpawn does the same, and what cannot run is refused before the download, also with `hf.co/` names. Of 40 popular names the engine builds 38; not `ministral-3:3b` (`mistral3.rope.scaling.beta_fast`) and
     `nomic-embed-text`. The chat formats of deepseek-r1, mistral, phi3 and phi4-mini,
     granite, tinyllama, llama2, falcon3, olmo2 and llava are not known, so those say *Works partly*, also when the file is on this computer already. The ILGPU.ML after 5.8.86 runs the template in the file
     itself (built, Tuvok 2026-12-26), and then they count as known here without a change; it also runs `nomic-bert` for searches. On Tuvok's plan: `ministral-3`, and files without a template inside
     (`gpt-oss`, `codellama`, `lfm2.5`; Ollama keeps it beside the file).
  9. Models behind an account (2 of 460 listed ones, 2026-12-25, so not soon).
- **Fit before download:** size, memory needed and "runs well / tight / too large" for this device and for the hive, before a byte is fetched.
- **Download:** resumable, hashed, several at once, with consent remembered per model (the demo's `ModelConsent` rule).
  Done (`Downloads`): one at a time, the others wait, because several at once only share the same line. The click on Download is the consent. The hash that Hugging Face gives is
  compared by ILGPU.ML after each download on the desktop: a damaged file is removed, with the reason. In a browser it is not: `SubtleCrypto` wants the whole file in memory. A hash that goes on part by part is Tuvok's.
- **Already on disk:** existing Ollama, Hugging Face and LM Studio folders are found and used in place, read-only. Deleting never touches a file BrainSpawn did not download.
  Done (`OtherModels`, on the library's `LocalModels`): the header of each file gives the length of its chats and what they cost in memory. Search models (BERT) are left out. A folder of the user's
  own is searched the same way (2026-12-26, Settings). Each file is asked whether it runs (`GgufSupport`), and those that do not are listed with the reason and offered nowhere. Models cut into several
  files count as one (SpawnDev.AI branch `worf/split-local`). Still open: models that read pictures.
- **Browser:** OPFS, streamed to the GPU without entering the .NET heap. Chrome invents its quota number, so room is checked by reserving it and giving it back.
- **Length of a chat:** its cache is allocated when the model loads, 41 to 147 KB per token for the models offered now. In the browser 4,096 tokens; on the desktop as much as fits into 70%
  of the chip's memory (up to 32,768), or what the user chose if that fits into 85%. Measured on a 2 GB card: 8,192 tokens fit with Qwen3 0.6B, 10,240 do not. Speed does not depend on it.
- **Folder:** in the data folder, or where the user wants them (Settings). A move copies and compares everything first and removes the originals last. A drive that is missing at the start is
  named, and the standard folder is used until it is back.
- **Claude Code with all its tools works** (2026-12-23, Qwen3 0.6B, 16,384 tokens, Intel HD 620): a prompt of 12,320 tokens. Reading it took 14 minutes there (15 tokens a second).
  Claude Code gives up a silent stream after 5 minutes and asks again, and with `ping` events, which the library sends from 1.5.6 on, after 10. So a chip has to read its prompt in less than that:
  about 20 tokens a second at the very least. To be measured again with 1.5.6, which brings a newer ILGPU.
- **One ILGPU context per process.** On PIGEON (Intel driver 31.0.101.2145, NVIDIA 430.63) CUDA stops working after a few OpenCL starts on the Intel chip. Changing the device there will need a restart.
- **A graphics driver can be reset** (Windows does it when one kernel runs longer than 2 s, a game or a driver update can cause it too). After that the chip refuses all work of the process: every question failed until BrainSpawn was
  started again (2026-12-25). NVIDIA says the same of CUDA, so opening the device anew is no way out. `ChipWatch` notices it: when an answer fails, the chip is asked for the smallest piece of work, and if that fails too, it is lost.
  Each further question then says at once what happened, and the desktop app offers *Restart BrainSpawn* in the chat. The question is kept. Another chip can be chosen in the settings meanwhile. Not tried with a real reset, because
  one of those has crashed the test computer: the next one that happens by itself has to be looked at in `desktop.log` ("was reset").

## Assistants

An assistant is a named agent: persona, model and sampling, voice, avatar, allowed tools and MCP servers, its own chats and its own memory. "Default" is one too.

What exists in SpawnDev.AI, and what becomes of it:

| Today | In BrainSpawn |
|---|---|
| `SavedCharacter` / `CharacterLibrary` (demo) | The assistant record. The demo code is the design reference; the reusable part moves down into SpawnDev.AI with Data's agreement. |
| `AiMemoryStore`: facts, episodes, lessons, `Scope`, `ForgetScope`, supersede, consolidate | One scope per assistant plus one shared "about me" scope that an assistant may read only if allowed |
| `CharacterLibrary.ToolsFor`: a tool the model never receives is one it cannot call | The permission rule for all tools, MCP included |
| `AgentRoom`: several agents, a scene, a cap on turns | Group chats |
| Voices, cloning, VAD, turn detection, streaming STT | Talk to an assistant, hands-free |

**Group chats, built (2026-12-24).** One answers after the other, once for each question; with a name first, or an @, only that one. They talk on without the user only when told to, one round at a time.
How a model is told decides whether it stays itself. Measured with Qwen3 0.6B on the 940MX (`GroupTalk.Told`):

- Everyone's words as messages, its own as its answers (the usual way): 6 of 23 answers repeat someone, 5 of 7 know their trade. The accountant became a baker.
- The talk as one text with the question in it: 7 of 7 know who they are, but none of 8 sums was given to the calculator.
- The talk first in the system text, then the persona, and last the question alone, as in any chat: 7 of 7, the calculator for 8 of 8 sums, and 0, 1 and 3 of 30 answers repeat someone (three seeds). All of them share the beginning, so the engine reads only what is new.
- An answer that repeats someone is asked for once more, without that sentence in what the model reads.

Memory is visible: a page lists what an assistant remembers and where it learned it; every entry can be edited, pinned or deleted, and learning can be paused.

**Built (2026-12-23), one memory per assistant.** The library's `AiMemoryEntry` as the record, a JSON file per assistant (`memories` in the data folder, OPFS in a browser).

- **What is noted** comes from the user's own messages, never from an answer: what a model made up must not become a memory. The chat's own model is asked, with six examples; what
  has not the form of a note, or repeats an example, is dropped. Measured with Qwen3 0.6B on 32 messages (16 of them not used while the examples were chosen): 31 right, 1 missed, no
  false note, about 1 s each on a GeForce 940MX. A pin at every message notes it by hand.
- **When:** the engine keeps one text per model, so taking notes makes it read the open chat again. A short chat is gone through after each answer, a long one when the user leaves it,
  and what is left over before the first answer of the next chat with that assistant. Each chat stores how far that came, so closing the app loses nothing.
- **What is told:** all notes up to 2,400 characters, then the pinned ones, those that share words with the question, and the newest. Search by meaning (`AiMemoryEngine`) needs a
  second model on the chip, and is worth that only for more notes than fit. The model is told that the notes are about the user: without that, Qwen3 0.6B took them for its own life
  in 5 of 10 questions, with it in 3.
- **Shared notes (2026-12-25):** an assistant shares only when the user says so, and then both ways: it is told what the others that share have noted, and what it notes from then on goes
  there. What it knew before stays its own until the user shares it, note by note. The shared ones are a book like any other, under an id that no assistant can have, so files, page and routes
  are the same. What an assistant learns from (its marked answers) loses a shared note as soon as that is forgotten, also when it shares no more.
- Open: facts that replace older ones (`SupersededBy` is honored already).

**Storage** is one format everywhere, over `SpawnDev.AsyncFileSystem` (OPFS in the browser, a folder on the desktop): JSON records and append-only chat logs. The same files
are the export format, so moving an assistant between devices is a copy.

**Browsers without files** (`Texts`, 2026-12-25): Safari before version 26 lets a page read its files but not write them (seen on a real Safari 18.4; 26.4 and iOS 26 can), and private windows of Safari
and Firefox have none. There the same JSON texts go into a table of the browser's database (IndexedDB). What was chosen once is remembered: after an update of Safari the texts stay where they are, and a
browser that fails to open its files once says so instead of showing an empty list. Models, pictures and sounds need files, so there the app says before a download that there is no room for them.
Open: moving the texts into files after such an update.

### Long chats

A model reads only so much at once: 4,096 tokens in a browser, and what fits beside it into the memory of a chip on the desktop. The engine leaves out the oldest messages of a chat that is
longer, and the model then knows neither the user's name nor what they were at. So before that happens, the
page gives it the beginning as a few of its sentences, and the rest word for word (`Gist`, in BrainSpawn.Brain):

- That begins when the chat is longer than what the model can read, less room for an answer of a quarter of it. About half of the room stays free then, so that the next time is a while away. What is
  kept word for word begins with a question.
- The sentences take an eighth of what the model can read. First come those that the user has stated in short messages, the very first message before all others; then how each answer begins; then what
  was asked, and how long texts begin and end. The next time they are chosen from all of the older messages again, not from the sentences.
- They belong to a message: everything up to there. So they are right in every branch of a chat, and nothing of the chat is ever taken out. The page shows a line there that opens.
- Tokens are guessed from the length of the text, rather too many, and the guess is corrected by what the engine has counted for the last answer.
- What an assistant had noted from this very chat is told again once the beginning is left out. A model that reads much more gets every word again. In a group the same sentences are for all of them.
- For an assistant of another device the page does the same, and the question brings the sentences along.

The model does not sum up, though that is the usual way, because small models do it badly. Measured with Qwen3 0.6B at 4,096 tokens, six chats with four facts each at the beginning and long texts after
it. The wording of the task and the order of the sentences were chosen with these same chats, so both rows are rather too good:

| | facts it still had | after more rounds | work on a GeForce 940MX |
|---|---|---|---|
| the model writes notes | 19 to 22 of 24 | 2 of 24 after five rounds with room for 2,048 tokens: "[Insert Name]" | 8 to 47 s each time |
| sentences are chosen | 23 of 24 | 24 of 24 after fifteen | none |

The first row counts what is in the notes, the second what the model answers when it is asked for the four. With the opening itself before the question it was 24 of 24. Asked "What have I told you about
myself?" it answers with hardly any of them, although all are there: such a small model needs a question that says what it wants. Open: the user changes which sentences it gets.

### Files in chats

The user adds a file with the paper clip or drops it on the page, and asks about it. It belongs to the chat from then on, and shows above the message box until it is taken out.

- **Read in the page**, in the desktop app too, and never by the engine's process: a damaged file can harm only the page. PDF goes to Mozilla's pdf.js (Apache-2.0, vendored in `wwwroot/pdfjs`, 1.9 MB and
  loaded with the first PDF file). DOCX, ODT, ODP and PPTX are ZIP files with XML: the browser unpacks the one part with the text, in pieces, and `OfficeText` takes the text out of it. Plain text of
  every kind is UTF-8, UTF-16 or, from older programs, Windows-1252. What cannot be read says why: a scan, a password, a file of Word or Excel 2003 and before, XLSB.
- **Tables** (XLSX, XLSM and ODS, `SheetText`): each sheet is a page, a row is a line with " | " between the cells. In an Excel file the 25th of December 2026 is 46381 and 19 % is 0.19, so `NumberFormat` shows numbers as the
  table does, with their currency or unit, and dates as 2026-12-25, which cannot be mistaken. Of a formula it takes what was worked out when the file was saved. Hidden sheets, remarks and charts are left out. Parts from the middle of a table
  come with the titles of its columns, of CSV files, too: "Miller | 43" says little alone. Checked with the 368 files of Apache POI's tests (2026-12-25): all 343 that a plain XML reader can open have every cell, and the others,
  damaged on purpose, do no harm. It does not add up columns of a long table: a model sees only parts of it. That needs a tool that works on the whole table (M6, with the sandbox).
- **Long files do not stop the page** (`Pauses`): unpacking and indexing let it draw every 25 ms, and once a second while its tab is out of sight, where a browser makes each pause a second long. Measured on PIGEON on
  2026-12-25 with an Excel file of 60,000 rows, about the most that is kept: read in 17 s, the page stood still for 0.24 s at most. Before, it was 14 s and 8.3 s.
- **A short file is read as a whole**, once. Of a longer one each question gets the passages that share the most telling words with it (`Passages`, BM25 over passages of about 700 characters, with word
  beginnings, so that "invoice" finds "invoices"). No other model is needed for that, and it works in every language. The questions before help a little, for "And how much is that?". When nothing fits, as
  with "What is this about?", it gets the beginning and passages from everywhere.
- All of it takes a third of what the model can read, and 6,000 tokens at most. What a question got stays with it, word for word, so the engine does not read the chat anew; the next question gets only
  what is not there yet. When the beginning of the chat is left out (see Long chats), its passages are looked up again if they are needed.
- **The user sees what it read**: "Read 3 parts of lease.pdf, pages 2, 7 and 8" below the question opens and shows them. A chat saved as a file names them, too.
- In a group all get the same. An assistant of another device gets the passages with the question, and which words are the user's own: notes are taken only from those.
- The text of a file is kept in the browser's storage beside the chats, a file each, up to 3 million characters. It goes when it is taken out, and with its chat.
- An answer that rests on a file is mostly longer than what an assistant learns from (1,024 tokens to begin with), and is left out of a lesson then, as any other long example.

Measured on this plan as it was on 2026-12-25 (`tests/texts/plan.md`, 78 passages, asked in other words than it uses): the passage with the answer is among those for 14 of 16 questions at 4,096 tokens. It misses "How does the app update
itself?", because the text says Velopack and Setup there. An embedding model would find that; it is a second model in a memory that is small already, so it waits until somebody misses it. Qwen3 0.6B then
answers 4 of 6 such questions right, and none of them without the file, in 8 to 20 s each on a GeForce 940MX. The two others are its own mistakes or missing passages, and what it read is there to check.

Open: pictures in chats, scanned pages, a tool that works something out from a whole table, and a folder that several chats share (M6).

## Tools and MCP

- **MCP client** (new): Streamable HTTP everywhere; stdio servers on the desktop only, since a browser cannot start a process. A web page can also only reach servers that allow
  cross-origin calls. The UI says so per server, and a hive member can use the desktop's connections instead.
- **Signing in** (OAuth 2.1, as the MCP specification has it): a server that wants it gets a *Sign in* button on the Tools page. The user's own browser opens the server's page, and comes back to the
  desktop app at `/signed-in` on its own port, or to the web app in a second tab that hands the answer to the first. Nothing introduces itself to a server and no window opens before the user presses
  the button, also not in the middle of a chat. What the server gives is kept beside the keys, renewed when it is over, never told to a page, and gone when the user signs out or changes the address.
  Open: servers that take no new clients by themselves. They want a client ID that was agreed before, or one that is the address of a file on our website; that needs a release first. And servers that show their tools to
  everybody and want somebody signed in only when one is used: the library signs in only where a server says no at the start.
- **MCP server** (exists): `/mcp` offers our tools, images included, to other agents.
- **Permissions:** ask / ask only for risky / automatic / full access, per assistant. Reading, writing, network and running code are separate grants.
- Text that arrives through a tool is data. It cannot grant itself a permission.

## Generation

Images, video, audio and 3D are jobs in one queue: progress, live preview, cancel, and a gallery that keeps prompt, seed and model with each result. They run on
SpawnDev.ILGPU.ML's pipelines, so BrainSpawn adds no model code. SpawnGen stays the node editor; "Open in SpawnGen" is the way to go further.

Licences are shown before download. A model whose licence limits commercial use may be offered, and may be a default (decided 2026-12-24): BrainSpawn is not commercial, and whoever uses a model
answers for keeping to its licence. So each such model says what it does not allow, with a link, before it is downloaded.

| Model | Licence | Download | Graphics memory |
|---|---|---|---|
| Kokoro 82M (speech, English) | Apache-2.0 | 340 MB with 28 voices | 700 MB, saying long texts in parts (GeForce 940MX) |
| ZipVoice, with a vocoder of its own (speech with a recorded voice, English) | CC BY-NC: nothing commercial. The page says so before the download. | 184 MB | 710 MB after a short sentence (GeForce 940MX), 1 GB declared |
| FLUX.2 klein 4B, 4 bits (pictures, and changing them) | Apache-2.0 | 4.6 GB | 2.6 GB of weights at a time, and room to work |
| SD-Turbo (pictures of 512 x 512, one step) | Stability AI's own: for research only, nothing commercial. The page says so before the download. | 2.5 GB | all three parts at once |

Steps:

1. **Natural voices** (Kokoro), in the desktop app and in the browser: for reading aloud, for each assistant, and for other programs (`/v1/audio/speech`).
2. **The Create page, the queue and the library**, with speech as the first kind: a text becomes a sound file. In the desktop app the library is a folder (`library` in the data folder, not in Documents,
   which many PCs copy to a cloud), with names that people can read; how each was made lies beside it in `about`. The app makes things itself, so its window may be closed. In the browser the page makes them
   and keeps them in the site's private storage, as WAV with 32-bit samples: that way the sound never passes through .NET. Downloads and creations share one queue class (`JobQueue`), each has its own queue.
3. **Pictures** with FLUX.2 klein. The engine library's picture service knows SD-Turbo only, shows no steps and cannot be stopped: that is fixed there first. Then `/v1/images/generations`,
   and an assistant's tool that draws.
4. **Changing pictures**: up to four of the library are the model for a new one, and what the user brings goes into the library first. The page turns any kind of picture into a PNG of at most 1024 x 1024 dots
   (the browser reads it, no pixel passes through .NET), so the engine needs to read only that.
5. **Create on another device of the hive**: the phone asks, the PC draws.
   - A device says in its offer which of its models make things (`DeviceOffer.Makes`). Whoever lends models lends these, too. Create names the device beside the model, and what is made is kept where it was asked for;
     the device that makes it keeps nothing.
   - `POST /hive/make` takes the `Creation` and answers with lines: how far it is, and at the end what it has become. Pictures to change are announced in the request, with their sizes, and refused if they are
     too many or too large before one is sent.
   - The files go beside that, as messages of their own on the session's bulk channel, in pieces, each with the id of its file. A sound is written while it is still being spoken. A piece that nobody expects is dropped.
   - In a browser no piece passes through .NET: the hive's code never looks into one, and hands it to `IPieceWire`. The web app's (`PageWire`) uses `SendAsync(Uint8Array)` and `RegisterInJS` of SpawnDev.Swarm 0.3.18.
     A test plays the phone in a browser, has a PC make a picture, a video that begins with it and ten minutes of sound, and compares every byte. 30 MB in one piece leave .NET's memory in the page as it was; through .NET it grew by 108 MB.
   - Not checked: a browser that makes things for others. It needs one with WebGPU.
6. **Video**.
   - The model: LTX-Video 2B 0.9.8 distilled (`LtxPipeline` in ML; 10.0 GB in the 8-bit files: transformer 2.2, text encoder 5.4, decoder 1.1, encoder for pictures 1.4). Its stages
     come one after the other, so its peak is about 4.5 GB at 704x480 and 97 frames, measured by ML on CUDA. Its licence (LTXV Open Weights License 0.X) asks companies above 10 million dollars
     a year to buy one, and the uses it forbids (Attachment A) bind whoever uses the model: Create says both, with a link to it, before the download. Wan 2.2 5B (Apache-2.0) may follow.
   - The file: `VideoFileEncoderGpu` of SpawnDev.Codecs makes VP9 in MP4 from frames on the chip, in the browser and on the desktop, with sound if there is any. No frame passes through .NET.
   - An `AiVideoEngine` in SpawnDev.AI beside the picture engine: one gate, room by `NeededBytes`, progress by stage, stop between steps, frames that stay on the device. SpawnDev.AI gets no codec
     (Data's decision: apps that only chat would carry 6 MB for nothing). It has `IAiVideoEncoder`, and BrainSpawn registers the one around SpawnDev.Codecs, on the desktop and in the worker.
   - In Create: words, size (704x480, 480x704, 480x320), length (1 to 5 seconds), seed; or begin with a picture from the library, which is what makes a drawn picture move. In the hive the
     phone asks and the PC makes it, with what step 5 has built: `Creation.On`, pieces, `Makes`.
   - SpawnDev.Codecs also writes MP3 and Opus: **done** for `/v1/audio/speech` (MP3 without a wish, as OpenAI's). For the library: open. FLAC in both directions since SpawnDev.Codecs 1.1.22.
   - Sound files of other programs are written down at `/v1/audio/transcriptions` (WAV, FLAC, MP3, Ogg Opus). GeForce 940MX: 150 s of sound become an MP3 in 3 s and an Opus file in 80 s; Opus is made and read packet by packet.
7. **Speech with a voice of one's own** (ZipVoice). Nobody's voice is to be used without their knowing, so:
   - The voice comes from a recording that is made in the app, never from a file. What is read aloud says "This is my own voice, and I agree that this device may speak with it", and Whisper listens
     whether it was said: in the desktop app on the server's side, in the web app in the page.
   - The recording is a thing in the library like the others (kind `recording`): it can be heard, and deleted. Speech names it as its source, as a changed picture names the first one, so it goes
     to another device of the hive the same way, and is not kept there.
   - Other programs do not get these voices (`/v1/audio/speech` knows the 28 natural ones). Every sound file of the library says in itself that it was made by AI.
   - After each part Whisper hears what was said, if it is there, and a part with wrong words is said again: with some seeds the model says others.
8. **3D** from a picture or from words: TRELLIS.2 in ML (`Trellis2ImageTo3D`; 11 GB with what it needs; 3 GB peak on CUDA and 40 s on an RTX 4070, 148 s in Chrome there). It gives a GLB file with its
   colours. TRELLIS.2 itself is MIT, the model that looks at the picture has the DINOv3 licence, and the one that cuts out the object (RMBG-1.4) is not for commercial use: the page shows the terms.

PIGEON's chip has 2 GB, so none of the picture models runs there. Its tests use a toy with SD-Turbo's three files, as the Story toy is one for chats; the real models are tried on
BrowserStack's Macs and on a PC with 12 GB. On a Mac with 16 GB, in Chrome, a picture of 512 x 512 takes FLUX.2 34 s once it is loaded. Private windows of Chrome take no file above 2 GB, so
these models need a normal one.

**SpawnDev.ILGPU.ML 5.8.84 is the least for a release with pictures** (Tuvok, 2026-12-24): readers before it did not survive every file. `Files_that_are_made_to_hurt_do_not` sends the server four such
files, and it still answers afterwards.

## Training

`GgufLoraTrainer` already fine-tunes llama3.1:8b on a 12 GB card, checked against PyTorch. BrainSpawn adds what surrounds it: choose a model, bring data (JSONL, CSV, chat formats, or
your own chats), preview the exact tokens and which are learned, start, watch loss and memory, stop and save, resume, compare base and tuned side by side, and use the adapter in chat or
export it as PEFT.

Said plainly in the UI: LoRA only. Llama, SmolLM2 and Qwen3 have been seen to learn. Full fine-tuning, QLoRA variants, GRPO, vision / audio / diffusion training and merged GGUF export do not
exist in our libraries yet. Training takes the whole card, so no model answers on that device meanwhile.

**Where it stands.** The desktop app teaches models from files and from the user's chats: `AiTrainingEngine` in SpawnDev.AI (which part of an example is learned, a tenth kept aside, the best round
comes back), `School` in BrainSpawn.Brain (one lesson after the other, what came of them), and the Train page. A GeForce 940MX with 2 GB teaches Qwen3 0.6B short examples of up to about 400 tokens.
Open: longer examples there (the loss is worked out for a whole example at once; ILGPU.ML does it in parts after 5.8.85), and training in a browser, for which the same version reads the model
from a stream.

### Assistants that learn

From Vertex (`Docs/Training.md`, `Brain/TrainingLog.cs`, `Vertex.Tests/Training`), our Minecraft companion, which has run every step below on an RTX 2060 12 GB except the
nightly automation. Its live adapter took strict tool choice from 59/100 (plain model, tool names only) to 100/100 and honesty on unseen events from 17/20 to 20/20, with a prompt about
half the size of the full tool list's.

| Tier | What it holds | Vertex | BrainSpawn |
|---|---|---|---|
| In the moment | What just failed or was corrected in this chat | `DangerLearner` | Chat context |
| Memory | Facts, episodes, lessons, searched by meaning | `VertexMemory` over `AiMemoryStore` | M2 |
| Adapter | How to behave: which tool, what form, what tone | v2.2, live | Built in M5, started by the user |
| Nightly | The day's examples trained in, tested before use | Planned there, not built | After M5, off by default |

What Vertex learned the hard way, taken over as rules:

1. **Record exactly what the model saw.** Its log keeps the engine's own prompt and reply token ids (`AiChatEngine.PassObserver`). A template that differs between training and use is the
   commonest way for an adapter to do nothing.
2. **The model never judges itself.** In Minecraft the game is the judge. Here it is a tool that succeeded or failed, a reply the user edited, or a thumb up or down. No signal, no example.
3. **Never train on its own output by accident.** Every line names the adapter that wrote it.
4. **Hold out whole sessions, and test on things not in the data.** v2.1 scored 25/25 on held-out lines that were nearly the same as its training lines, and had learned a garbled sentence.
5. **A gate before the swap.** A new adapter replaces the old one only if it beats both it and the base model on a fixed check. The old one is kept for one-click return.
6. **Keep the old data in the mix**, or each run forgets the one before.
7. **One lane for the GPU, and a tool called inside a reply already holds it.** Asking for it again waits forever; it happened.

**Privacy.** An adapter is a copy of what it was trained on, so:

- Learning from chats is off until switched on, per assistant, and the examples can be read and deleted before a run.
- Deleting a chat or memory that was trained on marks the adapter out of date and offers to rebuild it without that data. Deleting only the text would not make the assistant forget it.
- Exporting or sharing an assistant leaves its adapter and memory out unless the user adds them.

**How it is built (first version, desktop app only).**

- *Marks* (`Mark`, one file each in the data folder): the user presses "good" under an answer, or writes a better one, which then stands in the chat as a version of its own. A mark holds the very
  words the model got (instructions, notes, tools, the chat until then) and which of its own earlier answers are only there to be read. The chat remembers what an answer was given with, because
  notes and tools change. An answer that was cut off can only be rewritten: as an example it would teach to stop in the middle.
- *Whole chats are the test.* About one chat in five is kept aside, and never changes sides. It takes 8 answers to learn from and 2 for the test.
- *The coach* (`Coach`) always teaches the model as it was downloaded, from all marks, so nothing is forgotten from one time to the next (rule 6), and no assistant learns from an assistant.
- *The gate.* The best round is compared with the model as it was, and with what the assistant has now, on the answers kept aside. If it is not better than both, it is thrown away, and the page
  says so with the numbers. Otherwise the assistant answers with it, and "as it was before" is one press away.
- *When to stop.* A lesson ends when three rounds have not made a noticeable difference with the test: what a small model learns by heart after that, it pays for with other things it knew.
- *Forgetting.* A mark goes with its chat, and with its assistant. A note that is deleted is cut out of the marks. A version that has learned from something deleted is named as such, and goes on request.
- *What was learned is a copy of private words.* It is on no list for other programs, nor on the list of models to choose from. Only the assistant answers with it, also for the user's other devices.

Not in it yet: groups, assistants of other devices, "that was wrong" without a better answer, tools' results as a judge, the nightly run, and shortening what is too long for the chip.

## Hive

Built on SpawnDev.Hive / Swarm, as SpawnGen's is: pair by QR code and a 6-digit check, owner-signed membership, end-to-end WebRTC, hub.spawndev.com to introduce devices.

"Once a phone joins a desktop hive, it can then use models that device supports" has two readings. **Both are planned:**

1. **The phone uses the desktop.** Its model picker lists the hive's models, assistants included. This also replaces what Unsloth needs a Cloudflare tunnel or an unencrypted LAN port for.
2. **The desktop uses the phone.** The phone holds a model that fits it (speech, embeddings, a small LLM), which leaves the desktop's memory for the large one.

Models are placed whole, never split across devices (SpawnDev.Hive's decision).

### How it is built

`BrainSpawn.Hive` holds what is the same on every device (`HiveHome`): begin, invite, join, remove, leave, and asking another device. The desktop app keeps it in its server, so it is
there without a window; in a browser one tab has it for all of them (`PageHive`), because workers have no WebRTC. The page sees both as `IHive`.

- **What another device may ask** is a short list in one place (`Counter`): what is offered, a chat with an offered model or assistant, and how far that model is loaded. Everything else is refused, and
  nothing at all is served while lending is off. Requests are in Ollama's words, so both engines answer them with what they have.
- **Offers are kept.** A device that is away stays in the list with its models, marked as not connected. A question to it waits up to 15 seconds after a start, then says what to do.
- **A phone without WebGPU** starts with a model of another device, and sees those first on its Models page.
- **Trimming.** SpawnDev.RTC brings the desktop's WebRTC along (11 MB that a browser never runs). Since 2.5.21 the package leaves it out of a published web app by itself. The hive's browser tests run
  against the trimmed app, and fail when a message loses a field.

Steps, each with tests over real connections:

1. **Done:** pair by QR code, link and six digits; use each other's chat models; lend or not; one tab of several; remove and leave.
2. **Done:** real phones, with the real hub between them and this PC (`HivePhoneTests`, on BrowserStack): a Galaxy S20 with Android 10, whose browser has no WebGPU, chats with a model of the
   PC; a Galaxy S25 and a Pixel 9 lend their own models as well. The connections were direct.
3. **Done:** assistants of another device (`AssistantDesk`). The whole answer is made where the assistant lives, with its instructions, notes and tools; only the chat goes there, and text,
   steps and the question "may it use this?" come back. Off until its user turns it on. One loop (`Turn`) serves this and the device's own chats.
4. **Done:** a device downloads a model for another one, where its user has allowed that with a switch of its own. "Fastest device" in the choice of models has the hive find the
   device for each answer: SpawnDev.Hive's planner decides on the device that asks, from how busy and how fast the others say they are. When one goes away during an answer, the next one
   goes on where it stopped.
5. **Done:** the hive's models for other programs on the same computer, through the desktop app's Ollama address: `hive/<name>`, each once, however many devices have it. Not for
   devices that come in with a key: they are not in the hive, and nobody has lent them anything.
6. A second owner, so that a hive survives the loss of the first. Any owner can invite and remove devices, and make others owners. When the device that began the hive is lost, the owner that removes it takes
   its place, so nobody who finds it can sign anything any more. What two owners change while they are apart: only one list can count, and the device whose list does not makes its own changes again on top of
   the other one, so nobody who was removed comes back. Whoever has the first place always signs the list that counts: a new device can check only what comes from there. When two owners have both taken the first place, no rule can tell the thief from the user: each device asks, and shows letters to compare. Needs
   SpawnDev.Swarm 0.3.19 and SpawnDev.Hive 0.3.11 or later.

7. **One chat over many devices.** An assistant may have its model on another device, a group chat uses the model of each, and since 0.3.0 what an assistant wants drawn is drawn by another device when this one
   has no model for it. To be shown with real computers: at least four, two of them here and two elsewhere (BrowserStack), models on most of them, several assistants and a picture in one chat. To look at: does every device
   see every other one and its models, which one does "Fastest device" take when several ask at once, what happens when one goes away during an answer, how long until a new device sees all
   offers, and which connections are direct. Pictures and recordings of it are kept for the README and the website.

**Risk to settle early:** SpawnDev.Hive's phone milestone (M3) has not started. Chrome for Android has long had no SharedWorker; our client falls back to a dedicated worker, but nobody has
run a hive member on a real phone. A phone also stops a page it moves to the background, so a phone is a helper that may vanish, never the only holder of anything.

## UI

The layout people know from this kind of app, in our own design:

- **Sidebar:** New chat, Assistants, Models, Create (images, video, audio), Train, Library, Hive; then Projects and recent chats; profile and Settings at the bottom. Collapses; a drawer on phones.
- **Chat:** composer with a `+` menu, permission and tool switches, model and thinking picker, microphone; context meter; collapsible thinking and tool calls; branches, edit, retry.
- **Models:** Discover / On device, a list and a detail pane, one row per quantization with its fit.
- **Settings:** General, Appearance, Models and storage, Server and API keys, Assistants and memory, Tools and MCP, Hive, Updates, About (build, versions, "copy build info").
- **Command palette:** Ctrl+K.

**Themes:** follow the system, dark when the system does not say, or a fixed choice. The theme is set before first paint, so there is no flash. Every colour is a variable with a light
and a dark value, and contrast is tested in both.

## Clean-room rule

Unsloth's app code is **AGPL-3.0**; BrainSpawn is MIT. SpawnGen's `docs/CLEANROOM.md` rules apply:

- **Allowed:** using the app, its public documentation, changelog and screenshots; specifications; permissively licensed code with its notice kept.
- **Not allowed:** reading or copying its source, CSS, text, icons, mascot or colours.

This plan was written from public documentation only.

## Hosting

- **brain.spawndev.com on GitHub Pages**, deployed by a workflow as SpawnGen's is. `*.spawndev.com` is a wildcard to the main site today, so `brain` needs one explicit CNAME to
  `lostbeard.github.io`. An own domain also lets the app live at `/`.
- Pages refuses files over 100 MB and cannot set headers. SpawnGen's `gzboot.sh` solves the first; the service worker our ML demo uses solves the second (multi-threaded Wasm needs it, WebGPU does not).
- Models never come from Pages: Hugging Face and models.spawndev.com, as now.
- If Pages becomes the limit, R2 with a small Worker is the next step; nothing in the app depends on the host.
- Published trimmed, not AOT: the heavy work runs in WebGPU shaders, and AOT makes the files much larger. With the AI libraries the site has about 25 MB of files.

## Library work

Found by reading the code at today's master. Each goes to the library's owner; BrainSpawn does not work around it.

**SpawnDev.AI (Data)**

| Need | Today |
|---|---|
| Ollama: `/api/copy` | Missing. `/api/embed` and `/api/embeddings` come after 1.5.6 (ours). `/api/pull`, `/api/delete` and `/api/ps` come with 1.5.6 (ours). |
| One tool result that is longer than the context | The decoder cuts the beginning of the prompt, system prompt included. The result should be shortened instead. |
| OpenAI: `/v1/audio/speech`, `/v1/audio/transcriptions` | In BrainSpawn itself, not in the library. `/v1/responses`, `/v1/completions` and `/v1/embeddings` come after 1.5.6 (ours). |
| Pictures and audio in a chat message | `AiChatMessage` is text only. ML's `Gemma4MultimodalPipeline` takes both. |
| MCP client | Missing (server only) |
| Image engine beyond SD-Turbo; a video engine | `AiImageEngine` is SD-Turbo only. ML has FLUX, SDXL, LTX-Video and Wan. |
| Models in several files (Qwen4) | Done on `worf/split-models` (5010a50), approved by Data for 1.6.0; merged when ILGPU.ML 5.8.86 is out. Data tries one of full size, and measures the fixed budget of 4 GiB in browsers, which mixtures of experts do not need as a whole. Models in other programs' folders are still left out when they are in several files. |
| `SpawnDev.AI.Hive` as a NuGet package | Agreed: comes with the next version, with the same number as SpawnDev.AI.Server |
| Assistant and voice library types | In the demo project |
| Training log and GPU lane | `TrainingLog` and `GpuLane` are in Vertex. Both apps need them, so the general part belongs here. |

**SpawnDev.ILGPU.ML (Tuvok):** training for the qwen and gemma families; a GGUF writer and adapter merge (none exists); and what models need that people download. Tuvok has this list since 2026-12-25 (TJ: every gap in what we support
goes to him, and onto the plan) and keeps it in ML's `Plans/gguf-kinds-2026-12-25.md`, with the order of the work. "Next" is ML's version after 5.8.85.

| Need | State with 5.8.85, and what comes |
|---|---|
| Long prompts on the general engine (lfm2, gemma3, gemma4, qwen35) | 5.8.85 reads them in one pass, and LFM2 1.2B with about 1,700 tokens reset the driver of a GeForce 940MX. Done in 5.8.86-local.1, in parts: 1,435 tokens at 112/s, no reset. |
| Logits of the last position only | Gemma 3 270M ran out of 2 GB with the same prompt. Next. |
| Q5_K | Unsloth's Qwen3.5 0.8B "Q4_K_M" has parts in it and is refused by 5.8.85. Done in 5.8.86-local.1, and the small IQ formats too. |
| From the header alone: does the kind run, on which engine, can all tensors be read, does it fit | `GgufSupport.Of` is in 5.8.86-local.1 and asked before every download here. `GetFitAsync` (memory, storage): next. |
| Qwen4 35B-A3B (qwen4exp: 20 of the 100 most downloaded), Gemma 4 E2B and E4B, gpt-oss | Next. |
| Larger Qwen3.5 to 3.8 (qwen35: 28 of the 100) | Known to the engine, only the 0.8B is checked. Tuvok checks the 9B. |
| Right tokens for code and numbers | 14 to 20 % of the tokens of C# source are others than the originals'. Next; Gemma 3 still differs with several spaces in a row. |
| qwen35moe (6), muse-glimmer (3), inkling2_loop (2), qwen3vl (2), qwen3moe, lfm2moe, deepseek41, hunyuan-dense, k2-horizon, nemochonk, Gemma 4 26B and 31B | Not supported by 5.8.85. ML's master builds qwen35moe, qwen3moe, qwen3vl, muse-glimmer, lfm2moe, hunyuan-dense and k2-horizon, none of them compared with another engine yet. |

**SpawnDev.Hive (Seven):** the phone milestone.

**Photino library:** tray icon and window re-creation. The SpawnJS port sits in `L:\Projects\SpawnDev.SpawnJS.Photino` and is in neither git nor NuGet. It needs a repo before anything can depend on it.

## Milestones

Each ends with something installed or opened by a person, green tests, and screenshots of every page looked at in light, dark, desktop and phone sizes.

| | Delivers | Done when |
|---|---|---|
| **M0 Shell** (done 2026-12-23: v0.1.0 updated itself to v0.1.1 from GitHub) | Solution, theme, empty pages, tray, start with Windows, installer, self-update, web deploy, CI | An installed build updates itself from one real GitHub Release to the next with settings kept, and brain.spawndev.com serves the same UI |
| **M1 Chat and models** | Find, download, manage, chat, settings, the API server | A clean PC goes from Setup.exe to a first answer without a terminal, and the Ollama CLI, an OpenAI client and Claude Code work against it |
| **M2 Assistants** | Assistants, memory, voices, group chat, MCP client, permissions | An assistant recalls a fact in a new chat after a restart, and one without a tool cannot be talked into using it |
| **M3 Hive** | Pairing, shared models and assistants, offloading | A real phone chats through the desktop's model, and the desktop uses a model on the phone |
| **M4 Create** | Images, video, audio, gallery, queue | Each kind runs on the desktop and in Chrome from an empty cache |
| **M5 Train** | Data, LoRA training, monitor, compare, export; assistants that learn from chosen chats, with the gate | A tuned adapter beats its base model on held-out examples, made entirely in the UI; an assistant's worse adapter is refused |
| **M6 Further** | Projects with documents, compare view, outside providers, web search, scheduled tasks, code sandbox | Chosen from PARITY.md once M1 to M5 are in use |

The hive comes before Create (TJ, 2026-12-23): it is what nobody else has. It needs SpawnDev.AI.Hive as a package.

## Decisions

| | Decided by TJ, 2026-12-23 |
|---|---|
| Names and structure | Left to Worf |
| `brain.spawndev.com` | CNAME to `lostbeard.github.io`, in place |
| Signing | Try SignPath Foundation (free for open source). Builds are unsigned until it is granted. |
| Order | Hive (M3) before Create (M4) |

Taken as the default unless TJ says otherwise: Windows x64 first, with Linux and macOS kept compiling in CI and released later, because the tray and start-up are per-platform work.

## Phones and headsets

No hive member has run on a phone yet, and SpawnGen crashed on TJ's Android 10 phone (cause not known; its web runtime is about 91 MB). So the web app starts small, and its first
feature is a **device check** (`#/device`): it tries a .NET worker, WebGPU compute, storage and WebRTC, and saves each step before it starts. A step that kills the page is named on
the next visit. The AI libraries are only added once there are reports from real devices, and then loaded so that a device that cannot take them still gets the app.

Devices to test: the Android 10 phone, a newer phone, a Quest 3, a Lenovo Android tablet.
BrowserStack adds real Macs (Apple graphics, WebGPU buffers up to 4 GB), run with `BRAINSPAWN_REMOTE=mac`. Measured there on 2026-12-23: two peers in one page do not connect directly,
and a STUN server does not change that over IPv4 (ours and Google's alike), so hive tests between those Macs run through the hub's TURN relay. The device check calls this unclear, not a failure.

### Where step 8 (3D objects) stands, 2026-12-24

- **It works in the app**, with SpawnDev.AI `worf/3d` (packages `1.5.6-local.worf31`). In Chrome on a Mac with 16 GB (WebGPU, BrowserStack) an object takes 12 to 13 minutes: rough
  shape 288 s, surface 270 to 290 s, colouring 160 to 173 s, the rest a few seconds. It has 149,250 triangles and 7 MB. The 11 GB are there after 2 to 16 minutes.
- **The same seed gives nearly the same object, not the same file** (6,591,640 and 6,584,448 bytes on that Mac). The page says so.
- What the cut-out leaves of a shadow becomes a plate under the object. SpawnDev.AI clears what is fainter than 26 of 255: the mushroom of the second run stands free.
- The view in the library is three.js, vendored, with its own light and shadow. It turns with the pointer, the wheel and the arrow keys.
- **Not checked:** the desktop app with the real model (it needs a chip with more than this PC's 2 GB), and Safari.
- Open: from words in one step (today: draw a picture first, then make the object from it), other formats than GLB, a preview while it is made.

### Where step 7 (own voices) stands, 2026-12-24

- **It works in the app**, with SpawnDev.AI `worf/own-voice` and `worf/video` together (packages `1.5.6-local.worf29`). In Chrome on a Mac with 16 GB (BrowserStack, one of
  Kokoro's voices played into its microphone): 7 s of speech were ready after 13 s with loading, all words right. Intel HD 620, OpenCL: 5.6 s of work for each second of sound, and
  text for 21 s with 1% of the words wrong, at the pitch of the person (115 and 121 Hz; another voice has 197).
- **Not on a slow NVIDIA chip yet.** On the GeForce 940MX, Windows resets the driver as soon as recording and new sound have more than about 1000 frames (10.7 s): `ScatterND` of ILGPU.ML 5.8.84 compares
  every update for every output. Tuvok has rewritten it, for the version after 5.8.85. **No release with own voices before that version is in, and own-voice-test is green on that chip.**
  Measured on 12-25 with `MeasureLaunches()` of ILGPU 5.4.100-local.1 (Intel HD 620, OpenCL, 92 letters): `ScatterND` takes up to 863 ms in one launch and half of all chip time, every other kernel
  at most 31 ms. The same with ILGPU.ML 5.8.86-local.1: at most 32 ms on the Intel chip and half the chip time; on the GeForce 940MX at most 15 ms, **no driver reset**, 11 s of work for 5.2 s of sound.
  own-voice-test is green there with that version (13 of 13): 21.8 s of sound in 32.7 s, no word wrong, and it sounds like the one recorded (0.86; another person 0.13). With Whisper beside it, 294 MB of the 2 GB stay
  free. What is left before a release with own voices: ILGPU.ML 5.8.86 itself, and the page with it in the app.
- The same day showed why Kokoro lost the driver with long texts: too much work queued without a wait, not one long kernel. When ML waits in time, SpawnDev.AI's short parts for slow chips can go. They cut
  sentences: "and put the butter" was heard as "input the butter".
- What a voice may be used for is not checked beyond the consent and the note in each file. Whoever records somebody else has to have them read the sentences.
- Open: assistants that read aloud with such a voice, Chinese (the model knows it, the parts and the listening are for English), ZipVoice for other programs (`/v1/audio/speech`).

### Where step 6 (video) stands, 2026-12-24

- **It works in the app**, with SpawnDev.AI `worf/video` (packages `1.5.6-local.worf28`, with `data/ai-next` merged in). Made in Chrome on a Mac with 16 GB (WebGPU, BrowserStack), 704x480:
  49 frames in 90 s with loading and 68 s the second time, byte for byte the same file; 25 frames from a picture in 42 to 46 s. The whole model is there after about 100 s.
- **A flat drawing stands still.** The same drawing as a JPEG file of low quality moves, and so does the clean one when three sentences describe the movement. LTX-Video has learned from frames of
  compressed videos. Tuvok builds that step into `LtxPipeline` (a number on `LtxCondition`, done on the chip); the app takes it over with that version and does nothing of its own until then.
- **Size of the web app**: SpawnDev.Codecs brings 29 MB, 22 of them shaders for all of its codecs. `leave-out.xml` leaves those out, and the library is trimmed: 27 MB with video, 32 MB before it.
- In the hive a PC makes the video, and the desktop app or the web app that asked for it keeps it.
- **Not checked:** a real video in the desktop app (this PC's chip has 2 GB; `video-test ltx-video cuda` is for a PC with 12 GB), and how much memory the encoder takes beside the model.
- Open: a route for other programs (`/v1/videos`), a live preview, sound.
- Tuvok, for pictures: with ML's next version `Flux2ReferencePrep.PrepareDeviceAsync` and the new `Flux2ReferenceImage.FromPrepared` let AiImageEngine shrink each picture as it arrives. The limit of 4096x4096 for all together then becomes one for each.
