# Backup and restore

State: the first part is done on `warm` (Worf, 2026-12-30), tested in the browser: everything except what was made on the Create page. Tool servers and the list of added models were added on 12-31. It belongs to parity with Unsloth Desktop (PARITY.md, "Backup and restore").

## What the user gets

- Settings, "Backup": **Save a backup** makes one file, `BrainSpawn backup 2026-12-30.zip`, in the folder for downloads. Before that, the page says what goes in, how many of each and how large it is.
- **Restore a backup** takes such a file, says what is in it, and asks before anything changes.
- The same file works in the browser and in the desktop app, so it is also the way from one to the other.

## What goes in

| Kind | Where it is today |
|---|---|
| Chats, with their files and pictures | `chats`, `documents`, `pictures` in the page's storage |
| Assistants, characters and their notes | `assistants`, `memories` (in the desktop app: on its server) |
| Recipes, with their sources and results | `recipes`, `recipe-files`, `recipe-results` |
| What was made: pictures, sound, videos, 3D objects | `made` (in the desktop app: the library folder). Can be large, so it has a switch of its own |
| Settings: chat settings, presets, "about me", translation, voice, theme, favorite models | the page's short storage |
| The list of added models, by name | not the model files: they are gigabytes, and can be downloaded again |

## What never goes in

- The hive's identity and its keys, and API keys. Whoever has the file could otherwise act as this device.
- Passwords and tokens of tool servers. The servers themselves go in, and the page says which of them need their key again.
- Temporary chats: they are not saved anywhere.
- Model files, and what a model has learned. The second has its own export on the Train page.

## Rules for restoring

- Nothing is deleted and nothing is overwritten without a word. What is only in the file is added. What is the same is left alone. Where both have a different version, the newer one stays, and the page says how many of those there were.
- The whole file is checked before the first change: a damaged file, or one from a newer version, changes nothing.
- A file from somebody else is not trusted: names are checked as ids, sizes have limits, and an assistant that may use every tool without asking has to ask again before risky ones. (It keeps its tools: most backups are the user's own.)
- When there is no room for all of it, that is said before the start.

## Order

Chats, files, pictures and recipes are in the storage of the page in the desktop app too, and assistants and notes have the same interface in both. So one piece of code is enough for both.

1. The file itself: writing, reading, checking and merging, with tests that need no page.
2. The page's side in the browser.
3. Tool servers without their keys, and the list of added models: **written on 12-31.** Keys are taken out of the address and the command line too. A server from a backup is switched off until the user switches it on, because it can be any program, and one that is here already stays as it is. **Open:** what was made on the Create page (large, with a switch).
4. A test in both directions: browser to desktop and back, with chats, a picture, a character with notes and a recipe.
