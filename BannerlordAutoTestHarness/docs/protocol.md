# Harness design notes

This document explains what the test module does in-process and which game APIs it relies on. It is intentionally short; the code is the reference.

## Loop

`AutoTestSubModule.OnApplicationTick` runs every frame:

1. `TryAnswerInquiry()` — if `InformationManager.IsAnyInquiryActive()`, invoke the configured `InquiryData` action and `HideInquiry()`.
2. `TryUiStep()` — walk the topmost non-decoration Gauntlet layers, click the configured `Select`/`Confirm`/`Dismiss` texts.
3. `TryUpkeep()` every 10 s — food/gold floors and troop top-up (map only).
4. Phase machine — `Phases=300@1,300@2` etc.; `ApplySpeed` sets `Campaign.TimeControlMode`/`SpeedUpMultiplier`; a heartbeat writes `GameDay`/`GameHour`.

## UI driver

- `ScreenManager.TopScreen` and `ScreenManager.SortedLayers`.
- The layer's movie roots: `MoviesAndDataSources` (`Item1.Movie.RootWidget`) or `_movieIdentifiers` (`item.Movie.RootWidget`), via reflection.
- `ButtonWidget.HandleClick()` via reflection; `IsVisible/IsHidden/IsEnabled` are checked.
- Text: the first non-empty `TextWidget`/`RichTextWidget` under the button.
- Matching: short texts (≤2 chars) exact; `Done` starts-with (excluding "Retreat"); long texts substring. Layers are visited top-down; the first hit wins.
- Decorations are skipped: `Tooltip`, `MapNameplateLayer`, `SceneLayer`, `GameNotification`, `SceneNotification`, `ChatLog`, `CameraFade`, `LoadingWindow`.

## Dialogue

`Campaign.Current.ConversationManager` is public. After a `Select` on a dialogue option, the module calls `ContinueConversation()` (equivalent to clicking anywhere) until the conversation ends.

## Battle

- `PlayerEncounter.CurrentBattleSimulation` and `BattleSimulation.IsSimulationFinished` (true when `PlayerEncounter.Battle.HasWinner`).
- Before the simulation finishes, the module only logs `Wait=Battle` and never clicks the result button.
- A "Retreat?" inquiry is forced negative; a "Done" that leads to a retreat confirmation is avoided by waiting.

## Inquiries

`InformationManager.OnShowInquiry` is a public event; the module subscribes and keeps the latest `InquiryData`. It chooses `affirmative` by default, `negative` when the title/text matches `NegativeTitles` or contains "Retreat", then invokes the action and hides the inquiry. Single-option popups are simply confirmed.

## Upkeep

- Food: `MobileParty.MainParty.ItemRoster.TotalFood`; add `FoodItem` (default `grain`).
- Gold: `Hero.MainHero.Gold` (setter via reflection, as there is no public setter).
- Troops: `MemberRoster.AddToCounts(troop, n)`; only on the map (not inside an encounter).

## Stall

The module writes `GameHour = (int)CampaignTime.Now.ToHours` in the heartbeat/speed logs. The runner treats 300 s without a `GameHour` change as a stall, captures a screenshot, writes `conclusion.md`, and stops the game. Do not lower the threshold below the normal in-game day length (1x ≈ 75 s).

## Logs

All lines start with `[AUTOTEST]`; stable markers: `module |`, `campaign |`, `phase |`, `setup |`, `assert |`, `ui |`, `inquiry |`, `upkeep |`, `guard |`, `speed |`, `heartbeat |`, `run |`. The runner greps these.
