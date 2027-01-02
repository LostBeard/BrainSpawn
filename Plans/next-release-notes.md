# Notes for the next installer, 0.5.0 (draft)

Goes into RELEASE-NOTES.md when the version is raised. Only what is on `master` and not in 0.4.0. Add a line with each finished feature, and check every sentence in the app before the release.

**New pages**

- **Transcribe:** turn a recording or a video into text with times, or into subtitles. It runs on your device.
- **Scheduled tasks (desktop app):** let an assistant do something at a set time, once or again and again. Windows tells you when a task is done.

**In your chats**

- **Chats from other apps:** import your chats from ChatGPT, Claude or Open WebUI in Settings.
- **Questions back:** an assistant can ask you what you mean, with answers to choose from. Larger models do this better than small ones.
- **Running code:** an assistant can write a small Python program and use its result, for counting, dates and sums. Code in an answer has a button to copy it, and Python and JavaScript have one to run it. It can also work with the tables you add to a chat, draw charts, and write files for you to save. Programs can't reach your other files or the internet. Needs a model like Qwen3 1.7B or larger.
- **Skills:** BrainSpawn can choose a fitting skill for your question. The desktop app also finds skills of other programs on your computer, and reads the texts that came with a skill. An assistant can have skills of its own.

**Everything else**

- **Claude Code (desktop app):** start it with a model on your computer from *Settings, Other programs*.
- **Colors:** choose one of six for buttons and links.
- **Phones:** Translate, Create and Settings fit narrow screens with large fonts.
- **Your devices together:** better connections in Safari and on iPhones.
- **Fast answers:** the window keeps up with models that write hundreds of tokens per second.
- **A new icon.**
- **Reporting a problem:** *Settings > About* has a link that opens a report on GitHub with your version filled in. The licenses of everything inside BrainSpawn are there, too.

One library in BrainSpawn has a condition of its own. The license of SIPSorcery, which connects the desktop app to your other devices, doesn't allow use or distribution inside Israel and the Occupied Territories. We are replacing it with our own code under the MIT license.

## Open before the release

- Safari: a model that is loaded a second time hangs: fixed with SpawnDev.AI 1.8.2 (reloading with local.6 and local.7 never froze). One case is left, 3 of 38 loads with local.7, and goes into the notes under "Known problems": "On an iPhone, the page can freeze if you open BrainSpawn's address again in the same tab and use a model that only just fits. Reloading the page instead avoids this." Whether closing the tab frees a frozen page is not tested: the remote control of the phone freezes with it.
- Try the import with a real export of each app.
- Rehearsed on 01-01 without publishing: web.yml and release.yml, with the packages of step 1, too: passed. Once more with the final packages.
