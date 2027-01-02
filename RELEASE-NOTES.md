BrainSpawn 0.5.0 turns recordings into text, runs tasks at set times, and lets your assistants write and run small programs. You can also bring your chats along from ChatGPT, Claude or Open WebUI.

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
- **Speed:** Qwen 4 writes a little faster than in 0.4.0: 27 to 30 tokens per second on a GeForce RTX 2060 with 12 GB. In Chrome, Dory 2.0 starts to answer a second long question in about half the time.
- **Fast answers:** the window keeps up with models that write hundreds of tokens per second.
- **A new icon.**
- **Reporting a problem:** *Settings > About* has a link that opens a report on GitHub with your version filled in. The licenses of everything inside BrainSpawn are there, too.

**Known problems**

- On an iPhone, the page can freeze if you open BrainSpawn's address again in the same tab and use a model that only just fits. Reloading the page instead avoids this.
- On the website, looking for a newer version of a large model may not finish. The model itself keeps working.

**A license to know about**

One library in BrainSpawn has a condition of its own. The license of SIPSorcery, which connects the desktop app to your other devices, doesn't allow use or distribution inside Israel and the Occupied Territories. We are replacing it with our own code under the MIT license.

You can find the changes in earlier versions on the [releases page](https://github.com/LostBeard/BrainSpawn/releases).

BrainSpawn is still a preview and isn't signed yet, so Windows will warn you about an unknown app when you run the installer. Click *More info*, then *Run anyway*. If BrainSpawn is already installed, it updates itself without this warning.
