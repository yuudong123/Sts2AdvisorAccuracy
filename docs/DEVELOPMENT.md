# Development

## How it reads the advisors

SpireAdvisor already works out which action you took on each decision it asked its model about (`AdvisorLoop.ResolvePrevious`). This mod patches that method and `OnFrame` with Harmony and reads SpireAdvisor's private fields by name (`_askedKind`, `_asked`, `_askedReply`, `_prevAction`, `_autoPlay`). If a SpireAdvisor update renames them, the mod logs a warning and stays off. An error while running is logged once and skips that step; it does not switch the mod off.

AIow keeps the decision it shows hints for in its session (`ModEntry.session`: `requested`, one handle per legal action, and `prediction`, one policy logit per handle). The probabilities are the softmax of those logits, as AIow shows them. AIow does not work out what you chose, so this mod logs your inputs outside combat at the game's own entry points (map vote, event and rest options, purchases, rewards, card reward picks, card grid clicks, bundles, the Crystal Sphere, leaving) and matches them to the handles when the next decision shows up.

Test switch: environment variable `ADVISOR_ACCURACY_DEBUG=1` also scores the advisors' own auto-play and logs every scored move.

## Build

`dotnet build -c Release` (add `-p:CopyToModsFolder=true` to copy into the game's `mods/`). The game folder defaults to Steam's standard location; set `STS2_INSTALL_DIR` or pass `-p:Sts2InstallDir=...` otherwise. `Tests/` holds scoring checks: `dotnet run --project Tests -c Release`.
