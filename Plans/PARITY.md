# Feature comparison with Unsloth Desktop

Unsloth's side: its public documentation and release notes up to v0.1.943-beta (2026-12-28), read on 2026-12-29. Of v0.1.940 only the first part of the notes was read. Our side: the
branch `warm` on 2026-12-29, which is more than the released 0.3.11.

**Engine today:** `yes` = in a released library. `part` = works with the stated limit. `no` = has to be written. **When** is the milestone in [PLAN-BrainSpawn.md](PLAN-BrainSpawn.md);
`open` = it will come, without a milestone yet. Nothing is left out: "There is nothing Unsloth can do that we cannot do" (TJ, 2026-12-29).

## Run and chat

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Chat with local GGUF models | yes: llama, qwen2, qwen2.5 and qwen3 on the fast decoder; gemma4, qwen4, lfm2, mistral and others on the general engine | M1 |
| Qwen4 35B-A3B on a 12 GB card, experts in system RAM | yes, in the desktop app since 0.3.8, up to 256k tokens; slower than Unsloth Desktop on the same PC (figures in [PLANS.md](../PLANS.md)). In the browser it runs, too slowly for daily use | M1, speed open |
| Settings for each model: length of the chat, precision of the chat memory, memory for experts, MTP | yes, in the desktop app (0.3.8) and in the browser (`warm`); 8 bits for the chat memory on `try-meanings` (Qwen 4 35B on an RTX 2060: the answers right, a saved chat of 29,307 tokens takes 437 MB, one of 28,770 with 16 bits 720 MB) | M1 |
| Faster with drafts: MTP, small draft models | MTP for Qwen 4: yes; small draft models (Gemma 4): no, an idea to be measured | later |
| Going back to a long chat without reading it again | yes, in the desktop app (`try-meanings`): what the chip has read of a chat is saved while another one is on it, up to 8 to 16 GB, and deleted with the chat and when the app is quit, unless the user wants to keep it. GeForce 940MX, SmolLM2 360M, 2,800 tokens: first word after 0.8 s instead of 21 s; RTX 2060, Qwen 4 35B, 30,045 tokens: 2.6 to 3.4 s instead of 35.6 to 40 s, and 100,045 tokens: 11 to 16 s instead of 166 to 172 s (Data, in the library). In BrainSpawn's own window, same card, 234,278 tokens: back after 22 s, a second chat of 28,770 tokens saved on the way, instead of 891 s. After a restart of the app the same chat was read from a slow USB disk in 46 s (01-02). In the browser: open | M1 |
| *(ours)* The model is loaded while the user writes the first message | yes (`warm`) | M1 |
| Other very large MoE models (DeepSeek V4.1 and up), offload to SSD | no; Qwen4's expert cache is the groundwork | later |
| Safetensors and MLX language models | part: Qwen3 safetensors only; MLX no | open |
| Thinking shown and switchable, effort levels | yes: "Think first" beside the model, on every API route too; the models here know no levels | M1 |
| Formulas in answers (LaTeX) | yes, drawn by the browser (MathML); what is not known is shown as it is written | M1 |
| Automatic sampling defaults per model, presets | part: the model's own parameters on the Ollama routes; instructions, choice of words and length in the chat settings, kept under names as presets | M1 |
| Pictures, audio, video, PDF and DOCX in chat | PDF, DOCX, XLSX, PPTX, OpenDocument and text: yes, with the passages that each question used. Pictures: yes (`warm`), in the desktop app and the browser, in groups and for lent assistants, with models that see. Recordings and videos: as the text of what is said, with times (`warm` since 01-02); no model here hears sounds or sees a film itself | M1 |
| Several models loaded at once | yes: `ModelResidency` | M1 |
| Repair of malformed tool calls | part: several call formats parsed | M2 |
| Compare models side by side | yes | M5 |
| Automatic context compaction | yes: when a chat gets too long for its model, the model gets the beginning as a few of its sentences, for lent assistants and groups too; the chat keeps every message. Open: changing which ones | M2 |
| A meter for the room that is left in a chat, with a button to compact it, and a threshold for each chat | meter: yes (`warm`), from a quarter full on, corrected by the engine's own count; compacting happens by itself, without a button or a threshold | M6 |
| Temporary chats that are not kept | yes: nothing of them is stored and no notes are taken, also by an assistant on another device of the hive; one can still be saved | M6 |
| Follow-up questions with choices | yes, on `warm` since 01-01: an assistant with the tool "Ask you a question" asks back with answers to choose from, and the user can write another one or skip it. Measured on 01-01: Qwen3 0.6B and 1.7B ask when something is open, but mostly in their text and not with the tool, whatever its words; larger models not measured yet | open |
| Side panel in a chat: files, changes, steps, side chat; Git | steps of tools: yes, in the answer; the rest: no | open |
| Chats taken over from other apps | yes, on `warm` since 01-01: ChatGPT, Claude and Open WebUI, with every version of a question and an answer, without pictures (Plans/chats-of-other-apps.md) | M6 |
| Prompt queue, branches, edit, retry, export | yes: questions wait for their turn; an edited question and another answer stand beside the first ones; a chat as a Markdown file | M1 |
| Sidebar: pages pinned or under "More", chosen by the user | yes (`warm` since 12-31) | M6 |
| Command palette, shortcuts | yes: Ctrl+K searches chats, pages, models and commands; keys for a new chat, the sidebar and the settings | M1 |

