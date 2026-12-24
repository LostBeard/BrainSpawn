More models, on more devices.

- **Search Hugging Face** on the Models page. BrainSpawn shows what each model is, which of its files your device can run, and marks one as a good choice. What it cannot read, it leaves out and says so.
- **Downloads in the background**, one after the other, with progress. Stop one and it continues later where it was. In the desktop app they go on while you do something else.
- **Other programs can fetch such models too**, by the name Ollama uses: `ollama pull hf.co/owner/repository:Q4_K_M`.
- **OpenAI's Responses API** for other programs, beside the older chat completions, with tools. BrainSpawn keeps no conversations: a program sends the whole one each time.
- **Assistants**: someone for each task, with a name, instructions and a model of its own. Begin with one of five ideas, or make your own. In the desktop app each is a file in the data folder.
- **Memory**: an assistant notes what you say about yourself and knows it in later chats, also after a restart. You see each note as it is taken and can take it back; a page shows all of them, where each comes from, and lets you change, pin and forget them. It never leaves the device, and each assistant has its own.
- **Tools**: tick what an assistant may use, a clock and a calculator to begin with, and whether it has to ask you first. Under each answer you see what it used and what came of it. What you did not tick it cannot use, whatever anybody writes to it. Qwen3 knows how to use tools; where a model does not, the chat says so.
- **Tools of others**, on the new Tools page: programs and services that speak MCP lend your assistants what they can do. Paste what their instructions give, then tick single tools for single assistants. The desktop app starts programs and reaches every address; a website can only ask servers that let it. Whatever leaves your device, or changes something, is asked about first unless you say otherwise.
- **The hive**: put your PC, laptop and phone together, and each can chat with the models of the others, also a phone whose browser cannot run any. Point the phone's camera at the code on the Hive page, compare six digits on both, and it belongs to it. The devices talk directly to each other, encrypted from end to end; a hub only introduces them. Each can stop lending its models, and none can reach your files.
- **The fastest device answers**: when several devices of your hive have a model, choose it with "fastest device", and the hive finds the one for each answer. If that device goes away in the middle, the next one goes on.
- **Other programs use your hive**: turn it on in *Settings, Other programs*, and a program made for Ollama, OpenAI or Claude finds the models of your other devices on its list, as `hive/...`.
- **Download to another device**: allow it on the Hive page of your PC, and you can have it download a model from your phone.
- **Another device draws and speaks for you**: a PC without a graphics chip has your other PC make the picture or the sound file. Choose it on the Create page, beside the model. What it makes is kept where you asked for it, and only there. The desktop app can do this so far, the web app not yet.
- **Your assistants from every device**: allow it on the Hive page, and your phone can talk with the assistants of your PC. They answer there, with their notes and tools; before one uses a tool that changes something, your phone asks you.
- **Reading aloud**: the loudspeaker below an answer reads it to you, with a voice of your device. Each assistant can have a voice of its own, and read its answers without being asked. Voices that send the text to a server are not offered.
- **Natural voices**: 28 English voices that sound like people, British and American, made on your device by the Kokoro model (340 MB, downloaded once, after you agree in the settings). They need a graphics chip; one that is too slow to keep up is found out, and the choice of voice says so. Other programs get them the way they ask OpenAI for speech, at `/v1/audio/speech`.
- **Pictures**: describe one on the Create page, and a model on your device draws it: up to four at once, in several sizes, and with its seed the same one again. Or give it pictures of yours, up to four, and say what should be different: *Change this picture* in the library, or *Choose a picture* on the Create page. That takes FLUX.2. FLUX.2 klein (4.7 GB) may be used for anything, SD-Turbo (2.5 GB) for nothing commercial; each is downloaded only after you agree. They need a graphics chip with room for them. Tick *Draw a picture* for an assistant, and it draws in the chat when you ask. Other programs ask as they ask OpenAI, at `/v1/images/generations` and `/v1/images/edits`.
- **Create and Library**: write a text, and a natural voice reads it into a sound file, for a video, a lesson or a story, up to about an hour in one go. Ask for several, and they are made one after the other while you go on chatting; in the desktop app also while its window is closed. The library keeps each with the text and the voice it was made with. In the desktop app it is a folder with names you can read, in the browser you save what you want to keep.
- **Group chats**: put several assistants into one chat. They answer one after the other and hear what the others say. Begin with a name to ask only that one, or let them talk on among themselves, one round at a time. Each keeps its own model, tools, memory and voice.
- **Dictation**: press the microphone and speak, and Whisper writes it into the message box, where you can correct it before you send it. It runs on your device, and your voice is sent nowhere. The model (154 MB) is downloaded once, after you agree. It needs a graphics chip; an old one takes a while.
- **Presets**: keep chat settings under a name and choose them again with one click.
- **The first answer after a start comes sooner** on NVIDIA graphics cards.
- **Activity** in the desktop app: which program asked which model, how fast it was, and which models are in memory. *Free* takes them out, for a game for example.
- **Embeddings** for programs that search your texts by what they mean: `ollama pull all-minilm`, then `/api/embed` or OpenAI's `/v1/embeddings`.
- **Your other devices** can use the models of the desktop app: turn it on in *Settings, Other programs*, and make a key for each device. It is off until you do. The traffic is not encrypted, so use it only in a network you trust.
- **Change a question** after you have asked it, or ask for another answer: the first ones stay, and the arrows below a message lead back to them.
- **Ask ahead**: what you send while an answer is being written waits for its turn.
- **Save a chat as a file**, from the list of chats.
- **Search** (Ctrl+K) finds chats by what was said in them, and leads to every page, model and command. Ctrl+Shift+O starts a new chat, Ctrl+B hides the sidebar.
- **Formulas** in answers are drawn, no longer shown as code.
- **Think first**, a switch beside the choice of model: Qwen3 and other models that can will reason before they answer. You can watch, and read it later. It takes longer and helps with harder questions. Other programs can ask for it too.
- **Chat settings**, beside the choice of model: instructions for the model, how freely it picks its words, and how long an answer may get.
- **Choose the chip** that runs the models, in the settings of the desktop app: useful on a computer with two graphics chips.
- **A question without an answer** says why, and can be asked again.
- **A model that is already here** is used without asking about a download, also after you chose another models folder.
- **Two tabs at once**: the list of chats no longer stays empty when another tab saves a chat at that moment.

Llama and Qwen (2, 2.5 and 3) run on the fast engine. Other kinds are marked: they may be slow, or not work. Models that need a Hugging Face account cannot be downloaded yet.

BrainSpawn is still a preview, and not signed yet, so Windows warns that it does not know the installer: choose *More info*, then *Run anyway*. An installed copy updates itself without that warning.
