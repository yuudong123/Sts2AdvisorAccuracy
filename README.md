# Advisor Accuracy

Shows in a floating panel how closely your choices outside combat match [SpireAdvisor](https://github.com/YuuLuo/spire-advisor)'s recommendations. Needs SpireAdvisor 1.9.0 (game 0.115.0); without it the mod does nothing.

The panel is styled like SpireAdvisor's HUD (same fonts, colours and HUD scale) and hides with it (F8). Drag it anywhere; the fold button shrinks it to one line. Position and fold state are saved in `mod_configs/AdvisorAccuracy/settings.json`. It shows the accuracy without and with shops, the move count, and a breakdown by kind (map, card rewards, events, rest sites, card choices, shops).

## Install

Subscribe on the [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3855053765), or download `AdvisorAccuracy-<version>.zip` from [Releases](https://github.com/yuudong123/Sts2AdvisorAccuracy/releases) and extract it into the game's `mods/` folder (you get `mods/AdvisorAccuracy/`). SpireAdvisor must be installed too. This mod follows SpireAdvisor's [GitHub releases](https://github.com/YuuLuo/spire-advisor/releases) (currently 1.9.0) and is updated whenever SpireAdvisor updates; a Workshop copy of SpireAdvisor may be a different version and may not work, so getting the latest SpireAdvisor from GitHub is recommended.

## Scoring

- A move scores SpireAdvisor's probability for the chosen option divided by the best option's: the best option scores 100%, and a near tie (49.9% against 50.1%) scores nearly 100%. Identical options (two copies of the same card with the same upgrade and enchantment, potion or relic) are one choice and pool their probability; SpireAdvisor already merges identical cards in card selects, so picking any copy scores the same.
- Only choices outside combat count: map, card rewards, events, rest sites, card choices outside combat, card packs, the Crystal Sphere, shops. Combat and anything chosen during combat (discard, exhaust choices) never count. Reward screens (gold, potions, relics) and chests do not count either, since they are almost always 100%.
- Not counted: decisions with a single legal choice, moves made by SpireAdvisor's auto-play (F10) or single-step assist (F9), and decisions where SpireAdvisor had no answer yet or could not tell what you picked.
- **Shops.** A shop visit counts as one move: the mean of its steps (each purchase, and leaving). A step takes the best of what you bought there and what was on sale there and bought later in the same visit, so buying the advisor's two items in the other order costs nothing, unless the order changed what you could afford. Items are compared as items, so an item the Courier restocks into a bought slot never counts as on sale earlier. Choosing the card to remove at the shop is scored as its own move and counts only in "with shops".
- The first number leaves out everything done in shops; "with shops" includes it.
- **A choice counts once it goes through.** Each choice waits until the next decision appears. If that decision is one already waiting, shown again unchanged (same gold, HP, deck, relics, potions and options), the player cancelled back to it, so that choice and everything after it are dropped: picking Smith, choosing a card and backing out counts nothing. A card select does not confirm the choice that opened it; the next other decision, a room change or a run save does. Skipping a card reward leaves the reward on the reward screen, so the skip waits until the player leaves the reward screen; reopening that reward drops the skip and only the final pick counts.

Each run's tally is saved in `mod_configs/AdvisorAccuracy/runs/` (the 100 most recent runs).

**Saves, Continue and floor restart.** Whenever the game writes the run save file, the tally is committed with that save's time. Loading a run from a save (Continue, or Undo And Restart's floor restart, which reloads the same save) puts the tally back to what was committed with it, so a choice made after the save and replayed counts once. The choice that led to a save (the map node, the Neow option) is in that save, so it stays counted. If a save is loaded that this mod never saw being written (the mod was added mid-run), the tally is kept as it is and tied to that save. Undo And Restart's undo/redo works only inside combat, which is never scored, so it does not change the tally.

## How it reads SpireAdvisor

SpireAdvisor already works out which action you took on each decision it asked its model about (`AdvisorLoop.ResolvePrevious`). This mod patches that method and `OnFrame` with Harmony and reads SpireAdvisor's private fields by name (`_askedKind`, `_asked`, `_askedReply`, `_prevAction`, `_autoPlay`). If a SpireAdvisor update renames them, the mod logs a warning and stays off. An error while running is logged once and skips that step; it does not switch the mod off.

Test switch: environment variable `ADVISOR_ACCURACY_DEBUG=1` also scores SpireAdvisor's auto-play and logs every scored move.

## Build

`dotnet build -c Release` (add `-p:CopyToModsFolder=true` to copy into the game's `mods/`). The game folder defaults to Steam's standard location; set `STS2_INSTALL_DIR` or pass `-p:Sts2InstallDir=...` otherwise. `Tests/` holds scoring checks: `dotnet run --project Tests -c Release`.

---

# Advisor Accuracy (한국어)

설치: [스팀 창작마당](https://steamcommunity.com/sharedfiles/filedetails/?id=3855053765)에서 구독하거나, [Releases](https://github.com/yuudong123/Sts2AdvisorAccuracy/releases)에서 zip을 받아 게임의 `mods/` 폴더에 풉니다(`mods/AdvisorAccuracy/`). SpireAdvisor도 설치돼 있어야 합니다. 이 모드는 SpireAdvisor의 [GitHub 릴리즈](https://github.com/YuuLuo/spire-advisor/releases)(현재 1.9.0)를 기준으로 하고 SpireAdvisor가 업데이트될 때마다 맞춰 갱신합니다. 창작마당의 SpireAdvisor는 버전이 달라 맞지 않을 수 있으니 GitHub에서 최신 버전을 받는 것을 추천합니다.

전투 밖 선택이 [SpireAdvisor](https://github.com/YuuLuo/spire-advisor) 추천과 얼마나 일치하는지 떠 있는 패널에 보여 줍니다. 패널은 SpireAdvisor HUD와 같은 모양이고 F8로 함께 숨겨지며, 끌어서 옮기고 접을 수 있습니다. SpireAdvisor 1.9.0(게임 0.115.0)이 있어야 하고, 없으면 아무것도 하지 않습니다.

- 고른 선택지의 확률을 최선수의 확률로 나눠 계산합니다. 최선수는 100%이고, 49.9%와 50.1%처럼 거의 같으면 거의 100%입니다. 똑같은 선택지(강화·인챈트까지 같은 카드, 같은 포션·유물)는 확률을 합쳐 하나로 봅니다. 카드 선택 화면에서는 SpireAdvisor가 같은 카드를 이미 하나로 묶으므로 어느 장을 골라도 점수가 같습니다.
- 지도, 카드 보상, 이벤트, 휴식, 전투 밖 카드 선택, 카드 묶음, 수정 구슬, 상점만 셉니다. 전투와 전투 중 선택, 보상 화면(골드·포션·유물), 상자는 셈하지 않습니다.
- 선택지가 하나뿐인 결정, 자동 플레이(F10)나 한 수 실행(F9)으로 둔 수, 추천이 나오기 전에 고른 수는 빠집니다.
- 상점 방문 한 번은 한 수입니다. 각 단계(구매, 나가기)는 "그 단계에서 산 것"과 "그 단계에 진열돼 있었고 이번 방문에서 나중에 산 것" 중 가장 좋은 점수로 채점하고, 그 평균이 방문 점수입니다. 순서만 바꿔 산 것은 깎이지 않고, 배달원이 새로 채운 물건은 이전 단계에 있던 것으로 치지 않습니다.
- 첫 숫자는 상점에서 한 일을 모두 뺀 값이고, "상점 포함"은 넣은 값입니다.
- 선택은 확정될 때 반영됩니다. 다음 결정이 나올 때까지 기다렸다가, 그 결정이 기다리던 결정과 똑같은 모습(골드, 체력, 덱, 유물, 포션, 선택지가 같음)으로 다시 나오면 취소로 보고 그 선택과 이후 선택을 버립니다. 그래서 강화를 고르고 카드를 골랐다가 취소하면 아무것도 세지 않습니다. 카드 보상 넘기기는 보상 화면을 떠날 때 확정되고, 넘긴 보상을 다시 열면 넘기기는 버리고 마지막 선택만 셉니다.
- 런 저장이 만들어질 때마다 점수도 함께 기록하고, 저장에서 런을 불러오면(이어하기, Undo And Restart의 층 다시 시작) 그 저장 시점 점수로 되돌립니다. 저장을 만든 선택(지도 이동, 니오우 선택)은 그 저장에 들어 있으므로 되돌려도 남습니다. 언두/리두는 전투 안에서만 동작하고 전투는 채점하지 않으므로 점수에 영향이 없습니다.