## Models

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Hub search, quantization picker, download | yes: Hugging Face, also without a search word, sorted and filtered, with trending and newest ones, favorites, the license and signs for what works and what fits; models behind an account and models in several files no | M1 |
| Fit estimate before loading | yes, in the desktop app and for the devices of the hive: fits, just fits, too large, before the download; in a browser the memory a model needs | M1 |
| Models by their Ollama names | yes, desktop: `llama3.2:1b` on the Models page and with `ollama pull` | M6 |
| Finds models already downloaded by other apps | yes: Ollama, LM Studio, Hugging Face's cache (0.2.0, desktop) | M1 |
| Delete models, manage cache | yes: delete, with a question from 1 GB on, also while the model is loaded; asking what to delete when there is no room: planned with the team | M1 |
| Says when a downloaded model has a newer version | yes: the Models page says so, and the user decides (`warm` since 12-31). Not found in Unsloth's documentation | M1 |

## Serve

| Unsloth Desktop | Engine today | When |
|---|---|---|
| OpenAI chat completions and responses, Anthropic messages | yes | M1 |
| OpenAI embeddings, audio | embeddings yes (`all-minilm`), `/v1/audio/speech` yes, `/v1/audio/transcriptions` yes, with the times of sentences and as subtitles (SRT, WebVTT) | M1 |
| **Ollama-compatible server** | chat, generate, embed, tags, show, pull, delete, ps; copy, create and push missing. Unsloth connects *to* Ollama; its docs do not describe serving that API. | M1 |
| API keys, network access switch | done: off by default, a key for each device | M1 |
| Limits of tokens for each day, week or month | yes, for the key of each device in the network (`warm` since 01-02); what a model still has in memory is not counted again. An answer that the device stops counts as far as it came. Not counted: embeddings, pictures and speech. None for programs on this computer | M1 |
| A firewall for what chats and tools can reach | part, on `warm` since 2027-01-02: a list of websites that the web reader of the desktop app may open, or may not, checked at every redirect, also for the other devices of the hive. Code that a model writes has no network at all. Tools only do what the user has ticked. Missing: limits for tools of others (MCP), which are programs of their own | open |
| Remote access through a Cloudflare tunnel | yes, by the hive: end-to-end encrypted, no public address | M3, done |
| One command to start Claude Code, Claude Desktop or Codex on a local model | part, on `warm` since 01-01: a button in the settings of the desktop app starts Claude Code in a folder with a model of this computer. Tried with the real program and Qwen3 0.6B: its first question has about 13,000 tokens, it answered correctly, but on the slow processor of PIGEON that took 47 minutes. So it needs a graphics card, and a chat of 32,000 tokens or more. Codex and Claude Desktop: no; the README says what to enter there | M6 |
| Live monitor: tokens/s, GPU, memory, requests | yes, in the desktop app: who asks which model, tokens and speeds of the last 100 requests, models in memory | M1 |

