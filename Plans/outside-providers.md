# Models from outside providers

Unsloth can use models that run elsewhere (PARITY.md, "Outside providers"). TJ, 2026-12-29: there is nothing Unsloth can do that we cannot do. Written on 2027-01-02, and the first part was built the same night.

**Built (on `warm`):** adding, changing and removing a provider, choosing its models, and chatting with them, in the desktop app and on the website. Tested with a second BrainSpawn and a real small model as the provider (`ProvidersTests`, `ProvidersWindowTests`).

Tools and thinking were tried with a real Qwen3 0.6B as the provider's model.

**Not tried yet:** a real provider with a real key, pictures with such a model, and an answer from a provider on the website. There, OpenRouter's public list of models was read and its refusal without a key was shown (01-02).

**In a backup** (01-02): providers go in without their keys. A backup can come from anybody, and a provider says where the user's words are sent, so a restored one is switched off: its models are on no list and nothing is sent to it until the user has looked at it and saved it. BrainSpawn 0.5.0 would take such a backup for a damaged one, so a backup with providers has format 2, and 0.5.0 asks for an update instead.

**Anthropic's own API** (built on 01-02, `AnthropicWords`): the address decides, so the user has no setting for it. `api.anthropic.com`, or any address that ends with `/messages`, is asked in Anthropic's words, version 2026-10-21.
- Tried: BrainSpawn's own `/v1/messages` as the provider, with a real Qwen3 0.6B that used a tool and thought when asked to. Anthropic itself answers a page, with a refusal, as there was no key. **Not tried:** any answer from Anthropic.
- That version takes no temperature, so creativity, likely words and repetition in the chat settings have no effect there. The settings say so while such a model is chosen.
- Newer models think whenever they find it useful. What they think is shown, as a summary, only with "Think first". Their thoughts are not sent back with the next question, also not between the steps of a tool.
- If a model declines to answer, the chat says so. No other model is asked in its place, because the user has chosen this one.
- The chat is marked to be kept for a few minutes at Anthropic (`cache_control`), so that the next question costs less.

## What the user gets

- On the Models page, **Add a provider**: a name, an address, and a key if it needs one. BrainSpawn asks the provider which models it has, and the user ticks the ones to show.
- The ticked models are in the same list as all others, under the provider's name, for chats, assistants, groups and projects.
- Every chat with such a model says so next to the model's name: "Runs at example.com. What you write is sent there."

## Rules

1. **Nothing leaves the device unless the user has added the provider and chosen its model.** BrainSpawn never changes to such a model by itself: not when a model is missing, too slow or too large, and not in a group or a recipe.
2. **Notes, files, memories and results of tools are part of what is sent.** The form says so before the provider is saved, and that is the one time the user agrees. While such a model is chosen, the chat always shows where the words go.
3. **Keys stay where they were entered.** They are not in a backup, not in a report, not in a log, and no other device of the hive gets them. The desktop app keeps them as it keeps the keys of tool servers.
4. **The hive does not pass a provider's models on** at first. Somebody else's device could spend the user's money with them. Later with a switch of its own, off at first.
5. **No costs in the dark.** The tokens that the provider counted are shown with each answer, as for our own models. BrainSpawn does not know prices and does not guess them.
6. An address without https is accepted only for this computer and the local network (vLLM, LM Studio and llama.cpp at home), and the form says that the connection is not encrypted.

## How

- A provider is one more place where a model can be, like a device of the hive: `ModelInfo.On` names it, and `BrainClient.AskAsync` already takes another way for those. So chats, assistants and groups need no change of their own.
- **First: everything that speaks OpenAI's chat completions**, with streaming, tools, pictures and reasoning: vLLM, llama.cpp, LM Studio, OpenRouter, OpenAI. Then Anthropic's messages.
- **In the desktop app** the request goes through BrainSpawn's own server, so the key never reaches the page. **On the website** the browser asks the provider directly; that works only where the provider allows it (CORS), and the page says so when it does not.
- Errors in the provider's words, shortened: a wrong key, no credit, an unknown model, too long a chat.

## Tests

Real servers, no mocks: llama.cpp's server and BrainSpawn's own OpenAI route as the provider, each in a process of its own, with a real model. A provider that costs money is tried by hand only, with a key that TJ gives.

## For TJ

- Is the sentence under the message box clear enough, or should each new chat with such a model ask?
- Rule 4: should lent devices ever be able to use a paid provider?
