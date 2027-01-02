# Measurements of each release

The newest first. Same computer, same questions, or it says so.

## Numbers for the next version, measured 2027-01-02 on the same computer, in the app itself

Test branch 4dd67ce with packages that are not final: SpawnDev.AI 1.8.3-local.4, ILGPU.ML 5.8.91-local.4. One run each, temperature 0, 200 tokens written. Driver, questions and llama.cpp's numbers as below.

| Qwen 4 35B UD-Q4_K_XL | 0.5.0 | next version | llama.cpp, Unsloth's settings |
|---|---|---|---|
| Chat of 32k, tokens/s (short, short, after reading 2,886) | 28.2, 30.2, 26.7 | 29.8, 32.1, 28.8 | 37.5, 39.9, 31.9 |
| The same with a chat of 262k | 16.3, 17.4, 14.5 | 30.0, 32.5, 28.6 | 26.0, 28.4, 21.5 |

| One chat with a long text, room for 262k | first question: until the first word | second question | last question changed and sent again | tokens/s |
|---|---|---|---|---|
| 33,336 tokens | 64 s | 0.75 s | 0.72 s | 27 to 29 |
| 112,695 tokens | 281 s | 0.86 s | 0.90 s | 21 to 23 |
| 239,671 tokens | 963 s | 1.14 s | 1.15 s | 13 to 15 |

All facts asked from the text were right. llama.cpp was not measured with these long texts. Loading the model took 99 s.

## Numbers for 0.5.0, measured 2027-01-01 on NV1080 (GeForce RTX 2060 12 GB, 32 GB RAM)

| | 0.4.0 | 0.5.0 (final packages) | llama.cpp, Unsloth's settings |
|---|---|---|---|
| Qwen 4 35B UD-Q4_K_XL, chat of 32k, tokens/s (short, short, after reading 2,886) | 26.9, 29.1, 25.8 | 28.2, 30.2, 26.7 | 37.5, 39.9, 31.9 |
| The same with a chat of 262k | 15.6, 16.6, 14.0 | 16.3, 17.4, 14.5 | 26.0, 28.4, 21.5 |
| Dory 2.0 4B Q4_K_M in Chrome, tokens/s | 20 to 22 | 20 to 22 | |
| Dory, question of 10,000 characters, until the first words, first and second question | 39.9 s, 20.5 s | 37.3 s, 10.9 s | |
| iPhone 17 and 17 Pro, Qwen2.5 1.5B, tokens/s | not measured side by side | 25 to 32 | |

0.4.0 in Chrome means the live website with SpawnDev.AI 1.8.1. Qwen 4 in 0.5.0 uses its own draft block, llama.cpp ran without drafts. One or two runs each. How long a model takes to open in Chrome depends on the free space on C: and is not in this table.
