# Advisor Accuracy (수 일치도)

[English](README.md) | **한국어**

전투 밖 선택이 AI 어드바이저 모드의 추천과 얼마나 일치하는지 작은 패널로 보여 주는 Slay the Spire 2 모드입니다.

아래 모드 중 하나가 필요하고, 둘 다 없으면 아무것도 하지 않습니다.

- [SpireAdvisor](https://github.com/YuuLuo/spire-advisor) 1.9.0
- [AIow](https://steamcommunity.com/sharedfiles/filedetails/?id=3856723951) 0.1.0

게임 버전: `0.115.0`(베타 브랜치)

## 설치

- **스팀 창작마당:** [창작마당 페이지](https://steamcommunity.com/sharedfiles/filedetails/?id=3855053765)에서 구독합니다.
- **수동 설치:** [Releases](https://github.com/yuudong123/Sts2AdvisorAccuracy/releases)에서 `AdvisorAccuracy-<버전>.zip`을 받아 게임의 `mods` 폴더에 풉니다. 파일이 `mods/AdvisorAccuracy/` 안에 들어가면 됩니다.

**SpireAdvisor를 쓴다면:** [GitHub 릴리즈](https://github.com/YuuLuo/spire-advisor/releases)에서 받으세요. 이 모드는 그 릴리즈에 맞춰 갱신합니다. 창작마당판은 버전이 달라 동작하지 않을 수 있습니다.

**AIow를 쓴다면:** 힌트(F4)나 승률 표시를 켜 두세요. AIow가 힌트를 계산하는 동안만 채점됩니다.

## 패널

- 상점 제외 / 상점 포함 일치도, 수의 개수, 종류별(지도, 카드 보상, 이벤트, 휴식, 카드 선택, 상점) 일치도를 보여 줍니다.
- 드래그해서 옮길 수 있고, 접기 버튼을 누르면 한 줄로 줄어듭니다.
- SpireAdvisor가 있으면 F8로 SpireAdvisor 화면과 함께 숨겨집니다.
- 두 어드바이저가 모두 있으면 같은 런을 따로 집계합니다. 패널 제목을 누르면 보이는 쪽이 바뀝니다.

## 채점

- 고른 선택지의 확률을 최선수의 확률로 나눕니다. 최선수는 100%이고, 49.9%와 50.1%처럼 거의 같으면 거의 100%입니다.
- 전투 밖 선택만 셉니다. 선택지가 하나뿐인 결정과 어드바이저가 직접 둔 수는 빠집니다.
- 같은 카드 여러 장처럼 똑같은 선택지는 하나로 봅니다. 어느 장을 골라도 점수가 같습니다.
- 상점 방문 한 번은 한 수입니다. 사는 순서는 살 수 있는 물건이 달라지지 않는 한 상관없습니다.
- 선택은 확정될 때 반영됩니다. 고르다가 취소하면 세지 않습니다.
- 이어하기나 [Undo And Restart](https://github.com/yuudong123/Sts2UndoAndRestart)의 층 다시 시작을 하면 점수도 저장 시점으로 돌아가므로, 다시 한 선택은 한 번만 셉니다.

전체 규칙과 채점되지 않는 경우: [docs/SCORING.ko.md](docs/SCORING.ko.md)

## 개발

어드바이저를 읽는 방식과 빌드, 테스트 방법: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)(영어)
