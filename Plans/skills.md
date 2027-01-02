# Skills

State: steps 1 and 2 are done (Worf, 2026-12-31), 4 is done in the desktop app (2027-01-01) and waits for the library in the browser, 3 and 5 are done. It belongs to parity with Unsloth Desktop (PARITY.md, "Skills").

A skill is a text that teaches a model how to do one kind of task the user's way, such as writing release notes. The format is the open one of agentskills.io: a folder with a file `SKILL.md`, which begins with a name and a description and goes on with the instructions. Skills that people have already work here, too, and ours work elsewhere.

## What the user gets

- A page **Skills**: write one (name, what it is for, instructions), import a `SKILL.md` or a zip file, export, delete, switch on and off.
- In a chat: choose one from the menu that `/` opens, or let the model find a fitting one by itself.
- An assistant can have skills of its own, chosen in its form like tools.
- The desktop app also finds the skills in `~/.agents/skills` and `~/.claude/skills`, where other programs keep theirs, when the user asks it to look. It reads those folders and never changes them, and copies the ones the user picks.

## How a small model copes

- The usual way is to tell a model the names and descriptions of all skills and let it open one. That costs about 100 tokens for each skill in every chat, and a model with 0.6 billion parameters rarely opens the right one.
- So **the app chooses**: it compares the meaning of the question with that of the descriptions, and takes the closest one when it is close enough. No model is asked, so it works the same for small and large ones (measured, see step 4). The user switches this on, sees which skill was taken, and can ask again without it.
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
3. **Done.** In a chat by `/`, also in groups and with assistants on other devices. The other texts in the folder of a skill (2027-01-01): when all of them fit beside the instructions, the model gets all; otherwise it gets the passages that share the most telling words with the question, and none when nothing fits. Scripts and licences are left out. Below the question stands what it got. **Open:** a long template that the instructions name is found only by words of the question.
4. **Done in the desktop app.** A switch on the page Skills, off until the user wants it. The app chooses by meaning. **In the browser: on trial** (branch `try-meanings`, SpawnDev.AI 1.8.2-local.1). Tried on real devices on 2027-01-01: the numbers are the same as on a PC to four digits; on a Mac all works; on iPhone 17 and 17 Pro there is no room for MiniLM beside Qwen3 0.6B, beside SmolLM2 360M there is. Data looks for a way. **Open:** a question whose task stands behind a long text (only the first 256 tokens are compared), other languages. Measured on 2027-01-01 (`SkillChoiceTests`), each time with ten skills, twenty questions that one of them is meant for and ten that none is:

   | Way | Right skill | Wrong skill instead | General questions that get a skill |
   |---|---|---|---|
   | MiniLM, closeness from 0.25 on | 15 of 20 | 2 | 0 of 10 |
   | The same limit, ten other skills and thirty new questions | 17 of 20 | 0 | 0 of 10 |
   | Qwen3 1.7B, a numbered list with "0. None" | 17 of 20 | 3 | 0 of 10 |
   | Qwen3 0.6B, the same list | 2 of 20 | 3 | 0 of 10 |
   | Qwen3 0.6B, yes or no for each skill | 20 of 20 | says yes to 30 of 70 that don't fit | |
   | Comparing words, at most three | 14 of 20 among the three | | 10 of 10 |

   So MiniLM chooses, for every model alike, and no model is asked. It is 46 MB (90 MB until SpawnDev.AI 1.8.2), takes about 0.1 s for a question on a slow processor, and knows English only. Comparing words is not good enough: short descriptions have too few of them. The first question after a start took 2.9 s longer on PIGEON's processor, with starting the engine and loading the model. For other languages, a model from 1.7B on could choose from the list.
5. **For assistants: done (2027-01-01).** In its form, an assistant gets skills of its own; without any it has all that are switched on. Those of its own count even when they are switched off for other chats, for the "/" menu as for the choice by the app. In a group, the switched-on ones count for all. **The folders of other programs: done (2027-01-01),** as copies: a later change there comes only when the user looks again, and then the page offers to replace the copy.
