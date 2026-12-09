---
name: bannerlord-autotest
description: Set up, configure and run BannerlordAutoTestHarness — an in-process autotest harness for Mount & Blade II: Bannerlord mods. Use when the user asks to automate Bannerlord mod testing, run unattended sessions, drive menus/encounters/incidents, or read the harness reports. Covers the test module, the autotest.ini scenarios, run_autotest.ps1, run_suite.ps1, the stall conclusion and the troubleshooting.
---

# Bannerlord autotest harness

Use this skill when the user wants to run a Bannerlord mod unattended or automate a scenario (encounter, incident, menu flow) and read a report.

## Prerequisites

- Bannerlord single-player (developed against 1.5.7).
- The `BannerlordAutoTest` module built and deployed to `Modules\BannerlordAutoTest\` (SubModule.xml, DLL, ModuleData\autotest.ini).
- A test save named `AT_run` (back it up).
- PowerShell 5.1; the repo's `scripts\run_autotest.ps1` / `run_suite.ps1`.

## Workflow

1. **Configure** `Modules\BannerlordAutoTest\ModuleData\autotest.ini`:
   - `Save=AT_run`; `Phases=...`;
   - `[ui] Select/Continue/Confirm/Dismiss`: the exact UI texts from the user's game language and mod;
   - `[setup]` / `[assert]` for the scenario; `[upkeep]`/`[inquiry]` only if needed.
2. **Keep the module list**: add `BannerlordAutoTest` and the user's mods to `-ModuleList` (the runner has a sane default).
3. **Run**:
   ```powershell
   .\scripts\run_autotest.ps1 -Tag <tag>
   ```
4. **Read** `runs\<stamp>_<tag>\report.md`; the assertions (`Result=PASS/FAIL`), the phases, the `RESULT` (OK/VOID/FAIL).
5. **On a stall** (`VOID`, `stalled=True`): read `conclusion.md` (phase, last GameHour, last 50 log lines, screenshot). Classify:
   - a missing/incorrect UI text → edit the INI and rerun once;
   - an environment issue (focus, overlay) → refocus/restart and rerun once;
   - a code/reflection issue → report the last log lines and the suspected API; do not guess.
6. **Queue**: `.\scripts\run_suite.ps1 -Plan` then `-Apply`; read `runs\suite_<stamp>\summary.md`.

## Rules of thumb

- Short texts are exact; long texts are substrings; the topmost layer wins.
- Never click a battle "Done" before `IsSimulationFinished`; the module already waits.
- The stall threshold is 300 s of no `GameHour` change; do not lower it below the normal day length.
- The test module writes `runs\...`; the user's game folder is only written by the deployment (the user).
- Back up the save; this harness plays it.

## When it fails

Report exactly: the last `ui |`/`inquiry |`/`GameHour` log lines, the open screen (screenshot), the game version and the module list. Do not invent API names; if the reflection breaks, reduce the scenario to a log-only run and confirm the layer/property names in the game's assembly.
