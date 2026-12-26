# Feature comparison with Unsloth Desktop

Unsloth's side: its public documentation and changelog up to v0.1.938-beta (2026-12-19). Our side: the source of SpawnDev.AI, SpawnDev.ILGPU.ML, SpawnDev.Hive and
SpawnGen on 2026-12-23.

**Engine today:** `yes` = in a released library. `part` = works with the stated limit. `no` = has to be written. **When** is the milestone in [PLAN-BrainSpawn.md](PLAN-BrainSpawn.md);
`-` = not planned.

## Run and chat

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Chat with local GGUF models | yes: qwen2, qwen3 and llama on the fast decoder; gemma4, lfm2, mistral and others on the general engine | M1 |
| Qwen4 35B-A3B on a 12 GB card, experts in system RAM | in progress in SpawnDev.ILGPU.ML (Tuvok, Lore): graph, weights and an expert cache on the GPU | M1 if released by then |
| Other very large MoE models (DeepSeek V4.1 and up), offload to SSD | no; Qwen4's expert cache is the groundwork | later |
| Safetensors and MLX language models | part: Qwen3 safetensors only; MLX no | - |
| Thinking shown and switchable, effort levels | yes: "Think first" beside the model, on every API route too; the models here know no levels | M1 |
| Formulas in answers (LaTeX) | yes, drawn by the browser (MathML); what is not known is shown as it is written | M1 |
| Automatic sampling defaults per model, presets | part: the model's own parameters on the Ollama routes; instructions, choice of words and length in the chat settings, kept under names as presets | M1 |
| Pictures, audio, PDF and DOCX in chat | PDF, DOCX, XLSX, PPTX, OpenDocument and text: yes, with the passages that each question used. Pictures and audio: part, ML has Gemma 4 with both, the chat API is text only | M1 pictures |
| Several models loaded at once | yes: `ModelResidency` | M1 |
| Repair of malformed tool calls | part: several call formats parsed | M2 |
| Compare models side by side | yes | M5 |
| Automatic context compaction | yes: when a chat gets too long for its model, the model gets the beginning as a few of its sentences, for lent assistants and groups too; the chat keeps every message. Open: changing which ones | M2 |
| Prompt queue, branches, edit, retry, export | yes: questions wait for their turn; an edited question and another answer stand beside the first ones; a chat as a Markdown file | M1 |
| Command palette, shortcuts | yes: Ctrl+K searches chats, pages, models and commands; keys for a new chat, the sidebar and the settings | M1 |

## Models

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Hub search, quantization picker, download | yes: Hugging Face (after 0.2.1), also without a search word, with filters and a sign for what works; models behind an account and models in several files no | M1 |
| Fit estimate before loading | yes, in the desktop app and for the devices of the hive: fits, just fits, too large, before the download; in a browser the memory a model needs | M1 |
| Models by their Ollama names | yes, desktop: `llama3.2:1b` on the Models page and with `ollama pull` | M6 |
| Finds models already downloaded by other apps | yes: Ollama, LM Studio, Hugging Face's cache (0.2.0, desktop) | M1 |
| Delete models, manage cache | part | M1 |

## Serve

| Unsloth Desktop | Engine today | When |
|---|---|---|
| OpenAI chat completions and responses, Anthropic messages | yes | M1 |
| OpenAI embeddings, audio | embeddings yes (`all-minilm`), `/v1/audio/speech` yes, `/v1/audio/transcriptions` yes (text only, without times) | M1 |
| **Ollama-compatible server** | chat, generate, embed, tags, show, pull, delete, ps; copy, create and push missing. Unsloth connects *to* Ollama; its docs do not describe serving that API. | M1 |
| API keys, network access switch | done: off by default, a key for each device | M1 |
| Remote access through a Cloudflare tunnel | yes, by the hive: end-to-end encrypted, no public address | M3, done |
| One command to start Claude Code or Codex on a local model | no | M6 |
| Live monitor: tokens/s, GPU, memory, requests | yes, in the desktop app: who asks which model, tokens and speeds of the last 100 requests, models in memory | M1 |