## Assistants, memory, tools

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Assistants with templates and preferred models | yes: name, color, instructions, model and choice of words of their own; five ideas to begin with | M2 |
| Assistants with voices, group chats | yes: voices of the device and 28 natural ones (Kokoro, English), one for each assistant, which can read its answers by itself; group chats in turns, one asked by name, on among themselves a round at a time | M2 |
| Characters: a page of their own, with a picture, a description and greetings; cards from other programs (PNG, JSON, CHARX); a lorebook (facts that come in when their words do); who the user is in the story; reply order; views as a stage or a visual novel | part, on `warm`: the page, a picture, description, several greetings, facts that come in when their words do, several names and descriptions for the user, cards read (PNG, JSON, CHARX) and written (PNG, or JSON without a picture), a model and a voice of its own, several in a group, and who of them answers; views as a stage or a visual novel: no | M6 |
| Memory, personal and per project | yes, per assistant: notes of what the user writes about themselves, a page to see, change, pin and forget them; those that you let share have one memory together | M2 |
| MCP servers as tools | yes: at an address everywhere, and as programs in the desktop app; "mcpServers" files can be pasted; signing in with a browser (OAuth): yes, where a server takes new clients by itself; pictures, sounds and files as results: shown in the answer and to save (`warm` since 01-02), the model is only told of them. Open: a model that sees gets the picture itself; prompts and resources | M2 |
| Permissions: ask, risky only, automatic, full | yes: an assistant has the tools the user ticks and no others, whatever it is told; ask always, when risky, or never, and "allow in this chat" | M2 |
| Tools of its own | yes: a clock and a calculator | M2 |
| Skills | partly, since 0.4.0 | Written on a page or imported from other programs (SKILL.md, zip), exported, and chosen with "/" in a chat. An assistant can have skills of its own (on the website since 2027-01-01), and a question gets what fits it from the texts that came with a skill. In the desktop app, BrainSpawn can also choose a fitting one by itself. These three come with the next installer. **Missing:** choosing in the browser (on trial, Plans/skills.md) and in other languages than English, scripts (need the sandbox). Plans/skills.md |
| Web search, deep research | part: Wikipedia as a tool that asks before anything is sent and links what it read, in the browser too, and any web page in the desktop app and in a browser that has one in its hive (`warm` since 12-30). Search with a key of your own (Tavily, Brave in the desktop app) or your own SearXNG since 12-30, too. Research (a few searches, up to six pages, an answer with numbered sources) since 12-30 (Plans/web-search.md) | M6 |
| Code execution in a sandbox | part, comes with the next version: Python and JavaScript, as a tool of assistants and with a button on code in an answer, also with the tables of a chat. Charts and files that a program makes are shown in the answer and can be saved. A program reaches no files and no internet, and only its own worker or process ends with it. Missing: other files than tables, a page (HTML) beside the chat, pandas and the whole of numpy (a small one of our own is there) (Plans/code-sandbox.md) | M6 |
| Browser use, computer use | no | open |
| Connected apps (26 services) | through MCP, for those that take a key, and those where one can sign in without a client ID agreed before | M2 |
| Scheduled tasks | yes in the desktop app, on `warm` since 01-01: once, daily, on chosen days or every few hours, by a model or an assistant, also while the window is closed; results can be continued as a chat. Not in a browser yet (Plans/scheduled-tasks.md) | M6 |
| Outside providers (OpenAI, Anthropic, vLLM) | yes, on `warm` since 01-02: everything with an OpenAI-compatible API, and Anthropic's own API (no answer from Anthropic itself tried yet, that needs a key) | [outside-providers.md](outside-providers.md) |
| Projects and folders for chats, with instructions, memory and files of their own | part: on `warm` since 12-30: projects with instructions, files and notes of their own that every chat in them knows, also with an assistant on another device, and in a backup (Plans/projects.md). Long files are searched by words, and since 01-02 by meaning, too, when the user switches it on (English only, kept on the device, Plans/files.md) | M6 |

