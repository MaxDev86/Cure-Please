# Guide for AI coding agents

Cure Please 3 is a pre-alpha WPF app that heals and buffs a Final Fantasy XI party. It reads the game through the sibling `FFXI.Memory` library and sends normal game commands through Windower. It replaces the WinForms version 2.0.4.4, kept in `legacy/`.

## Build, test, publish

Windows and the .NET 10 SDK. Clone [FFXI.Memory](https://github.com/MaxDev86/FFXI.Memory) next to this repository; see the README for the version needed. The app is x64 only.

```bash
dotnet build CurePlease.slnx -c Release
dotnet run --project tests/BardTest/BardTest.csproj -c Release
dotnet publish src/CurePlease/CurePlease.csproj -p:PublishProfile=Debug    # or Release
```

- `tests/BardTest` is a console harness with fake game state, not a unit-test framework, so `dotnet test` does not run it. Despite its name it covers every module. It prints `ok:` or `FAIL` for each check, and its exit code is the number of failures. Run it after every code change and add checks for new behavior.
- It needs no running game. Anything that depends on game timing, the addon, or gear still has to be tested live with the plans in `docs/qa/`. Do not describe a change as tested in game unless it was.
- The publish folders hold the user's profiles, settings, and logs beside the exe. Do not clean or commit them.
- There is no CI.

## Rules

- **Decision layer only.** The app reads memory and sends `/ma`, `/ja`, `/item`, and at most `/target`. No gear swapping (that belongs to GearSwap), no packet reading or injection in the app, and no code patching. The addon observes game events and forwards them to the app.
- **Do not change `legacy/`.** It is a reference and does not build. Its Bard logic was unusable, so do not use it as a model; the new Bard module is a full rewrite.
- **Do not guess game state.** When a read fails or a state is unknown, hold the action and log why.
- **Keep tabs isolated.** `MainWindow` owns only the shared parts: addon listener, global settings, and the registry that stops two tabs from using the same PL. Everything else, including module timers and casting state, belongs to one tab.
- **Always release the cast slot.** Every path through `CastingService` must release it, including failures and cancellation.
- **Do not edit generated files by hand.** Files marked `GENERATED`, and `Core/EnmitySpellCatalog.cs`, come from the scripts in `tools/`. Read a script before running it: some print C# and others overwrite source files.
- Do not commit character names, chat, profiles, or logs, and do not add proprietary EliteMMO binaries.

## Where things are

| Path | Contents |
|---|---|
| `src/CurePlease/InstanceView.xaml.cs` | Wires up one tab: state, casting, settings, engine, modules |
| `src/CurePlease/Themes/DarkTheme.xaml` | The only theme. Use its brushes through `DynamicResource`, not fixed colors |
| `src/CurePlease/HealerStatus.cs`, `ActionText.cs`, `PartyRow.cs` | Status wording and party rows for the main window |
| `src/CurePlease/Core/Engine.cs` | Decision loop: one snapshot per tick, modules offer scored actions |
| `src/CurePlease/Core/PlActionPriority.cs` | Picks the winning action, including the emergency and Convert tiers |
| `src/CurePlease/Core/Modules/` | Cures, Curaga, debuffs, buffs, and job logic |
| `src/CurePlease/Core/CastingService.cs` | Sends one action at a time and waits for its outcome |
| `src/CurePlease/Core/GameStateService.cs`, `GameSnapshot.cs` | Attaching, and the immutable view the modules read |
| `src/CurePlease/Core/AddonListener.cs` | Local UDP events from the addon |
| `src/CurePlease/Settings/` | Profiles, validation, legacy import, settings pages |
| `WindowerAddon/CurePlease3/` | The current addon. The `CurePlease_Addon` folders are the old ones |

Start with [docs/README.md](docs/README.md). Read [casting priority](docs/architecture/casting-priority.md) before changing scores, and the notes in `docs/modules/` before changing Bard, Geomancer, or buff upkeep. Files in `docs/temp/` are working drafts, not documentation.

## Conventions

- Match the surrounding C#: four spaces, explicit `using` directives, braces, block-scoped namespaces. Nullable reference types and implicit usings are off.
- Name branches `feature/`, `fix/`, `chore/`, or `release/` plus a short description. Work on a branch and open a pull request into `master`.
- Add notable changes to `CHANGELOG.md`, and move finished items out of `TODO.md`.
- When behavior changes, update the matching test plan in `docs/qa/`. Regenerate its Word copy with `python tools/md_to_docx.py <file>` (needs `python-docx`).
- If you change the addon protocol, change the addon and `AddonListener` together and check the addon version handling.
