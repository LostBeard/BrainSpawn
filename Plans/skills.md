# Skills

State: steps 1 to 3 are done (Worf, 2026-12-31), 4 and 5 are open. It belongs to parity with Unsloth Desktop (PARITY.md, "Skills").

A skill is a text that teaches a model how to do one kind of task the user's way, such as writing release notes. The format is the open one of agentskills.io: a folder with a file `SKILL.md`, which begins with a name and a description and goes on with the instructions. Skills that people have already work here, too, and ours work elsewhere.

## What the user gets

- A page **Skills**: write one (name, what it is for, instructions), import a `SKILL.md` or a zip file, export, delete, switch on and off.
- In a chat: choose one from the menu that `/` opens, or let the model find a fitting one by itself.
- An assistant can have skills of its own, chosen in its form like tools.
- The desktop app also shows the skills in `~/.agents/skills` and `~/.claude/skills`, where other programs keep theirs. It reads those and never changes them. Off until the user switches one on.

## How a small model copes

- The usual way is to tell a model the names and descriptions of all skills and let it open one. That costs about 100 tokens for each skill in every chat, and a model with 0.6 billion parameters rarely opens the right one.
- So **the app chooses first**: it compares the question with the descriptions, as it does with passages of files, and offers at most three that fit. Large models get those as a tool, `use_skill`, and open one themselves. For small ones the app asks one short question: which of these fits, or none?
- What the user chooses with `/` is always used, without any choosing.
- Below the question stands which skill it was asked with, with the words that the model got. They are kept with the question: a skill that is changed or deleted later changes no chat.
- A skill that is too long for the model's memory is shortened by passages, always with its beginning, and the user is told. A larger model gets all of it when the question is asked again.
- It stands before the question and not in what the model is told first, so that a chat need not be read anew when another skill is chosen.

## Safety

- The instructions of a skill come from the user or from somebody the user trusts, so they count as instructions, unlike a web page. When importing, the whole text is shown first, and nothing is switched on by itself.
- **Scripts in a skill are not run.** That needs the sandbox (its own plan). A skill that has scripts says so on its card.
- `allowed-tools` in the file gives no permission. Risky tools still ask.
- A zip file: only text files, no paths that lead out of the folder, with limits for number and size.

## Steps

1. **Done.** The format: reading and writing `SKILL.md`, with the rules of the specification, and what is wrong in words. The store, in the browser and as files on the desktop. Backup.
2. **Done.** The page, with import and export.
3. **Done.** In a chat by `/`, also in groups and with assistants on other devices. **Open:** the other texts in the folder of a skill are kept for export, but models don't get them. They should be looked up like files.
4. The app chooses, with a measurement: ten skills and thirty questions with Qwen3 0.6B, of which ten fit none.
5. For assistants, and the folders of other programs on the desktop.
