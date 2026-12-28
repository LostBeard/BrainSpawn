# BrainSpawn: read this first

1. **Read [PLANS.md](PLANS.md) before doing anything.** It has what TJ asked for, and that is what this app is for. [Plans/PLAN-BrainSpawn.md](Plans/PLAN-BrainSpawn.md) says how, and [Plans/PARITY.md](Plans/PARITY.md) compares the app with Unsloth Desktop.
2. **When TJ asks for something or gives a detail, write it into the table there at once**, with the date, before going on with the work. Also when it was said in passing, and also when another agent passes it on.
3. **Before each release, go through the table row by row.** Try each point in the app that is to be released, bring its state up to date, and tell TJ what is still open.
4. A limit that is set "for now" is an open point and goes into the table.
5. The rules for all SpawnDev projects are in `AGENTS.md` in the folder of all projects.

## Test runs

- Run tests with `node tools/test-stats.mjs Server|Web|Desktop [--filter ...]`, not with `dotnet test`. It keeps the time of every test and the speeds in the folder BRAINSPAWN_STATS, and compares them with the last run and the last release.
- The full runs before a release get `--release v0.3.8`. `SpeedTests` with real models belongs to them.
- A test that takes twice as long, all of them together a quarter more, or a speed that drops by a fifth: find out why before the release. Exit code 3 says so.
