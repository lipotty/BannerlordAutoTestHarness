# Limitations and safety

- **Single-player only.** The harness plays the loaded save; it is not a multiplayer tool.
- **Back up `AT_run.sav`.** The harness (and the game) will modify it.
- **Game version.** Developed against Bannerlord 1.5.7. The UI driver uses reflection (`MoviesAndDataSources`, `_movieIdentifiers`, `HandleClick`); other versions may rename these members and break clicking. The log will show `ui | State=NotFound` and the layer names.
- **UI language.** The configured texts must match the game's language and the mod's exact labels. Use short generic texts (`Yes`, `No`, `Done`) where possible.
- **Mod list.** The harness needs the test module loaded after the base modules and after Harmony/ButterLib/UIExtenderEx/MBOptionScreen if present. Pass the full order with `-ModuleList`.
- **No OCR/ETL/FPS capture** in this repository. The core automation (UI/inquiry/upkeep/stall) does not need them; add PresentMon/OCR if you want performance data.
- **Manual build.** The test module is a Bannerlord mod; build it with MSBuild for your game version.
- **No warranty.** Use at your own risk; keep a copy of the save and the module list.
