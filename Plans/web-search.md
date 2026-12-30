# Web search and research

State: steps 1 to 4 are on `warm` (Worf, 2026-12-30). It belongs to parity with Unsloth Desktop (PARITY.md, "Web search, deep research").

## What the user gets

- Two tools that an assistant can be given: **search the web** and **read a web page**. Later a third thing, **research**: several searches and pages for one question, and an answer with its sources.
- An answer shows its sources as links. What a page said is in the step above the answer, like the results of other tools.
- **Nothing leaves the device without the user knowing.** Both tools are off until somebody gives them to an assistant, and they count as risky: the first use in a chat asks, and shows the exact words that would be sent and to whom.

## Where the results come from

| Source | Key | Browser | Desktop app |
|---|---|---|---|
| Wikipedia, in the user's language | none | yes, its official interface allows other sites | yes |
| Brave Search | the user's own | no: it refuses the question a browser asks before (CORS, tried 2026-12-30) | yes |
| Tavily | the user's own | yes (tried 2026-12-30) | yes |
| A SearXNG address of the user | none | only if that server allows it | yes |

- Wikipedia works at once, so the tool is useful before anything is set up. The others are chosen on the Tools page, which also has a button to try them. A key stays on the device, is never in a backup or a log, and is never shown to a model.
- Not planned: reading the result pages of search engines that are made for people. That is unofficial, and is said to be blocked at times. The user can still add any search as an MCP server.
- Prices and free amounts change, so the app names none and links to the provider.

## Reading a page

- The desktop app fetches it. Only http and https. Never an address of the own network or computer, also not after a redirect or through a name that leads there: a page could otherwise have the model ask the user's router.
- A browser may only read pages that allow it, which most do not. The page says so then, and a device of the hive with the desktop app does it instead, if there is one.
- "Allow in this chat" counts for the same website only. Otherwise a page could have the model open an address of its choice, with something from the chat in it.
- Only the readable text goes to the model, as much as fits, and by the words of the question when it is longer (`FileRead` does that for files already).
- **What a page says is not the user speaking.** It is marked as the content of a page, and tools that change something still ask, so a page cannot make the model do things.

## Steps

1. Search in Wikipedia and reading its articles, in both apps. With tests against a small server of our own, never against the real one.
2. Reading any page, in the desktop app, with the limits above.
3. Brave, Tavily, SearXNG.
4. A browser has the desktop app of its hive search and read. It does so while it shares its assistants, and only the desktop app offers it: two browsers that offered what they borrow would send each other round in circles.
5. Research.