## Create

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Images: create, edit, inpaint, reference pictures | create, and change or combine up to four: yes, with FLUX.2 klein and (create only) SD-Turbo, as a tool for assistants too, and for other programs (`/v1/images/generations`, `/v1/images/edits` with PNG files); a mask to paint over: open; the engine also has SD 1.x to SDXL and FLUX 3 | M4 |
| Video with live preview, queue, going on from the last picture | videos of 1 to 5 seconds from words and from pictures (first, or first and last), one after the other: yes, with LTX-Video, on the Create page; a live preview, sound, and a route for other programs (`/v1/videos`): open; the engine also has Wan 2.2, and LTX-2 with sound on the desktop | M4 |
| Speech, voice cloning, transcription | dictation yes (Whisper tiny, on the device); reading aloud with natural voices yes (Kokoro, English), into a sound file on the Create page, and for other programs (`/v1/audio/speech`, as MP3, Opus, FLAC, WAV or PCM; AAC: open); with a voice of one's own yes (ZipVoice, English), after a recording in which its owner agrees; the rest is in the engine: Parakeet, Nemotron streaming | M4 |
| Transcribe a file, with the names of the speakers, up to 4 hours | part, on `warm` since 01-01: a page for recordings and videos, with times, in the desktop app and in a browser; for other programs at `/v1/audio/transcriptions`. Lines can be corrected, a name can be replaced everywhere, and it can be saved as subtitles (SRT, WebVTT) or sent to the Translate page with its times (01-02). Missing: who speaks, better models than Whisper tiny (Plans/transcribe.md) | M6 |
| Stories and podcasts with a voice for each character; change a voice, edit words, clean a recording | part, on `warm` since 2027-01-02: on the Create page, a text whose lines begin with names ("Ann: ...") is said with a voice for each person and one for the narrator, up to 12 people, in English. A chat model can write the conversation from a topic or a pasted text. Recorded people can be in it, too, together with natural voices. A finished one can be opened again with its text and voices, changed, and made anew. Missing: making only the changed lines anew, cleaning a recording | open |
| Music from a description, with words to be sung, with a length, or by changing a song one has | not in the app; the engine has ACE-Step 1.5 (from a description and lyrics), which SpawnDev.AI and a page have to bring here | M6 |
| Sounds, stem separation | no | open |
| Gallery / library, queue | yes, for pictures, videos, 3D objects and speech: one after the other, with progress and stop; each is kept with its text, model, and voice or seed; a folder in the desktop app, the browser's storage in the web app | M4 |
| Translate: a page with both texts side by side, for texts, documents, pictures (the translation is drawn over them), sound and subtitles | part, on `warm`: texts, documents (PDF, Word, slides) and subtitles (SRT, WebVTT), 45 languages, part by part, to copy or save as text; sound: transcribed first, then sent here with its times (01-02); pictures, and a document that keeps its look: no | M6 |
| *(not in Unsloth's docs)* Text or picture to 3D, rigging, animation | an object from a picture: yes, with TRELLIS.2, on the Create page, to turn and to save as GLB; from words by drawing the picture first; the engine also has SkinTokens (rigging) and Kimodo (animation) | M4 |

## Train

| Unsloth Desktop | Engine today | When |
|---|---|---|
| LoRA on GGUF language models | yes, in the desktop app: Llama's family and Qwen3 have been seen to learn; the web app: open, the engine reads the model from a file on a disk only | M5 |
| QLoRA, full fine-tuning, GRPO, QAT | no | open |
| Vision, audio, embedding, diffusion training | no | open |
| Data recipes: make training data out of documents, tables and data sets, in steps put together on a page, with texts written and scored by a model, checks, a test run, and a full run that ends on the Train page | part, on `warm`: tables, JSON Lines, documents and public data sets from Hugging Face as a source; picking from lists, numbers, texts, several texts at once, yes or no from a model, marks, putting together, checks (yes, length, mark, words, JSON, no doubles); a test run, a full run, handing over to Train, export and import. GitHub, pictures, tools, checks of code, notes, publishing: no | M6 |
| Token preview before training | yes, with the part that is learned marked | M5 |
| Live loss charts, stop and save, resume, history | yes: also on examples kept aside, and the best round is kept; a new lesson goes on from an earlier one; one that was cut off by the end of the app starts anew | M5 |
| Export: PEFT / merged safetensors / GGUF | PEFT: yes; the others: no | M5 |
| *(ours)* An assistant that trains its own adapter from use, tested before it goes live | yes, in the desktop app: from the answers that the user marks or rewrites, started by the user; one that does no better on chats kept aside is refused | M5 |

## App

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Windows, macOS, Linux | engine yes; shell Windows first | M0 |
| Self-update | yes (Velopack, from the GitHub releases) | M0 |
| Light and dark themes | yes, following the system, dark when it says nothing | M0 |
| Backup and restore of chats, files, library and settings | yes for chats with their files and pictures, assistants with their notes, recipes and settings, in the browser and the desktop app; tool servers without their keys, the list of added models, and what was made on the Create page, since 12-31; scheduled tasks with their results since 01-01 (Plans/backup-and-restore.md) | M6 |
| Themes, wallpapers, seasonal looks | part, on `warm` since 01-01: light, dark and six colors; no wallpapers and seasonal looks | M6 |
| Several languages | no | M6 |
| Several user accounts | no | open |
| *(ours)* **Runs whole in a browser, nothing installed** | yes | M0 |
| *(ours)* **Devices pool their GPUs** | yes: the hive finds the fastest device for each answer; pictures, videos, 3D objects and speech can be made by another device of the hive, asked from the desktop app or the web app | M3, done; M4 |
| *(ours)* Tray icon, start with Windows | yes | M0 |
