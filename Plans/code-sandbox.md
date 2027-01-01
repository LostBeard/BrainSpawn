# Running code

State: Python and JavaScript are done, and programs get the tables of a chat (Worf, 2027-01-01). It belongs to parity with Unsloth Desktop (PARITY.md, "Code execution in a sandbox").

## What the user gets

- **A tool for assistants, "Run code".** The model writes a small program in Python (or JavaScript) and reads what it prints, instead of guessing at things with many steps: counting, sorting, dates, statistics. The chat shows the program and its result, like every other tool.
- **Code in an answer has a bar with buttons:** copy, and for Python and JavaScript "Run". The result stands below it. A program that is running can be stopped.
- **Charts and files.** What a program draws with `matplotlib.pyplot` and what it writes to a file stands below its result, in a chat and under the Run button, and can be saved. It stays with the chat.
- It works in the browser, in the desktop app, and for an assistant that another device in the hive or a scheduled task uses.
- A program can reach no files, no internet and nothing of the app. It gets 10 seconds and 128 MB.

## How it works

- **Python** is the real one, version 3.14, made for WebAssembly (WASI preview 1) by Brett Cannon, one of its core developers. It is not Pyodide: that one reaches the page through its `js` module, and is larger.
  - All that it can ask of the world are 42 calls, and our own code answers them (`Wasi.cs`): files that exist only in memory, a clock, random numbers, and what it prints. There is no call for a network that does anything, and none that leads to a disk. Sleeping takes no time: the clock just goes on.
  - In a browser it runs in the browser's own WebAssembly (`BrowserPython`), on the desktop in Wasmtime (Apache-2.0, `PythonHost`). It is the same file and the same answers to its calls in both.
  - The file is `wwwroot/python/python-3.14.bin`, 4.7 MB, loaded when it is first needed. `tools/PythonPack` makes it: without what is only for debugging, with a limit of 384 MB for its memory (a program that wants more gets a MemoryError), and with its library compiled, so that it starts in 25 ms instead of 180.
  - Its own library is there, and two of ours (below). The error for `import pandas` says so, and names what there is.
  - **matplotlib is a small one of our own** (`Python/Library/matplotlib/pyplot.py`), because every model knows how to call it. It draws SVG: lines, bars, points, histograms, pies, areas and subplots. What it can't draw ends in an error that names what it can. Each chart is drawn twice, 680 and 360 pixels wide, so that it can be read on a phone. The colours follow the theme. They are ours and not the ones a program asks for, except for which hue, and a fixed order keeps neighbours apart for the colour-blind.
  - **numpy is a small one of our own as well** (`Python/Library/numpy`), because programs that draw a function nearly always ask for it. It is plain Python: arrays with any number of dimensions, slices that share their numbers, sums along an axis, sorting, statistics, random numbers, lines through points, and small matrices. It is slow next to the real one, and its random numbers are others for the same seed. What it lacks (fft, small integer types, eigenvalues of matrices that are not symmetric) ends in an error that says so.
  - A program may give the user 8 files of 300 KB each. The model is told their names, not what is in them.
  - The value of a last line is shown even when nothing prints it, as in a notebook. Errors name the line and what stands there.
  - Measured on PIGEON: 1.4 s in the page with the start of its worker, as long as JavaScript. On the desktop the first program ever takes 4 s more, while Wasmtime translates Python for the processor.
- The app sees by itself which of the two languages a model has written (`CodeTool.LanguageOf`).
- **JavaScript** is run by Jint (BSD-2-Clause), an interpreter written in .NET. So there is nothing in it that could open a file or a connection: what a program could use has to be handed to it, and it gets `console` and `print`, nothing else.
- **Jint alone is not enough.** Of 45 programs tried on 2027-01-01, none got out, but three took their whole process down (stack overflow in `JSON.stringify`, `toString` and a `Proxy`), and one (`b = b * b` with a BigInt) did not look at the clock. So a program never runs where anything else does:
  - in the browser and in the window of the desktop app in a worker of its own (`CodeWorker`), which is ended after 15 seconds or when the user stops it;
  - for other devices and scheduled tasks in a second `BrainSpawn.exe --run-code` (`CodeProcess`), which does nothing but that, with a limit for its memory from outside.
- `await` and `return` outside of a function are allowed, as models like to write them. Errors name the line.

- Dates are calculated in UTC. In local time, models lose a day wherever the clocks change in between.

## Tables

A program finds the tables of the chat (CSV, TSV, Excel) in `tables["name"]`, each as an array of rows: numbers as numbers, days as 2026-12-31, without the rows that only add up others. The model sees one row of each. The Run button in an answer gives them too. All together they may have 8 million characters; the time limit grows with them, because a browser on an old laptop needs 12 seconds to read 50,000 rows.

## What real models do with it

Eight questions, one run each at temperature 0 on a processor (CodeModelTests, 2027-01-01), right answers:

| | without the tool | with JavaScript | with Python |
|---|---|---|---|
| Qwen3 0.6B | 3 | 1 | not tried |
| Qwen3 1.7B | 4 | 6 | 6 |

Asked for six charts (bars, a function, a pie, sine and cosine, a week, a histogram), it drew all six at the first try, three of them with numpy (`A_model_draws_charts`).

With Python each program ran at the first try. One of its two misses was a Fibonacci number, counted one too short; the other was no calculation at all ("Who wrote Hamlet?").

The small one prints the numbers of the question instead of calculating with them. So the form of an assistant says that small models are no good at this (below 1 GB), and forbids nothing. The larger one corrects itself when it reads an error. What it still got wrong were mistakes in its programs. Larger models have not been tried yet.

## Not yet

1. pandas, and the real numpy. They would have to be built for WASI.
2. Other files of the chat than tables for the program.
3. A page (HTML) shown beside the chat.
4. Scripts that come with a skill.
