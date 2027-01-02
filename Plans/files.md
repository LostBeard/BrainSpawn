# Files in chats: how passages are found

A file that fits is read as a whole. Of a longer one, a question brings the passages that fit best (`Passages` in `src/BrainSpawn.Brain/TextFile.cs`). A passage has up to 700 characters.

## By words

Passages that share the most telling words with the question (BM25), with the beginnings of longer words, so that "invoices" finds "invoiced". It works in every language, needs no model and takes no time.

## By meaning, too (since 2027-01-02, on `warm`)

"Can I keep a dog?" shares no word with "Animals are not allowed." A switch in Settings, **Search long files by meaning**, off until the user wants it. It needs MiniLM (46 MB), the same model that finds skills.

For each question, MiniLM reads the 32 passages that are most promising by their words, and some from everywhere when fewer share any. What they mean is kept for the next questions. A slow device stops after 4 seconds with those it has, and if anything goes wrong, words decide alone. So an answer never fails because of this.

When a long file is added, its passages are compared ahead while the user is still writing, for up to 20 seconds. At 30 to 40 ms for a passage on a GeForce 940MX that is enough for about 500, which is a file of more than 100 pages (calculated, not measured). The first question then has more than 32 to choose from, and does not wait for the model.

What was compared is kept on the device beside the file (folder `meanings`, a byte for each of the 384 numbers, about 0.5 KB for a passage) and deleted with it. It is in no backup, because it can be found out again. Nothing is kept for temporary chats.

### Measured on 2027-01-02

With the room of a chat of 4,096 tokens, which is about seven passages. "Found": the passage with the answer is among them. The sets are public: SciFact (claims about 980 abstracts of papers, 3,197 passages) and XQuAD (questions about Wikipedia). The plan is this project's own, with questions in other words than its text.

| Questions | Words | Words and meaning, 32 passages |
|---|---|---|
| SciFact, 300 | 84.3% found, 68.3% in first place | **88.7%, 76.3%** |
| BrainSpawn's plan, 16 | 14 found, 6 in first place | **16**, 6 |
| XQuAD in English, 298 | 98.7%, 91.3% | **99.3%, 93.3%** |

- **How many passages:** 16 gave 87.7% on SciFact, 32 88.0%, 50 88.3%, 100 88.7% and all 3,197 91.0% (with the first way of putting both together, see below). MiniLM takes about 30 ms for a passage on a GeForce 940MX and 155 ms on PIGEON's processor, so all of them would be minutes for a long book, and 32 are a second.
- **How both are put together:** adding the places in the two orders (reciprocal rank fusion) found 88.0%. Adding the scores found 88.7%, and a question for "flat 17" still gets flat 17 when all passages mean about the same.
- **Only English.** In other languages MiniLM does harm: with the first way, the right passage was found for 85% instead of 89% of the questions in Arabic, and for 86% instead of 94% in Russian. In German and Spanish nothing was won. So it is used only when both the file and the question are in English, told by small words such as "the" and "which". Of 1,200 texts in five other languages none was taken for English.

## Open

- A model for other languages: multilingual E5 or BGE-M3, when SpawnDev.AI can run one.
- Comparing the rest of a long file while nothing else is going on. With all passages compared it is about 91% instead of 88.7%.
- Faster in a browser: on PIGEON's HD 620 a passage takes 170 ms there, so a question compares 24 and not 32.
