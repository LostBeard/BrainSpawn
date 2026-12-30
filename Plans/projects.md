# Projects

State: in work on `warm` (Worf, 2026-12-30). It belongs to parity with Unsloth Desktop (PARITY.md, "Projects and folders for chats, with instructions, memory and files of their own").

## What the user gets

- A page "Projects": each has a name, instructions, files and its chats.
- **Instructions** are told to whoever answers in a chat of the project, model or assistant, also in a group and to an assistant on another device.
- **Files** are looked up for every question in every chat of the project, together with the files of the chat itself. They are added once.
- A chat begins in a project, or is moved into one later, and out again. The chat page shows which project it is in.
- Deleting a project deletes its files. Its chats stay, as ordinary ones, and that is said before.

## How

- `Project` (id, name, instructions, files, date) is a JSON text in the storage of the page, folder `projects`, in the browser and in the desktop app, like chats. The text of its files is in `documents`, like that of the files in chats.
- `SavedChat.Project` is the id. An id that is not there any more means: no project.
- A backup has the projects, and the files that they name.
- An assistant on another device is told the instructions at the beginning of the first message, because older versions there know no other place.

## Later

1. Notes for each project: what is said in its chats is noted for the project, and told in its other chats only.
2. Pictures as files of a project.
3. Projects on several devices of the hive.
