# Measurements of each release

The newest first. Same computer, same questions, or it says so.

## Numbers for 0.5.0, measured 2027-01-01 on NV1080 (GeForce RTX 2060 12 GB, 32 GB RAM)

| | 0.4.0 | 0.5.0 (final packages) | llama.cpp, Unsloth's settings |
|---|---|---|---|
| Qwen 4 35B UD-Q4_K_XL, chat of 32k, tokens/s (short, short, after reading 2,886) | 26.9, 29.1, 25.8 | 28.2, 30.2, 26.7 | 37.5, 39.9, 31.9 |
| The same with a chat of 262k | 15.6, 16.6, 14.0 | 16.3, 17.4, 14.5 | 26.0, 28.4, 21.5 |
| Dory 2.0 4B Q4_K_M in Chrome, tokens/s | 20 to 22 | 20 to 22 | |
| Dory, question of 10,000 characters, until the first words, first and second question | 39.9 s, 20.5 s | 37.3 s, 10.9 s | |
| iPhone 17 and 17 Pro, Qwen2.5 1.5B, tokens/s | not measured side by side | 25 to 32 | |

0.4.0 in Chrome means the live website with SpawnDev.AI 1.8.1. Qwen 4 in 0.5.0 uses its own draft block, llama.cpp ran without drafts. One or two runs each. How long a model takes to open in Chrome depends on the free space on C: and is not in this table.
