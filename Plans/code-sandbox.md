# Running code

State: JavaScript is done (Worf, 2027-01-01). It belongs to parity with Unsloth Desktop (PARITY.md, "Code execution in a sandbox").

## What the user gets

- **A tool for assistants, "Run code".** The model writes a small JavaScript program and reads what it prints, instead of guessing at things with many steps: counting, sorting, dates, statistics. The chat shows the program and its result, like every other tool.
- **Code in an answer has a bar with buttons:** copy, and for JavaScript "Run". The result stands below it. A program that is running can be stopped.
- It works in the browser, in the desktop app, and for an assistant that another device in the hive or a scheduled task uses.
- A program can reach no files, no internet and nothing of the app. It gets 10 seconds and 128 MB.

## How it works

- The language is JavaScript, run by Jint (BSD-2-Clause), an interpreter written in .NET. So there is nothing in it that could open a file or a connection: what a program could use has to be handed to it, and it gets `console` and `print`, nothing else.
- **Jint alone is not enough.** Of 45 programs tried on 2027-01-01, none got out, but three took their whole process down (stack overflow in `JSON.stringify`, `toString` and a `Proxy`), and one (`b = b * b` with a BigInt) did not look at the clock. So a program never runs where anything else does:
  - in the browser and in the window of the desktop app in a worker of its own (`CodeWorker`), which is ended after 15 seconds or when the user stops it;
  - for other devices and scheduled tasks in a second `BrainSpawn.exe --run-code` (`CodeProcess`), which does nothing but that, with a limit for its memory from outside.
- `await` and `return` outside of a function are allowed, as models like to write them. Errors name the line.

- Dates are calculated in UTC. In local time, models lose a day wherever the clocks change in between.

## Tables

A program finds the tables of the chat (CSV, TSV, Excel) in `tables["name"]`, each as an array of rows: numbers as numbers, days as 2026-12-31, without the rows that only add up others. The model sees one row of each. The Run button in an answer gives them too. All together they may have 8 million characters; the time limit grows with them, because a browser on an old laptop needs 12 seconds to read 50,000 rows.

## What real models do with it

Eight questions, one run each at temperature 0 on a processor (CodeModelTests, 2027-01-01), right answers:

| | without the tool | with it |
|---|---|---|
| Qwen3 0.6B | 3 | 1 |
| Qwen3 1.7B | 4 | 6 |

The small one prints the numbers of the question instead of calculating with them. So the form of an assistant says that small models are no good at this (below 1 GB), and forbids nothing. The larger one corrects itself when it reads an error. What it still got wrong were mistakes in its programs. Larger models have not been tried yet.

## Not yet

1. **Python.** Most models write it first, and Unsloth runs it. In the browser that would be Pyodide (about 10 MB, downloaded when it is first needed); on the desktop it needs a sandbox that holds, which Python itself does not have.
2. Files of the chat for the program (a table to calculate with), and files that it makes.
3. Pictures: charts, and a page (HTML) shown beside the chat.
4. Scripts that come with a skill.