## Assistants, memory, tools

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Assistants with templates and preferred models | yes: name, color, instructions, model and choice of words of their own; five ideas to begin with | M2 |
| Characters with voice and speaking style, group chats | voices yes: those of the device and 28 natural ones (Kokoro, English), one for each assistant, which can read its answers by itself; group chats yes: in turns, one asked by name, on among themselves a round at a time | M2 |
| Memory, personal and per project | yes, per assistant: notes of what the user writes about themselves, a page to see, change, pin and forget them; those that you let share have one memory together | M2 |
| MCP servers as tools | yes: at an address everywhere, and as programs in the desktop app; "mcpServers" files can be pasted; signing in with a browser (OAuth): yes, where a server takes new clients by itself; pictures as results, prompts and resources: open | M2 |
| Permissions: ask, risky only, automatic, full | yes: an assistant has the tools the user ticks and no others, whatever it is told; ask always, when risky, or never, and "allow in this chat" | M2 |
| Tools of its own | yes: a clock and a calculator | M2 |
| Skills | no | M6 |
| Web search, deep research | no | M6 |
| Code execution in a sandbox | no | M6 |
| Browser use, computer use | no | - |
| Connected apps (26 services) | through MCP, for those that take a key, and those where one can sign in without a client ID agreed before | M2 |
| Scheduled tasks | no | M6 |
| Outside providers (OpenAI, Anthropic, vLLM) | no | M6 |
| Projects with linked folders, document search | part: search in the files of a chat, by words | M6 |

## Create

| Unsloth Desktop | Engine today | When |
|---|---|---|
| Images: create, edit, inpaint, reference pictures | create, and change or combine up to four: yes, with FLUX.2 klein and (create only) SD-Turbo, as a tool for assistants too, and for other programs (`/v1/images/generations`, `/v1/images/edits` with PNG files); a mask to paint over: open; the engine also has SD 1.x to SDXL and FLUX 3 | M4 |
| Video with live preview | videos of 1 to 5 seconds from words and from pictures (first, or first and last): yes, with LTX-Video, on the Create page; a live preview, sound, and a route for other programs (`/v1/videos`): open; the engine also has Wan 2.2, and LTX-2 with sound on the desktop | M4 |
| Speech, voice cloning, transcription | dictation yes (Whisper tiny, on the device); reading aloud with natural voices yes (Kokoro, English), into a sound file on the Create page, and for other programs (`/v1/audio/speech`, as MP3, Opus, FLAC, WAV or PCM; AAC: open); with a voice of one's own yes (ZipVoice, English), after a recording in which its owner agrees; the rest is in the engine: Parakeet, Nemotron streaming | M4 |
| Music, stem separation | no | - |
| Gallery / library, queue | yes, for pictures, videos, 3D objects and speech: one after the other, with progress and stop; each is kept with its text, model, and voice or seed; a folder in the desktop app, the browser's storage in the web app | M4 |
| Translate page | no | - |
| *(not in Unsloth's docs)* Text or picture to 3D, rigging, animation | an object from a picture: yes, with TRELLIS.2, on the Create page, to turn and to save as GLB; from words by drawing the picture first; the engine also has SkinTokens (rigging) and Kimodo (animation) | M4 |

## Train

| Unsloth Desktop | Engine today | When |
|---|---|---|
| LoRA on GGUF language models | yes, in the desktop app: Llama's family and Qwen3 have been seen to learn; the web app: open, the engine reads the model from a file on a disk only | M5 |
| QLoRA, full fine-tuning, GRPO, QAT | no | - |
| Vision, audio, embedding, diffusion training | no | - |
| Data recipes (documents to datasets) | no; files (CSV, JSON, JSON Lines as OpenAI, ShareGPT and Alpaca write them) and the user's own chats: yes | later |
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
| Themes, wallpapers, seasonal looks | no | M6 |
| Several languages | no | M6 |
| Several user accounts | no | - |
| *(ours)* **Runs whole in a browser, nothing installed** | yes | M0 |
| *(ours)* **Devices pool their GPUs** | yes: the hive finds the fastest device for each answer; pictures, videos, 3D objects and speech can be made by another device of the hive, asked from the desktop app or the web app | M3, done; M4 |
| *(ours)* Tray icon, start with Windows | yes | M0 |
