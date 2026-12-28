# BrainSpawn: plans

## What TJ asked for

This comes before the detailed plan: when they differ, this counts. **Read it at the start of every session, and go through it before every release.** A new wish is added the same day, with its date. A point is done when it was seen
working in the released app, not when the code is written. A limit that is set "for now" is an open point, too.

| Since | What | State, 2026-12-28 |
|---|---|---|
| 12-23 | **Qwen 4 is the flagship.** It belongs on public pages: in BrainSpawn on the desktop AND in the browser. Say clearly what it needs, make it easy to use and easy to remove | On the recommended list from 0.3.8 on. Desktop: runs. **Browser: runs, OPEN is the speed.** Lore, 12-28, brain.spawndev.com 0.3.7, Chrome, RTX 2060 12 GB, UD-Q2_K_XL: downloaded in 7 minutes, answers right, but 2 tokens/s and 9 to 13 s to the first word of a short follow-up question. SpawnDev.AI's worker gives it 6.3 GB at most; with 11 GB the library's own page wrote 8 to 9 tokens/s. Data takes that limit out in 1.8.0. The larger version (UD-Q4_K_XL, 36.6 GB) fits into Chrome's storage, too, though Chrome does not promise to keep it when the disk gets full |
| 12-23, 12-28 | **Near parity with Unsloth Desktop, in features and in speed** | Features: PARITY.md, to be gone through again. Speed: measured for Qwen 4 only |
| 12-28 | (told to Data, for all of us) **BrainSpawn and the stack below it come first now.** Full support for the popular models, with the best speed we can give them, second only to quality. UI, ML and P2P have to be professional and powerful, nothing sloppy. No Python and no native engines such as llama.cpp | Rule. How many of the popular models run is counted in ILGPU.ML's Plans/gguf-kinds-2026-12-25.md; the pages are gone through at small sizes, too |
| 12-28 | Qwen 4 as good as in Unsloth Desktop on the same PC: 256k context, about 23 tokens/s | OPEN: 256k works at about 9 tokens/s, against 24.5 in Unsloth Desktop (its log, MTP off). Needs the K/V store that grows (Tuvok). **32k is not level either:** 22 to 24 here, 35.7 in Unsloth's log with MTP on. The questions were different ones, so Lore compares both apps with the same questions. Two things to use when they are out: the list of popular experts, without which we have always started Qwen 4 (public in ML 5.8.88; 142 instead of 172 ms a token in Chrome with a large pool), and SpawnDev.AI 1.8.0's warm-up (`WarmAsync` in the page, `EnsureReadyAsync` on the desktop) with the exact system text, tools and `think` of the chat, after a model is chosen and for each new chat, never during one |
| 12-25 | A longer list of recommended models, among them Qwen 4 and Gemma 4 | Both are on it from 0.3.8 on (Gemma 4 E4B, Qwen 4 35B in two versions) |
| 12-28 | The popular models that Tuvok added support for are on the recommended list, too, for example Inkling 2 Mini | **OPEN**: Inkling 2 Mini gives llama.cpp's words since 12-28 (Tuvok, real file, about 18 tokens/s with ML 5.8.88), its trial in BrainSpawn is to come (Lore). To try after it: Qwen3.5 0.8B, LFM2.5 1.2B, Gemma 4 E2B and 12B, Ministral 3 3B, Phi-4-mini, SmolLM3 3B, LFM2 8B-A1B, gpt-oss 20B |
| 12-28 | The model search needs filters and sorting: there are too many models without them | In progress for 0.3.8. There are four filters today (works here, fits or under 2 GB, thinks, tools), and no sorting. To come: sort by downloads, likes, date, size and name; filter by size, maker, family and length of chat |
| 12-25 | Search for models, choose the version (quantization), see if it works and fits | Done. TJ did not find the button for the versions (12-28), so it is called "Choose a version" from 0.3.8 on |
| 12-24, 12-28 | An estimate never blocks or limits anything. It may only warn. Only a real failure or a fact stops something, and then the app says exactly why | Desktop: done in 0.3.7. Browser: the assumed 4 GB are gone in 0.3.8. **OPEN** there: every chat has 4,096 tokens, and SpawnDev.AI's 6.3 GB (Data, 1.8.0) |
| 12-28 | Adaptive: use much memory when there is much, do the best with little | Partly: Automatic follows the memory, steps down after a failure. Chat memory is still reserved in one piece |
| 12-28 | Show what our ML stack can do, and push it as far as it goes. A limit that the libraries don't have is a fault | Go through it for each new library version |
| 12-23 | Pictures in a chat, as in Unsloth Desktop (part of the parity) | **OPEN**: BrainSpawn's chats are text only. The library reads pictures for Qwen 4, Qwen3.5 0.8B, Gemma 4 E2B and Inkling 2 Mini, checked with real files. Data builds the chat's side of it (Plans/pictures-in-a-chat.md in SpawnDev.AI), then the page here |
| 12-28 | Settings for each model as in Unsloth: context, K/V type, memory for experts, MTP | In progress for 0.3.8 |
| 12-28 | Dory 2.0, Qwen 4 and Gemma 4 named in the README | Done |
| 12-23 | Easy to install, updates itself, light and dark follow the system, layout much like Unsloth Desktop | Done |
| 12-23 | Chat, server for Ollama's, OpenAI's and Anthropic's programs, training, pictures, video, sound, tools (MCP), assistants with memory, hive of several devices | Released with 0.3.0; compare PARITY.md |
| 12-23 | A weak device in the hive lets a stronger one do the work: a phone that joins uses the models of the desktop | Works: five computers in one chat (12-27), and on 12-24 real phones of BrowserStack with a model of the PC: Galaxy S20 with Android 10, Galaxy S25, Pixel 9. **OPEN**: again with the version of today, and on TJ's own devices (old phone with Android 10, a newer one, Quest 3, Lenovo tablet) |
| 12-23 | Assistants with a name, a persona, a history and a memory of their own | Released with 0.3.0 |
| 12-23 | Starts with Windows, has a tray icon; find, download, load, manage and delete models | Done |
| 12-28 | Compare with Unsloth Desktop itself on NV1080: same model, same settings, side by side | Speed of Qwen 4 is measured against TJ's session there. **OPEN**: a comparison of the answers and of other models |
| 12-27 | (told to Lore, watching the desktop app on NV1080) Text larger than it should be, things overlap, things do not fit, and the chat does not scroll along by itself | Partly: since 0.3.0 the window allows for the display's scale (125 % there) and a chat follows what is written (01f9158). Whether TJ saw it before or after that is not known. **OPEN**: go through every page and a chat at the app's own window size, about 1010 x 650, with nothing scrolled by the script |
| by 12-28 | (told to Lore) Test the hive with several PCs here and two or more of BrowserStack. "Not a rush" | Done 12-27: NV1080, PIGEON and three Macs of BrowserStack in one chat |
| 12-28 | (seen in Lore's test) In the browser, Qwen 4 cannot be deleted while it is loaded, and the bin does not ask first | In progress for 0.3.8: the page unloads it first, and asks from 1 GB on. To be repeated with the real model |
| 12-28 | (seen in Lore's test) Qwen 4 takes about 2 minutes to its first word after each load, on NV1080 | Most of it is the disk: Unsloth Desktop took 114 s for the same file from the same disk (its log, one load), we take 113 to 120 s. **OPEN**: keep the experts in memory when only the length of the chat changes (Tuvok), and show how far the loading is |
| 12-28 | Statistics of every test run, and those of each release kept, so that we see when something gets slower or faster. (Told to Tuvok and Data before) | Runs are recorded, but mostly without times, and hardly any speeds. **In progress**: a script that runs a suite, records its time, its slowest tests and speeds, and compares them with the last run and the last release. No release without that comparison |
| 12-27 | Finished work goes to master, the website and an installer the same day | Rule |
| 12-27 | The best screenshots and recordings in the README, on the website and in posts | README has pictures; website: the video of five computers; posts OPEN |
| 12-28 | Plain, natural English everywhere | Rule |
| 12-24 | Models with non-commercial licenses may be offered, with their terms shown before the download | Done |
| 12-28 | Code that SpawnDev.AI's other users need belongs in SpawnDev.AI | Rule; FarHeader is to be replaced by the library's functions |

## Where the details are

- [Plans/PLAN-BrainSpawn.md](Plans/PLAN-BrainSpawn.md): how it is built, what was measured, and the milestones.
- [Plans/PARITY.md](Plans/PARITY.md): feature by feature beside Unsloth Desktop.
