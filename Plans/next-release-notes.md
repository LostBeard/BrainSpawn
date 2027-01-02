# Notes for the version after 0.5.0 (draft)

Goes into RELEASE-NOTES.md when the version is raised. Add a line with each finished feature, and check every sentence in the app before the release.

**The website**

- **Install it as an app:** BrainSpawn gets its own window and icon. The button is in Settings, and on an iPhone it's Share, then Add to Home Screen.
- **The screen stays on** while a model is downloaded, or while BrainSpawn answers or makes something. A phone that shares its models with your hive can keep its screen on all the time if you want it to.
- **Check for updates** works for large models, too, and always says what it found.
- **Phones without WebGPU:** the Models page says why models can't run there. A download that fails there no longer fails silently.

## Open before the release

- Final versions of SpawnDev.ILGPU.ML (5.8.91-local.2 has the mended check). Only on the branch try-meanings so far.
- Opening the website without internet: TJ decides about the service worker (PLANS.md).
- Known problems of 0.5.0 that stay: see RELEASE-NOTES.md, and add: Chrome can't use WebGPU on some phones, for example a Galaxy S24 with Samsung's own chip (Xclipse 940, Android 14, tried on 01-02).
