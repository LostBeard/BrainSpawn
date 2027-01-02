# Transcribe

State: written (Worf, 2027-01-01), being tested. It belongs to parity with Unsloth Desktop (PARITY.md, "Transcribe a file").

## What the user gets

- A page **Transcribe**: choose a recording or a video, say which language is spoken, and read the text as it grows. It works in the desktop app and in a browser, and nothing leaves the device.
- Each part has its time. A click on it plays the recording from there, so that a doubtful word can be checked.
- The text can be copied, saved as a file, with or without times, and given to a new chat as a file ("Ask about it"), to have it summed up for example.
- It goes on while the user looks at another page. A chat that is being answered comes first.

## How it works

- The browser reads the file (`decodeAudioData`), in the desktop window too. So all kinds that a browser plays work without code of our own, videos too. All channels are mixed: in an interview each person may have one.
- Whisper hears 30 seconds at once. `SoundPieces` cuts the recording in long pauses, or else at the quietest place between two words, and leaves silence out, because Whisper makes words up when it gets nothing.
- The model is the one for dictation (Whisper tiny). It is downloaded after a question.

## Not yet

1. Better models: tiny is often wrong with names and numbers. Parakeet is far better, but takes 2 to 3 GB on the device (tiny about 0.5). Data will let each call name its model (SpawnDev.AI, PLANS.md row 19, after the iPhones). Then the user can choose.
2. Subtitles (SRT, WebVTT): done with SpawnDev.AI 1.8.2, on the page and for other programs. Each sentence has its time; Whisper tiny often gives whole seconds.
3. Who speaks. The engine can tell voices apart (`ReDimNet2`).
4. Very long recordings: the browser unpacks all of the file into memory, about 230 MB for each hour and channel. Not measured above an hour.
5. A recording in a chat: done on 2027-01-02. It is added like any other file (paper clip, drop, paste), and the chat gets what is said, with times. The language is the one of the Transcribe page, and it is shown while the recording is read. Open: choosing the language in the chat, and playing the recording there.
