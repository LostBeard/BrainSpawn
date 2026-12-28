Long chats: a model can now see as much of a chat as it was made for.

- **You decide how long a chat can get.** *Settings, Longest chat* now goes up to 1,048,576 tokens, and BrainSpawn uses what you choose. Before, it often gave the model a much shorter chat because of an estimate that was wrong for newer models.
- **Automatic is smarter.** It now knows how much memory newer models such as Gemma 4, Qwen 4 and Dory 2.0 really need, so many of them get longer chats without changing any settings.
- **Large models on ordinary graphics cards.** Models like Qwen 4 35B-A3B keep only a small part on the graphics card and the rest in regular memory. The Models page now shows how much of each they need, instead of saying that they may not fit.
- **If memory runs out,** the model gets a shorter chat and still answers. The Models page tells you when that happened.
- **Messages that are too long:** BrainSpawn now tells you before the answer when a model may not be able to read all of your message.
- **Hive:** devices that lose their connection find each other again within seconds.
- **Security:** someone on the network could make connections of the Windows app hang and keep the processor busy, without getting access to your hive. This is fixed, so please update.

**Known issue:** if you change *Longest chat* while a very large model such as Qwen 4 35B-A3B is loaded, the model sometimes writes much more slowly afterwards. Restarting BrainSpawn fixes it. We're working on it for the next version.

You can find the changes in earlier versions on the [releases page](https://github.com/LostBeard/BrainSpawn/releases).

BrainSpawn is still a preview and isn't signed yet, so Windows will warn you about an unknown app when you run the installer. Click *More info*, then *Run anyway*. If BrainSpawn is already installed, it updates itself without this warning.
