# Chats from other apps

State: done (Worf, 2027-01-01). It belongs to parity with Unsloth Desktop (PARITY.md, "Chats taken over from other apps").

## What the user gets

- Settings, **Chats from other apps**: choose the file that ChatGPT, Claude or Open WebUI gives as an export. The zip file as it comes, or the JSON file in it. Nothing is uploaded.
- First it says how many chats there are, from when, and how many are here already. Nothing changes before "Import".
- A chat keeps its title, its time and every version of a question or an answer. It can be continued here with any model.
- The same file can be imported again later. Chats that are here stay. One that went on over there is brought up to date, unless the user has gone on with it here.
- The sidebar draws the newest 100 chats, and more on request. The search finds all of them.

## How it works

- `OtherChats` (BrainSpawn.Brain) reads one chat after the other. All three apps store a chat as a tree, as we do.
- The id is made of the app's name and its own id for the chat, so the same chat always gets the same id here.
- Left out: what a model writes to its tools, what the tools answer, thoughts, system messages, and the marks for sources, which only ChatGPT's page can draw. Where a picture was, it says "(a picture)". Names of files stay.

## What has been checked

- The tests use files written by hand in the format of each app. The formats come from public descriptions and from other programs that read them. **No real export has been tried yet.** One of each app would settle it.

## Not yet

1. Pictures and files. In ChatGPT's zip file they lie beside the chats.
2. Claude's projects, and the instructions of ChatGPT's own assistants.
3. LM Studio, Jan and others.
4. Files above 500 MB. The browser has to read the file into memory as a whole.
