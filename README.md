# Cure Please

Party healing/buffing bot for Final Fantasy XI. Actively maintained continuation of [DanielHazzard/Cure-Please](https://github.com/DanielHazzard/Cure-Please) (discontinued at 2.0.4.4), being modernized to .NET 10 / WPF on top of [FFXI.Memory](https://github.com/MaxDev86/FFXI.Memory).

## Design rule

Cure Please is a decision layer only: it reads game memory and sends `/ma` / `/ja`
(and at most `/target`) commands. It never manages equipment — gear belongs to the
player's client-side tooling (e.g. a GearSwap lua), and packet reading/injection is
out of scope. Bard instrument configuration follows this rule (see
[docs/modules/bard-design-notes.md](docs/modules/bard-design-notes.md)).

## In-game controls

With the PL attached and the CurePlease3 addon loaded, type `/start` in the PL
client to start or resume, and `/pause` or `/stop` to pause. Repeating `/start`
while active does not pause. Commands are accepted only from the PL client's own
outgoing text; monitored characters and incoming chat from other players are ignored.

## Repository layout

- `src/CurePlease/` — the .NET 10 WPF application
- `legacy/` — original 2.0.4.4 WinForms source, kept as the reference for the port.
  Does not build as-is: the committed proprietary EliteAPI binaries were removed.
- `AshitaAddon/`, `WindowerAddon/` — companion addons for Ashita and Windower
- `AGENTS.md` — build steps, rules, and conventions for AI coding agents
- `docs/README.md` — grouped documentation index and recommended starting point
- `docs/architecture/` — runtime, multi-instance, and casting-priority design
- `docs/application/` — settings and profile UI design
- `docs/modules/` — Bard, GEO, and buff-upkeep implementation contracts
- `docs/qa/` — general and per-job QA plans in Markdown and DOCX formats
- `docs/research/` — legacy assessments and historical code reviews
- `CHANGELOG.md`, `TODO.md`, `backlog.md` — project tracking and deferred work

## Building

Requires the .NET 10 SDK. The app is 64-bit only and running it requires the
x64 .NET 10 Desktop Runtime. The FFXI client itself is 32-bit; FFXI.Memory handles that.

```
dotnet build CurePlease.slnx
```

FFXI.Memory is referenced as a project and is expected to be cloned alongside this
repository (e.g. `D:\Code\repos\Cure-Please` next to `D:\Code\repos\FFXI.Memory`).
Use its `main` branch at commit `a356ba0` or later: older versions are 32-bit only and do
not work with the 64-bit app.

## License

GPL v2 — see [LICENSE](LICENSE).
