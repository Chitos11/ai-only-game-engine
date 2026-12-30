# Driftloom · 구름 베틀

세 하늘섬을 돌며 빛실을 모아 금빛 문을 열자. 옆 섬에 있는 실패는 실을 감은 작은 도구다. 놓쳐도 문은 열리지만 여섯 개를 다 찾으려면 두 번씩 곁길로 뛰어야 한다. [기획서](BRIEF.md)와 [제작 기록](FRICTION.md)도 함께 볼 수 있다.

## Build and play · 실행

Install the .NET 10 SDK and Python 3.10 or later. Use a new output directory outside the repository. On Windows use `python` for `python3`. On Linux the window and offscreen renderer require SDL GPU support and a display. Run these commands from the repository root.

```sh
python3 -B tests/Driftloom/assemble.py ../loom-out
cd ../loom-out/Driftloom
dotnet bin/Release/net10.0/Driftloom.dll play
```

생성 도구로 skyway를 만들고, 같은 버전의 starter에서 평면 길찾기에 필요한 Engine.TwoD.dll을 추가한다. 이 폴더의 파일을 덮어쓰고 독립 프로젝트를 빌드한다. 결과물은 엔진 소스에 대한 프로젝트 참조가 없다. 처음부터 한국어로 실행하려면 `play --language ko`를 사용한다.

## Controls · 조작

| Action | 키보드와 마우스 | 게임패드 |
|---|---|---|
| 시작 및 확인 / Start, accept | Enter | A |
| 걷기 / Move | WASD | 왼쪽 스틱 또는 방향 패드 |
| 점프 / Jump higher by holding | Space | A |
| 카메라 / Orbit, tilt | Q, E 또는 좌우 화살표, 상하 화살표 | 오른쪽 스틱 |
| 거리 / Zoom | Z, X | LB, RB |
| 고르기 / Select | Tab으로 순환하거나 마우스로 클릭 | Y |
| 북 당기기 / Pull | F | X |
| 지도 / Hold for map | M | 오른쪽 스틱 누르기 |
| 일시 정지 / Pause | P | Start |
| 메뉴 이동, 조절 / Choose, change | 상하, 좌우 화살표 또는 WASD | 방향 패드 |
| 돌아가기 / Back from menu | Backspace | B |
| 결과에서 처음부터 / New game from results | R | 왼쪽 스틱 누르기 (L3) |
| 종료 / Quit | Esc | Back |

Find two diamonds per island, then walk through the arch. Hold jump near the lip of the first gap. At the second gap, select a pointed shuttle under a gold marker, pull it and wait for it to stop. The ferry leaves after a short wait. Stand beside its crate. Spikes flash before rising. Use walls and crates to break sight with the watcher. Hold the map button to see the whole island from the starting platform on the left to the gate on the right.

점프는 길게 누를수록 높아진다. 금빛 표식이 있는 북을 고르면 양쪽에 청록색 집게가 생긴다. 북이 멈출 때까지 기다렸다 건넌다. 청람항부터는 발판이 돌아올 때까지 부두에서 기다린 뒤 상자 옆에 올라탄다. 가시판은 솟기 전 노랗게 빛난다. 한눈에게 들키면 벽이나 상자 뒤에 숨는다. 일시 정지 메뉴에서 계속하기, 지역 다시 시작, 음량, 카메라 회전 속도, 상하 반전, 언어를 고른다.

## Saves · 저장

`LocalApplicationData/Driftloom/save.json`에 **지역 입구**와 설정을 보관한다. `DRIFTLOOM_HOME`으로 다른 저장 폴더를 선택할 수 있다. 새로 실행하고 시작을 선택하면 저장한 지역으로 돌아간다. 이전 지역의 실패 수집량과 누적 추락·잡힘 횟수가 유지된다. 마지막 문을 통과하면 다음 시작은 첫 지역이다. 언어 전환은 실행 시 고른 언어를 기준으로 저장한다.

From the results screen, R or L3 returns to the title, resets the recording and keeps your settings. Press Enter or A to begin on the first island.

The first live input carries the prior progress into the recording. Playback never opens your slot. A corrupt or incompatible save is moved intact to a uniquely named `.bak` before starting over. An unavailable save or failed backup disables writes for the session. Fix access and restart before relying on progress.

## Editing · 편집

생성한 프로젝트에서 다음 명령으로 시작한다. 시작 지역은 `dawn`, `port`, `dusk` 중 고른다.

```sh
dotnet bin/Release/net10.0/Driftloom.dll validate --data data
dotnet bin/Release/net10.0/Driftloom.dll play --data data --start-scene dawn --watch true
```

Edit the active JSON in `data`. The list is `list.json`. In `dawn.json`, try changing the X coordinate of the screen wall from −5 to −3 and `resources["loom.island"].speed` from 4.8 to 6. The watcher replays the current inputs. A rail begins at its collider center. Edit its `from` and `to` endpoints and travel time together. A boat's `rider` names a crate on its deck. Set jump and gravity in the island resource. Validate before publishing. Window drives and live watching are separate engine modes.

`islands.py` rebuilds the five scene files and list. Back up hand edits first. `View.cs` generates the meshes, poses and effects at draw time. `chimes.py` rebuilds the original WAVs and manifest with the Python standard library. Rebuild the game after editing bindings, UI, localization or compiled code.

## Checks · 검증

생성한 프로젝트에서 실행한다. `basic`은 필수만, `all`은 전체 수집, `recover`는 추락과 잡힘 후 복귀하는 경로다.

```sh
dotnet bin/Release/net10.0/Driftloom.dll verify --replay data/basic.json --checks data/basic.checks.json
dotnet bin/Release/net10.0/Driftloom.dll verify --replay data/all.json --checks data/all.checks.json
dotnet bin/Release/net10.0/Driftloom.dll verify --replay data/recover.json --checks data/recover.checks.json
dotnet bin/Release/net10.0/Driftloom.dll ui --language all --overflow true --size 720x1280 --replay data/menu.json --ticks 2
dotnet bin/Release/net10.0/Driftloom.dll render --start-scene port --replay data/map.json --ticks 1 --out port.png
dotnet bin/Release/net10.0/Driftloom.dll perf --from 1400 --ticks 1580 --replay data/basic.json
```

Run `python3 -B tests/Driftloom/ci.py artifacts/driftloom/ticks.txt` from the repository root on a desktop for a fresh build, isolated saves, SDL drives, per-tick traces and probe tests. Run `python3 -B tests/Driftloom/performance.py ../loom-out/Driftloom` for a temporary 10× population and the measured query split. To reproduce all 100 random seeds, copy the files in `tests/Driftloom` to an empty directory outside the repository and run `dotnet run --project PROBE_DIRECTORY -c Release -p:Port=ABSOLUTE_PROJECT_DIRECTORY -- ABSOLUTE_PROJECT_DIRECTORY/data random 100` with the two directory names substituted. The probe reads only the generated libraries, game DLL and data. The same command with `route basic all recover` writes new tapes into the current directory. Choose an empty working directory to protect existing tapes.
