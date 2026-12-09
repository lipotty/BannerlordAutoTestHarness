# BannerlordAutoTestHarness

An **in-process autotest harness for Mount & Blade II: Bannerlord mods**. It loads a save, advances the campaign at 1x/4x, drives the UI (menus, encounters, incidents, inquiries), keeps the party alive, and produces a report — so you can run a mod overnight and read the result the next morning instead of babysitting the game.

It was extracted from a real mod's test pipeline; all game/mod-specific values (troops, dialogue texts, incident options) are **configuration**, not code.

## Features

- In-process UI driver (no external mouse/keyboard): Gauntlet layers, buttons, dialogue, battle result, inquiries.
- Scenario config in a simple INI: the texts to click, setup troops/gold, assertions, upkeep floors, inquiry policy.
- 1x / 4x phases, `GameHour` stall detection (5 min), screenshot + `conclusion.md` on a stall.
- Multi-scenario queue: run several INI variants in one session, collect a summary.
- Runs headless from PowerShell; no game code changes.

## Requirements

- Windows, single-player Bannerlord (developed against 1.5.7; the reflected APIs may differ on other versions).
- .NET Framework 4.7.2, Visual Studio 2022 / MSBuild.
- PowerShell 5.1.
- A save named `AT_run` (the test module loads it) — **back it up**, the harness plays it.

## Build & install

1. Open `src/BannerlordAutoTest/BannerlordAutoTest.csproj`; the `HintPath`s point to `..\..\..\steam\steamapps\common\Mount & Blade II Bannerlord\...`. Edit them (or set the `BannerlordDir` property) to your game path.
2. Build:
   ```powershell
   & "C:\Program Files\Microsoft Visual Studio\2022\...\MSBuild\Current\Bin\MSBuild.exe" "src\BannerlordAutoTest\BannerlordAutoTest.csproj" -p:Configuration=Release -t:Rebuild
   ```
3. Deploy:
   ```
   Modules\BannerlordAutoTest\
     SubModule.xml                      (copy from src\SubModule.xml)
     bin\Win64_Shipping_Client\BannerlordAutoTest.dll
     ModuleData\autotest.ini            (copy from examples\autotest.ini and edit)
   ```
4. Add the module to the game's launcher (the `-ModuleList` below) — it must load after the base modules.

## Quick start

1. Put your test save in the saves folder as `AT_run.sav` (back up the original).
2. Edit `Modules\BannerlordAutoTest\ModuleData\autotest.ini`:
   - `Save=AT_run`;
   - `[ui]` texts: the **exact** labels from your game language (encounter option, confirmation, dismissal buttons);
   - `[setup]` / `[assert]` for your scenario.
3. Run:
   ```powershell
   .\scripts\run_autotest.ps1 -Tag smoke
   ```
4. Read `runs\<stamp>_<tag>\report.md` and `autotest.log`.

## Configuration reference

### Top level

| key | meaning |
|---|---|
| `Save` | save name to load (no `.sav`) |
| `Phases` | `<seconds>@<speed>,...`; speed 1 = 1x, 2 = 4x |
| `StartDelay` / `Settle` / `QuitAfter` | startup/settle wait, quit after the phases |

### `[ui]`

| key | meaning |
|---|---|
| `Select` | priority list of texts to click first (dialogue/incident options), comma-separated |
| `Continue` | optional "continue" text used after a selection |
| `Confirm` | the next screen's confirmation text (e.g. Send troops / Done) |
| `Dismiss` | generic dismissal texts; tried on the topmost layer first |
| `TroopGuard` / `GuardTroop` | if the party is below N (and not in an encounter), add this troop |
| `TrimTo` | trim non-hero troops at setup (0 = keep) |
| `After` | troops added **after** the trim: `id:count,id:count` |

Short texts (`Yes`, `No`, `Done`) are matched exactly; long texts by substring. The topmost non-decoration Gauntlet layer wins.

### `[setup]` / `[assert]`

- `gold=N` raises the player's gold to N (never lowers).
- `troops=id:count` or `auto:count` adds troops.
- Assertions: `gold=>=N`, `troops=<id>:>=N`, `owns=<id>:>=N`, `party=>=N`.

### `[upkeep]`

Optional: `FoodBelow` / `FoodAdd` / `FoodItem` (food top-up) and `GoldBelow` / `GoldAdd` (gold floor), checked every 10 s on the map.

### `[inquiry]`

Auto-answers `InformationManager` inquiries: `Default=affirmative|negative`; `NegativeTitles` forces "cancel" for titles containing any of the listed substrings (e.g. `Retreat`).

### `[block]`

The module can mark a blocked state (`Policy=void`); the runner treats a blocked phase as VOID.

## Runner

```powershell
.\scripts\run_autotest.ps1 [-GameRoot <path>] [-TestModule BannerlordAutoTest] [-Save AT_run] [-ModuleList <...>] [-Tag smoke] [-RunTimeoutMinutes 25] [-StallSeconds 300]
```

- `-ModuleList` defaults to the standard modules + the test module; extend it with your mods.
- The runner clears the test module's log, launches the game, waits for `campaign | State=Ready`, watches `GameHour`, and writes `runs\<stamp>_<tag>\report.md`.
- Exit codes: `0` OK, `2` VOID (stall), `1` FAIL.

## Scenarios / suite

```powershell
copy examples\suite.json scripts\suite.json   # or pass -SuitePath
.\scripts\run_suite.ps1 -Plan                 # print the scenarios only
.\scripts\run_suite.ps1 -Apply -WindowMinutes 480
```

`-Apply` backs up the module INI, applies each scenario's overrides/asserts, runs the runner, restores the INI, and writes `runs\suite_<stamp>\summary.md`. A VOID/FAIL does **not** stop the queue.

## Stall handling

If the campaign clock (`GameHour`) does not move for 300 s, the runner:

1. takes a screenshot;
2. writes `conclusion.md` with the last 50 log lines;
3. stops the game and returns `VOID`.

The conclusion has placeholders for the cause/fix/retry — the harness does not guess.

## Troubleshooting

| symptom | check |
|---|---|
| module not loaded | the module list; `Modules\BannerlordAutoTest\SubModule.xml`; the DLL path |
| campaign not ready | the `AT_run.sav` exists; the game version; the log |
| UI not clicked | exact texts (game language); `ui \| State=NotFound` in the log; the layer name |
| stuck at 5 min | what screen is open; `conclusion.md`; the screenshot |
| Safe Mode popup | `safely_exited` in the engine config (the runner sets it) |
| reflection errors | the game version vs the reflected layer/property names |

## Limitations

- Single-player only; no anti-cheat concerns for SP, but **back up saves**.
- The UI driver relies on reflected Gauntlet internals; game updates can break it.
- No OCR/ETL/FPS capture in this repo; add PresentMon/OCR separately if needed.
- The test module is a mod: it must be enabled in the launcher and is not shipped with the game.
- Use at your own risk; no warranty.

## License

MIT — see [LICENSE](LICENSE).
