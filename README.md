# Advisor Accuracy

**English** | [한국어](README.ko.md)

A Slay the Spire 2 mod that shows how closely your choices outside combat match the recommendations of an AI advisor mod, in a small floating panel.

It needs one of these mods and does nothing without them:

- [SpireAdvisor](https://github.com/YuuLuo/spire-advisor) 1.9.0
- [AIow](https://steamcommunity.com/sharedfiles/filedetails/?id=3856723951) 0.1.0

Game version: `0.115.0` (beta branch).

## Install

- **Steam Workshop:** subscribe on the [Workshop page](https://steamcommunity.com/sharedfiles/filedetails/?id=3855053765).
- **Manual:** download `AdvisorAccuracy-<version>.zip` from [Releases](https://github.com/yuudong123/Sts2AdvisorAccuracy/releases) and extract it into the game's `mods` folder, so that the files end up in `mods/AdvisorAccuracy/`.

**With SpireAdvisor:** get it from its [GitHub releases](https://github.com/YuuLuo/spire-advisor/releases). This mod follows those releases; the Workshop copy may be a different version and may not work.

**With AIow:** keep its hints (F4) or win rate on. Choices are scored only while AIow works out its hints.

## The panel

- Shows your accuracy without and with shops, the number of moves, and a breakdown by kind (map, card rewards, events, rest sites, card choices, shops).
- Drag it anywhere. The fold button shrinks it to one line.
- F8 hides it together with SpireAdvisor's own HUD, if SpireAdvisor is installed.
- With both advisors installed, each keeps its own tally of the same run. Click the panel title to switch between them.

## Scoring

- Your pick scores its probability divided by the best option's. The best option is 100%, and a near tie (49.9% against 50.1%) is nearly 100%.
- Only choices outside combat count. Choices with a single option and moves made by the advisor itself are left out.
- Identical options, such as copies of the same card, are one choice: picking any copy scores the same.
- A shop visit counts as one move, and the order in which you buy things does not matter unless it changed what you could afford.
- A choice counts once it goes through. Backing out of a screen counts nothing.
- Continue, and the floor restart of [Undo And Restart](https://github.com/yuudong123/Sts2UndoAndRestart), put the tally back to the save, so a replayed choice counts once.

All rules and known gaps: [docs/SCORING.md](docs/SCORING.md).

## Development

How the mod reads the advisors, and how to build and test it: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).
