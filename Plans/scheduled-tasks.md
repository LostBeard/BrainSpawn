# Scheduled tasks

State: steps 1 to 4 are done in the desktop app (Worf, 2027-01-01), tested with the toy model in the real window. Tools work in a task, but no real model has used one there yet. Step 6 is open. It belongs to parity with Unsloth Desktop (PARITY.md, "Scheduled tasks").

A scheduled task is a question that BrainSpawn asks by itself at a certain time: "Every morning at 7, sum up what is new on these three pages."

## What the user gets

- A page **Scheduled** (under "More" at first): what to ask, when, and who answers. Who answers is a model or an assistant, with its instructions, notes, skills and tools.
- When: once, every day, on chosen days of the week, or every few hours, at a time of this computer.
- Each task has a switch, a button "Run now", when it runs next, and its last results.
- A result can be gone on with as a chat.
- A new result is announced by the system when the window is closed, and marked in the sidebar until it was read.

## Where it runs

- **In the desktop app, and there in the program itself, not in the page.** When the window is closed, the page is gone, and only the icon beside the clock is left. An assistant of this computer already answers other devices of the hive without a page (`AssistantDesk.AnswerAsync`, `Turn.RunAsync`). A task is asked the same way, so there is one way to answer and not two.
- **In a browser only while the page is open.** No website can start itself. That comes second, and the page says it. A browser whose hive has a desktop app gives the task to that one; this is the better way for a phone.
- When the computer was off or asleep at that time, the task runs once as soon as it is awake, however many times were missed. The result says that it is late.
- It does not wake the computer up.

## What it must not do

- **Nobody is there to say yes.** A tool that asks before it is used is refused in a task, unless the user has allowed it for this task in its form. The form says for each one what that means. The result says what was refused.
- It waits while the user is chatting: the model that is loaded belongs to them. It starts after a pause, and a question of the user stops it; it begins again later.
- Tasks run one after the other. The same one never runs twice at once.
- A task that fails is not repeated all the time: it says why, and runs again at its next time.
- No model is downloaded for it. When its model is gone, the task says so.
- The results are kept on this computer, the last 30 of each task. They are in the backup, with their task. A task from a backup is switched off until the user has looked at it, because the file may be somebody else's. A browser leaves them out and says so.
- The announcement of Windows shows only the name of the task. Others may see the screen.
- The tool that reads web pages reads only pages of the sites that the task names. Otherwise a page could send the model anywhere, with nobody there to notice.

## Steps

1. **Done.** The time: when a task is due next, with summer time, missed times and a clock that was changed. Plain code with tests, without a model.
2. **Done.** The store (a JSON file each, as for skills), and the runner in the desktop app, which asks through `AssistantDesk`. For a task without an assistant it needs a small addition.
3. **Done.** The page with its form, and results that can be gone on with.
4. **Done.** The announcement by Windows when the window is closed, and the mark in the sidebar. A click on the announcement opens the result.
5. Tools in a task: **written**, with the choice in the form and what was refused in the result. To be tried with a real model.
6. In the browser while it is open, and handing a task to a desktop app of the hive.

## Not decided

- Whether a task that runs at night may load a model that takes all of the graphics memory. Proposal: yes, with the same hint as in a chat, and the user's choice counts.
- What Unsloth does with missed times was not looked up.
