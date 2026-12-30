# Projects

State: in work on `warm` (Worf, 2026-12-30). It belongs to parity with Unsloth Desktop (PARITY.md, "Projects and folders for chats, with instructions, memory and files of their own").

## What the user gets

- A page "Projects": each has a name, instructions, files and its chats.
- **Instructions** are told to whoever answers in a chat of the project, model or assistant, also in a group and to an assistant on another device.
- **Files** are looked up for every question in every chat of the project, together with the files of the chat itself. They are added once.
- A chat begins in a project, or is moved into one later, and out again. The chat page shows which project it is in.
- Deleting a project deletes its files. Its chats stay, as ordinary ones, and that is said before.

- **Notes**: what the user says in its chats is noted for the project (a switch, on for new ones) and told in its other chats only, whoever answers. They have a page of their own, like those of an assistant.

## How

- `Project` (id, name, instructions, files, date) is a JSON text in the storage of the page, folder `projects`, in the browser and in the desktop app, like chats. The text of its files is in `documents`, like that of the files in chats.
- `SavedChat.Project` is the id. An id that is not there any more means: no project.
- Notes are in the place of an assistant's, under the id of the project. A chat of a project that takes notes is read once, and only the project has them then, not its assistants. An assistant marked for coaching keeps none of them in what it learns from.
- A backup has the projects, their notes, and the files that they name.
- An assistant on another device is told the instructions at the beginning of the first message, because older versions there know no other place.

## Later

1. Pictures as files of a project.
2. Projects on several devices of the hive.
