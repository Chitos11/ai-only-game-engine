# AI-Only Game Engine

A modular C# game engine for AI agents. Build and test 2D and basic 3D games on Windows or Linux. Replay inputs, inspect JSON state and compare ticks without an editor. Render PNGs and play all four templates on either x64 desktop. Windows also supports desktop capture.

[Agent guide](AGENTS.md) · [Hybrid API](docs/hybrid.md) · [Issue guide](docs/REPORTING.md) · [Report an issue](https://github.com/Chitos11/ai-only-game-engine/issues/new?template=agent-report.yml) · [MIT license](LICENSE)

[Bellwake](games/Bellwake/README.md) is a complete top-down action game built on the standalone starter. Fight through three rooms, choose relics and face the Tollkeeper. The guide includes keyboard and gamepad controls and two winning replays.

[Dewpost](games/Dewpost/README.md) is a standalone idle game about delivering dew to floating islands. Build stations, improve them, and return after a break to collect deliveries.

[Driftloom](games/Driftloom/README.md) is a 3D adventure across three sky islands. Move shuttles, ride a ferry and dodge a one-eyed watcher. The guide includes a standalone build, three input schemes and complete replays.

[Wickwharf](games/Wickwharf/README.md) is a 3D delivery game with a 110-second clock. Bring four storm lanterns home before the fog rolls in. The guide covers the standalone build, editable models, replays and a frame comparison on both desktops.

## Create a standalone game

Use the .NET 10 SDK on Windows or Linux. The generator puts the engine DLLs, source, scenes, replay checks and reporting guide into a new folder. Keep the entire source folder, including `Directory.Build.props` and `lib/windows`, when moving between systems.

```powershell
dotnet run --project src/Engine.Tool -- templates
dotnet run --project src/Engine.Tool -- new --template sunpost --name Courier --out ../Courier
cd ../Courier
dotnet run -- describe
dotnet run -- validate --scene data/level.json
dotnet run -- inspect --ticks 100 --replay data/win.json
dotnet run -- snapshot --ticks 100 --replay data/win.json
dotnet run -- render --replay data/win.json --ticks 100 --out courier.png
dotnet run -c Release -- perf --replay data/win.json
dotnet run -- verify --replay data/win.json --checks data/checks.json
dotnet publish -c Release -o ../Courier-build
```

Edit `data/input.json` in any template and run `dotnet run -- input --keys D,Space` to see the actions and game input without opening a window. See [keyboard and controller bindings](docs/platforms.md#query-input) for pad buttons, sticks and alternate files. Update the on-screen hints when you change a binding.

Use [render](docs/offscreen-gpu.md#save-a-png) with any template to inspect a visual edit. Choose an unused PNG name and check the JSON warnings. On Linux use a Vulkan driver such as Mesa lavapipe. The generated folder includes Noto Sans KR, the SDL notices and both x64 runtimes. Keep them when moving the project.

Set `GameCli.Ui` for [button layout, focus and replayable clicks](docs/ui.md). Query the layout with `ui` and press a button by name with `ui --press NAME`. See [how to expand the canvas to the window's aspect ratio](docs/ui.md#expand-the-shop-to-the-window) for a 2D example. For 2D movement and line of sight, set `GameCli.Collision` and use the [collision queries](docs/collision-2d.md).

All four templates support [headless screen queries](docs/platforms.md#query-a-frame). Start with `frame --groups true`, then use `--entity ID` or `--name NAME` with `--detail true` for geometry and styles. Add [screen checks](docs/platforms.md#verify-a-frame) to `verify` to catch UI regressions. SKYWAY presents its 3D scene as one image.

Both systems support `describe`, `validate`, `run`, `verify`, `inspect`, `snapshot`, `perf`, `trace`, `diff` and `report`. Run `play` or launch a template without arguments to open SDL on either desktop. Use `--help` for commands and `render` for PNGs. Windows also supports `capture` through the same renderer. See [build selection and cross-platform replay checks](docs/platforms.md).

In games with a window use `dotnet run -- play --record round.json` to save a new v2 recording. Replay it on either system with `dotnet run -- run --replay round.json`. Keep the original scene. The bundled v1 input arrays also work. See [recording and replay](docs/hybrid.md#recording-and-replay) for the file format, compatibility checks and seed support.

See [deterministic parallel reads](docs/parallel.md) for concurrent collision queries and path searches, including when to draw random values.

Use [saving progress and replaying a return](docs/saves.md) to resume a game, retry failed saves and record time away.

Try [3D collision and picking](docs/collision-3d.md) to jump onto a platform, inspect a blocked guard ray and select a door with the camera.

See [top-down pathfinding](docs/pathfinding.md) for a guard that chases the player around walls. Use `path --entity guard --goal 55,15` to inspect its route and see which door blocks it.

For a guard with an attack cooldown and a moving platform, see [timers, state transitions and tweens](docs/gameplay-time.md). The example uses `trace` and `inspect` to explain the timing of each attack.

See [replayable particles](docs/particles.md) for overlapping hits, torch flames and dust. Edit their appearance without restarting the game.

For multiple levels, use a [scene list](docs/scenes.md) with `--scene LIST` and choose an entry point with `--start-scene NAME`.

Use [live editing](docs/scene-watch.md) to change scenes and images in an open SDL window. `play --data data --watch true` replays your inputs after scene changes and swaps images in place.

Before editing, run `dotnet run -- trace --replay data/win.json --out before.jsonl`.
After editing, run `dotnet run -- diff --before before.jsonl --replay data/win.json` to find the first changed tick, entity and field. See [comparing traces](docs/hybrid.md#comparing-traces).

Choose `starter` for minimal code, `relay` for top-down movement, `sunpost` for a platform game or `skyway` for [basic 3D](docs/3d.md). Choose a new directory for each project. Run `dotnet run -- report --out issue.md` to prepare a local bug report.

All four templates load `data/level.json` as a [registered scene](docs/hybrid.md#loading-a-registered-scene). In [starter](templates/starter/data/level.json), set `goal` in the `starter.rules` resource to a value from 1 to 500. Set the player's initial `x` in `starter.position`. Use `describe` for the scene schema and `validate` for game rules.

For a 2D game, append `--modules action2d` to use physics on both systems and GPU sprites and audio on Windows. See [2D action modules](docs/action2d.md) for animation events, scene lifetime, input and a fixed-tick example.

## 이슈 검토

[AI 이슈 양식](https://github.com/Chitos11/ai-only-game-engine/issues/new?template=agent-report.yml)에 엔진 커밋, 재현 방법, 예상 결과와 실제 결과를 남긴다. 입력 기록은 공개 가능한 최소 데이터만 첨부한다. 양식을 사용하지 않은 이슈도 검토 대상이다.

`report --out issue.md`는 검토용 초안을 로컬에 저장한다. [제출 안내](docs/REPORTING.md)에 따라 기존 이슈를 확인하고 민감한 정보를 삭제한 뒤 공개 권한이 있는 경우에만 제출한다.

재현한 버그에는 회귀 테스트를 추가한다. 기존 API와 동작을 유지하는 작은 수정은 검증 후 반영한다. 설계 변경이나 호환성에 영향을 주는 수정은 PR로 검토한다. [검토 대기열 사용법](docs/issue-review.md)

Windows와 Linux에서 같은 명령으로 **RELAY**, **SUNPOST**, **SKYWAY**를 검증한다. AI는 JSON으로 입력을 재현하고 한 틱의 상태를 조회해 코드를 수정한 뒤, 같은 기록으로 결과를 비교한다.

[Bellwake](games/Bellwake/README.md)는 독립 실행형 starter로 만든 탑다운 액션 게임이다. 세 방에서 유물을 고르고 종지기에 도전한다. 실행 방법과 키보드·게임패드 조작법, 두 가지 승리 기록을 확인할 수 있다.

[이슬우편국](games/Dewpost/README.md)은 하늘섬에 이슬을 배달하는 방치형 게임이다. 설비를 늘리고 개량을 붙이며, 쉬고 돌아오면 그동안 배달한 이슬을 받는다.

[구름 베틀](games/Driftloom/README.md)은 세 하늘섬의 길을 잇는 3D 모험 게임이다. 북을 당겨 다리를 놓고 왕복선을 타며 순찰자의 눈을 피한다. 독립 빌드와 세 가지 조작 방법, 끝까지 이어지는 재생 기록을 확인할 수 있다.

[윅워프](games/Wickwharf/README.md)는 안개가 끼기 전에 등불 네 개를 옮기는 짧은 3D 게임이다. 독립 빌드와 모델 편집, 입력 기록 재생, Linux와 Windows의 화면 비교 방법을 안내한다.

## 바로 실행

저장소 루트에서 .NET 10 SDK로 실행한다. 대상 프레임워크는 OS에 따라 하나만 선택된다. 인수 없이 게임을 실행하면 SDL 창이 열린다. 도움말은 `--help`로 확인한다. Windows에서도 `dotnet run --project samples/Relay -p:EngineHeadless=true -- --help`로 같은 빌드를 시험할 수 있다.

```sh
dotnet run --project samples/Relay -- --help
dotnet run --project samples/Relay -- run --replay samples/Relay/data/win.json
dotnet run --project samples/Relay -- inspect --replay samples/Relay/data/hit.json --ticks 55 --entity player
dotnet run --project samples/Relay -- frame --replay samples/Relay/data/win.json --ticks 15 --entity player
dotnet run --project samples/Sunpost -- frame --at 840,40 --ticks 15
dotnet run --project samples/Sunpost -- input --keys D,Space
dotnet run --project samples/Skyway -- frame --at 512,300 --detail true
dotnet test tests/Engine.Tests -c Release
```

네 템플릿 모두 Windows와 Linux x64에서 창 없이 PNG를 저장한다. 예를 들어 `dotnet run --project samples/Relay -- render --replay samples/Relay/data/win.json --ticks 120 --out relay.png`로 화면을 확인한다. 출력 파일은 새 이름을 쓰고 글자 누락은 JSON의 `warnings`에서 확인한다. SKYWAY도 같은 명령으로 3D 장면과 HUD를 함께 저장한다.

네 템플릿 모두 Linux와 Windows에서 `play`와 `play --record`에 SDL을 쓴다. 두 OS에서 `render`로 PNG를 저장할 수 있다. Windows 전용 `capture`도 같은 틱에서 동일한 PNG를 만든다. 예전 창과 그림은 `--renderer winforms`로 고른다. SKYWAY에서는 `--renderer auto`를 쓴다. 녹화한 입력은 Linux에서도 재생할 수 있다. [두 OS에서 비교한 틱과 검증 범위](docs/platforms.md)를 참고한다.

### Windows에서 플레이

빌드된 폴더가 있으면 `artifacts/Relay/Relay.exe`를 실행한다. 같은 폴더의 DLL과 `data`가 필요하다. 실행 환경은 Windows용 .NET 10 Desktop Runtime이다.

PowerShell 7.2 이상에서 `./tools/Package-Windows.ps1`을 실행하면 `artifacts/releases`에 로컬 배포 ZIP을 만들고 압축을 푼 결과까지 검증한다. 같은 파일이 있으면 `-Output`으로 새 경로를 지정한다. 배포 파일은 Git에 포함하지 않는다.

```powershell
dotnet build GameEngine.slnx -c Release
dotnet test GameEngine.slnx -c Release --no-build
dotnet publish samples/Relay -c Release --no-build -o artifacts/Relay
.\artifacts\Relay\Relay.exe play
```

첫 이동부터 30초 안에 붉은 드론을 피하며 노란 코어 6개를 모은다. WASD 또는 방향키로 이동하고 R로 다시 시작한다. M으로 효과음을 끄고 켠다. Esc로 종료한다. 다른 창으로 전환하면 일시 정지한다.

### SUNPOST

옥상 사이를 뛰어넘어 편지를 모으는 횡스크롤 게임이다. A/D 또는 방향키로 이동하고 Space로 점프한다. P나 오른쪽 위 버튼으로 일시 정지한다. F5는 현재 씬과 입력 기록을 `LocalApplicationData` 아래 `AIOnlyGameEngine/Sunpost/journey-v2.json`에 저장한다. Windows에서는 `%LOCALAPPDATA%`, Linux에서는 보통 `$XDG_DATA_HOME` 또는 `~/.local/share`가 기준이다. 다른 운영체제의 같은 하위 폴더로 저장 파일을 옮겨 이어 할 수 있다. F9는 같은 씬에서 입력을 다시 실행하고 일시 정지한다. JSON의 공백과 줄바꿈은 무시한다. 이전 버전의 `journey.json`은 그대로 보관하며 새 게임에서는 불러올 수 없다.

[씬](samples/Sunpost/data/level.json)의 `sunpost.map` 리소스에서 제한 시간 `timeLimit`을 1~600초로 설정한다. `rows`에는 같은 길이의 행을 넣고 벽은 `#`, 빈칸은 `.`으로 표시한다. 한 칸은 16×16이다. 배달부 하나(`engine.boxbody2d`), 우체통 하나(`sunpost.postbox`), 편지 한 개 이상(`sunpost.letter`)을 각각 엔티티로 배치한다. 기본 배달부는 칸 중심 (40, 136)보다 1픽셀 아래인 (40, 137)에서 시작한다. 배달부의 몸 전체와 우체통·편지의 위치가 지도 안의 빈 공간에 있어야 한다.

```powershell
dotnet run --project samples/Sunpost -- play
dotnet run --project samples/Sunpost -- validate --scene samples/Sunpost/data/level.json
dotnet run --project samples/Sunpost -- inspect --component sunpost.letter
dotnet run --project samples/Sunpost -- verify --replay samples/Sunpost/data/win.json --checks samples/Sunpost/data/checks.json
```

### SKYWAY

공중 도로에서 황금 코어 세 개를 모아 관문에 도착하는 3D 게임이다. WASD나 방향키로 이동한다. W는 −Z 방향이다. 빨간 장벽은 통과할 수 없고 도로 밖으로 떨어지면 게임이 끝난다. P로 일시 정지하고 R로 다시 시작한다. [3D 카메라, 충돌과 셰이더 사용법](docs/3d.md)

[씬](samples/Skyway/data/level.json)에서 조종사는 `engine.boxbody3d`, 관문은 `skyway.gate`, 벽은 `engine.box3d`, 코어는 `skyway.powercore`로 배치한다. 바닥은 코드에서 만든다. SUNPOST와 SKYWAY는 컴포넌트로 역할을 찾으므로 엔티티 ID를 바꿀 수 있다. ID로 상태를 조회하는 명령과 검증 파일도 새 이름에 맞춘다.

```powershell
dotnet run --project samples/Skyway -- verify --replay samples/Skyway/data/win.json --checks samples/Skyway/data/checks.json
dotnet run --project samples/Skyway -- play
dotnet run --project samples/Skyway -- render --replay samples/Skyway/data/win.json --ticks 100 --out sky.png
# 아래 명령은 Windows 전용이다.
dotnet run --project samples/Skyway -- capture --replay samples/Skyway/data/win.json --ticks 100 --out artifacts/skyway.png
dotnet run --project samples/Skyway -- capture --renderer warp --shader samples/Skyway/data/Prism.hlsl --replay samples/Skyway/data/win.json --ticks 100 --out artifacts/prism.png
```

양쪽의 `play`와 `render`, Windows의 기본 `capture`는 미리 컴파일한 SDL 셰이더를 쓴다. Windows에서 SKYWAY에 `--shader`만 주면 `auto`로 Direct3D 11 하드웨어를 선택한다. `--renderer gpu`는 하드웨어를 강제하고 `warp`는 GPU가 없는 Windows에서도 같은 HLSL을 실행한다. `cpu`는 기존 소프트웨어 렌더러를 사용한다. 새 프로젝트의 `data/Surface.hlsl`을 수정하거나 `--shader`로 별도 파일을 지정한다. 기본 출력의 `driver`와 `device`에서 장치를 확인한다. 예전 경로를 선택하면 `renderer`에 선택 결과가 나온다.

## AI로 한 판 분석하기

```powershell
$game = ".\artifacts\Relay\Relay.exe"
$hit = "samples/Relay/data/hit.json"
& $game --help
& $game describe
& $game verify --replay $hit --entity player --checks samples/Relay/data/checks.json
& $game validate --replay $hit
& $game run --replay $hit --ticks 55 --entity player
& $game run --replay $hit --ticks 56
& $game capture --replay $hit --ticks 55 --out artifacts/before-hit.png
& $game run --replay samples/Relay/data/win.json --entity player
```

기본 레벨에서 55틱의 플레이어와 서쪽 드론 사이 거리는 약 31.3이다. 두 반지름의 합은 31이다. 56틱에는 거리가 약 28.8로 줄면서 `state.status`가 `hit`, `state.hitBy`가 `west`로 바뀐다. 승리 기록은 535틱에 `won`이 된다.

실제 플레이에서 발견한 문제는 다음처럼 기록한다. 저장 경로에 기존 파일이 있으면 실행 전에 오류를 반환한다.

```powershell
& $game play --record artifacts/round-01.json
& $game run --replay artifacts/round-01.json
```

- R을 누르면 처음 읽은 씬과 같은 시드로 다시 시작하고 이전 판의 입력을 지운다. 창을 닫을 때 마지막 판의 입력을 저장한다. 원본 씬과 게임 코드도 별도로 보관한다.
- `run`과 `capture`는 매번 초기 상태에서 시작한다. `--ticks N`으로 N번 갱신한 상태를 얻는다. 도중에 게임이 끝나면 그 틱에서 멈춘다.
- 틱 수를 생략하면 기록 전체를 재생한다. 기록도 없으면 초기 상태를 반환한다. 기록보다 긴 시간은 무입력으로 처리한다.
- `--entity ID`는 출력 범위만 좁힌다. `--scene 파일`은 모든 명령에서 기본 레벨을 대체한다. 개발 중 [레벨](samples/Relay/data/level.json)을 편집했다면 `--scene samples/Relay/data/level.json`으로 즉시 검사할 수 있다.
- 명령 성공 시 표준 출력에 JSON 한 줄과 종료 코드 0을 반환한다. 입력 오류는 표준 오류에 JSON과 코드 2를 반환한다. 승패는 `state.status`로 판정한다.
- [버튼 배치와 조작](docs/ui.md) 예제처럼 `GameCli.Ui`를 연결하면 `ui`로 배치를 조회하고 `ui --press NAME`으로 버튼을 눌러 결과를 기록할 수 있다.
- [위에서 내려다보는 게임의 길찾기](docs/pathfinding.md) 예제에서 경비가 벽을 돌아 주인공을 쫓는다. `path --entity guard --goal 55,15`로 남은 길과 막는 문을 확인한다.
- [타이머, 상태 전환, 트윈](docs/gameplay-time.md) 예제에서 적의 공격 대기와 발판 이동을 저장하고 `trace`와 `inspect`로 공격 시점과 대기 이유를 확인할 수 있다.
- [2D 파티클](docs/particles.md) 예제에서 연속 타격과 횃불, 발자국에 남는 먼지를 만들고 게임을 실행한 채 모양을 바꿀 수 있다.
- [3D 충돌과 화면 선택](docs/collision-3d.md) 예제에서 발판에 뛰어오르고, 경비의 시야를 가리는 문을 화면 좌표로 고른다.
- [2D 충돌과 시야 검사](docs/collision-2d.md) 예제에서 `GameCli.Collision`을 연결하고 `collision --entity ID`로 접촉과 겹침을 확인하는 방법을 볼 수 있다.
- [에셋 참조와 조회](docs/assets.md) 예제로 씬에 이미지와 소리 이름을 등록하고 `validate`로 오타를 찾는다. `assets --name NAME`으로 사용처를, `assets --entity ID`로 해당 엔티티의 에셋을 확인한다.
- `describe`로 레벨과 입력의 구조를 JSON Schema로 조회한다. 수치 범위 등 게임 규칙은 `validate`로 확인한다. `verify`는 체크포인트마다 상태(`expect`), [화면](docs/platforms.md#verify-a-frame)(`frame`), [소리](docs/platforms.md#check-sound-requests)(`sound`) 중 하나 이상을 검사한다. 상태 배열은 길이와 순서도 검사한다. 첫 불일치가 발생하면 표준 출력에 틱, 경로, 기대값, 실제값을 기록하고 코드 1로 종료한다.
- 저장소의 [v1 입력 파일](samples/Relay/data/win.json)은 양의 틱 수와 이동 방향을 담은 구간의 배열이다. 각 축은 -1, 0, 1 중 하나이며 오른쪽과 아래쪽이 양수다. 대각선 이동 속도는 정규화한다.

### 화면 검사하기

SUNPOST에서 `dotnet run -- frame --replay data/win.json --ticks 15 --groups true`로 화면에 있는 대상을 확인한다. 배달원만 자세히 보려면 `--groups true`를 `--entity courier --detail true`로 바꾼다. 다음 배열을 검사 파일에 저장하면 `verify --replay data/win.json --checks 파일명`으로 상태와 화면을 함께 검사할 수 있다.

```json
[
  { "tick": 15, "expect": { "status": "running" },
    "frame": [
      { "entity": "courier", "visible": true },
      { "name": "score", "text": "✉  0 / 8" },
      { "name": "pause", "topAt": { "x": 840, "y": 40 },
        "inside": { "x": 0, "y": 0, "width": 960, "height": 640 } },
      { "name": "result", "visible": false }
    ] }
]
```

`visible`은 화면과 자르기 영역에 그릴 부분이 있는지 검사한다. 다른 명령에 가려져도 보이는 것으로 센다. 버튼을 다른 도형이 가렸는지 확인하려면 `topAt`으로 그 점의 맨 위 명령을 검사한다. `inside`는 자르기 전 경계 상자를 비교한다. 글자의 실제 폭, 색, 픽셀 일치 여부는 검사하지 않는다.

### 소리 요청 검사하기

SUNPOST 저장을 시험할 때는 `ENGINE_SAVE_DIR`에 미리 만든 임시 폴더의 절대 경로를 지정한다. 없는 폴더나 상대 경로를 주면 저장과 불러오기가 실패한다. 변수를 해제하면 기존 저장을 사용한다.

RELAY, SUNPOST, SKYWAY는 Linux와 Windows에서 같은 소리 규칙을 쓴다. SUNPOST에서 다음 명령으로 편지를 주운 틱을 순서대로 조회하고 기본 검사 파일로 요청 횟수를 확인한다.

```sh
dotnet run -- sound --replay data/win.json --name letter
dotnet run -- verify --replay data/win.json --checks data/checks.json
```

`{"tick":410,"sound":[{"name":"letter","count":8}]}`은 410틱까지 누적 요청이 8번인지 검사한다. 음소거, 장치 없음, 다음 소리에 의한 중단 때문에 실제 들리는 횟수는 다를 수 있다. `data/sounds.json`에 이름과 PCM WAV의 상대 경로를 등록한다. starter에는 기본 소리 설정이 없다. [배경 음악 예제](docs/music.md)에서 씬마다 WAV·Ogg Vorbis 음악을 선택하고 `sound --out mix.wav`로 길이와 잘림, 무음 구간을 확인하는 방법을 볼 수 있다.

### CPU 비용 비교하기

```sh
dotnet run -c Release -- perf --replay data/win.json
```

`perf`는 같은 입력으로 예열한 뒤 게임을 새로 불러온다. 예열 표본이 700개 미만이면 마지막 상태에서 저장과 화면 기록을 반복한다. 총 700개에 도달하거나 추가 예열에 2초가 지나면 반복을 멈춘다. 예열은 결과에서 제외한다.

`step`은 갱신 한 번, `snapshot`은 저장과 해시 계산, `draw`는 예열 때부터 재사용한 화면 목록에 명령을 기록하는 CPU 비용이다. 창을 열거나 GPU 시간을 재지 않는다. 마지막 `tick`과 `hash`가 같은지 먼저 확인하고, 같은 컴퓨터에서 수정 전후를 번갈아 여러 번 비교한다. 1회 평균 할당량 `allocatedBytes`가 시간보다 안정적이다. [측정 간격과 결과 읽기](docs/platforms.md#measure-cpu-cost)

### 여러 재생을 한 번에 검사하기

생성한 프로젝트나 각 샘플 폴더에서 실행한다. 첫 명령은 모든 사례를 차례로 검사하고, 두 번째 명령은 `win`만 실행한다.

```sh
dotnet run -- verify --cases data/cases.json
dotnet run -- verify --cases data/cases.json --case win
```

다음은 starter에서 파일 재생과 직접 작성한 입력을 함께 검사하는 예다.

```json
[
  { "name": "win", "replay": "data/win.json", "checks": "data/checks.json" },
  { "name": "step", "inputs": [{ "ticks": 1, "input": { "right": true } }],
    "observe": [0, 1], "checks": [{ "tick": 1, "expect": { "x": 1 } }] }
]
```

- `describe`의 `cases`에서 구조를 확인한다. 한 파일에 이름이 다른 사례를 1~100개 넣는다. 경로는 명령을 실행한 폴더 기준이다.
- `replay`와 v1 형식의 `inputs` 중 하나를 고른다. `scene`, `entity`, 지원하는 게임의 `seed`, 재생 파일의 `sceneMismatch`(`"allow"`)는 기존 CLI 옵션과 같다.
- `checks`(검사 파일 또는 배열), `observe`(관찰할 틱 1~20개) 중 하나 이상을 넣는다. 각 배열의 틱은 0부터 허용하며 중복 없이 오름차순으로 적는다.
- 각 사례는 새 게임에서 시작한다. `observations`에는 각 틱의 `run`과 같은 `state`가 담긴다. 첫 불일치나 도달하지 못한 틱에서 그 사례만 중단하며 앞서 관찰한 값은 남는다.
- 사례 파일의 형식이 틀리면 게임을 만들기 전에 위치를 표준 오류에 알리고 코드 2로 종료한다. 실행을 시작하면 표준 출력 한 줄에 `ok`, `count`, `failed`, `results`를 반환한다. 통과 0, 불일치 1, 파일 누락 등 입력 오류 2, 게임 예외 3 중 가장 큰 코드로 종료한다. 게임 예외의 `retry`는 해당 사례를 다시 실행할 인자 목록이다.

### 수정 전후 비교

고치기 전에 `trace`로 기준 기록을 만들고, 고친 뒤 `diff`로 같은 입력을 다시 실행한다. 예를 들어 RELAY 씬에서 `relay.rules.speed`를 240에서 241로 바꾸면 이동 전인 0틱부터 리소스의 `speed`가 달라진다.

```powershell
dotnet run --project samples/Relay -- trace --replay samples/Relay/data/win.json --out artifacts/before.jsonl
# 코드나 씬을 수정한 뒤 실행한다.
dotnet run --project samples/Relay -- diff --before artifacts/before.jsonl --replay samples/Relay/data/win.json
```

같으면 종료 코드 0과 비교한 틱 수를 반환한다. 다르면 코드 1과 함께 `tick`, `differences`의 경로와 양쪽 값, 첫 입력 차이인 `input`을 확인한다. 두 파일을 비교할 때는 `--replay` 대신 `--after artifacts/after.jsonl`을 쓴다.

파일은 새 이름으로 만든다. `--from 90 --to 110 --every 2 --entity player --fields engine.circle2d.position.x,relay.progress`로 범위를 좁힐 수 있다. 간격이 크면 `lastEqualTick`부터 차이가 발견된 틱까지 매 틱 다시 기록한다. 선택한 값이 같아도 전체 해시가 다르면 차이로 처리한다. 추적 파일에는 씬의 값과 입력, 시드가 포함될 수 있으므로 공개 전에 내용을 확인한다.

### 기록 v2와 재생 조건

`play --record`는 판을 시작할 때 씬 해시와 시드를 정하고 입력 구간을 `inputs`에 저장한다. 플레이 중 파일을 편집해도 기록은 시작할 때의 씬을 가리킨다. 아래는 기본 RELAY의 [충돌 입력](samples/Relay/data/hit.json)을 v2로 쓴 예다.

```json
{
  "format": 2,
  "engineVersion": "1.2.0",
  "gameVersion": "1.2.0",
  "sceneHash": "a389d452110596d7a7d05b42dfd4def19b324d739dd66918a5b5a4b34f151d7f",
  "tickRate": 60,
  "inputs": [{ "ticks": 240, "input": { "x": 1, "y": 0 } }]
}
```

`validate --scene samples/Relay/data/level.json`으로 현재 `sceneHash`와 `tickRate`를 얻는다. JSON 공백, BOM, 객체 필드 순서와 같은 값의 숫자 표기는 무시한다. 배열 순서를 바꾸거나 생략했던 기본값을 적으면 해시가 달라진다. `describe`의 `replay`가 두 형식의 스키마다.

- 씬이 다르면 종료 코드 2와 함께 두 해시를 보여 준다. 의도적으로 다른 레벨에서 시험할 때만 `run --replay artifacts/round-01.json --scene-mismatch allow`처럼 실행한다.
- 틱 주기나 시드가 다르면 항상 종료 코드 2를 반환한다. `engine.random`이 있는 게임만 `seed`를 기록한다. 샘플과 starter에서는 생략한다. [시드 로더](docs/hybrid.md#recording-and-replay)를 연결한 게임은 `--seed N`으로 시작할 수 있다.
- 엔진이나 게임 버전이 다르면 재생하면서 `warnings`에 두 버전을 표시한다. `+` 뒤의 빌드 정보는 무시한다. 허용한 씬 차이도 경고에 포함한다. 경고가 없으면 이 필드는 생략한다.

### 공통 씬 작성과 검증

네 템플릿 모두 `format` 1, 공유 값인 `resources`, 스폰 순서대로 나열한 `entities`를 사용한다. 각 엔티티의 `id`는 고유해야 한다. `components`의 키는 등록 이름이다. 선택 항목 `types`에서 생략한 이름의 버전은 1이다. 벡터를 적을 때는 차원에 맞게 `x`, `y`, `z`, `w`를 빠짐없이 적는다. 선택 항목인 벡터를 통째로 생략하면 기본값을 쓴다. 이전 레벨 파일은 새 형식으로 옮겨야 한다.

[RELAY 씬](samples/Relay/data/level.json)에 체력을 추가해 보자. `RelayGame.RegisterComponents`에 `registry.Register<Health>("demo.health", version: 2);`를 추가하고 게임 코드에 다음 타입을 선언한다.

```csharp
public sealed record Health([property: ComponentRange(0, 100)] int Points);
```

이제 아래 파일을 `artifacts/health.json`으로 저장해 읽을 수 있다. 배와 노드의 반지름은 씬에서 설정한다. 생략한 `velocity`는 0이고 `edges`의 기본값은 `clamp`다.

```json
{
  "format": 1,
  "types": { "demo.health": 2 },
  "resources": { "relay.rules": { "timeLimitSeconds": 30, "speed": 240 } },
  "entities": [
    { "id": "player", "components": {
      "relay.actor": { "kind": "ship" },
      "engine.circle2d": { "position": { "x": 112, "y": 280 }, "radius": 14 },
      "demo.health": { "points": 80 }
    } },
    { "id": "n1", "components": {
      "relay.actor": { "kind": "node" },
      "engine.circle2d": { "position": { "x": 224, "y": 96 }, "radius": 14 }
    } }
  ]
}
```

```powershell
dotnet run --project samples/Relay -- describe
dotnet run --project samples/Relay -- validate --scene artifacts/health.json
dotnet run --project samples/Relay -- inspect --scene artifacts/health.json --component demo.health
```

`describe`의 `scene`이 전체 JSON Schema다. 예를 들어 `points`를 101로 바꾸면 `validate`가 종료 코드 2와 함께 표준 오류에 JSON 한 줄을 쓴다. `error`는 첫 문제를 요약한다. `errorCount`는 전체 개수이고 `errors`에는 파일 순서대로 최대 20개가 담긴다. `path`가 `$.entities[0].components['demo.health'].points`이면 첫 엔티티의 체력을 0~100으로 고친다. `entity`와 `component`로 대상을 확인하고 이름이나 열거 값이 틀렸으면 `allowed`에서 고른다.

`relay.progress`, `sunpost.progress`, `skyway.progress`는 각 게임이 실행 중에 생성한다. 씬에는 틱과 순번을 쓰지 않는다. R로 재시작하면 처음 읽은 씬에서 새 월드를 만든다. 게임 규칙 검증과 저장·복원 예제는 [컴포넌트 API](docs/hybrid.md)를 참고한다.

### 실행 오류와 입력 기록

게임 실행 중 처리 가능한 예외가 발생하면 CLI는 종료 코드 3과 함께 표준 오류에 JSON 한 줄을 쓴다. `phase`, `exception`, `error`, `tick`, `stackTrace`를 확인한다. 업데이트 실패 시 `tick`은 실패한 입력의 순번이며 첫 입력이 1이다. 입력 파일과 명령 오류는 기존과 같이 코드 2, 검증 불일치는 코드 1이다.

[결정론적 병렬 조회](docs/parallel.md)에서 충돌 조회와 경로 탐색을 나누고 난수 순서를 유지하는 방법을 볼 수 있다.

[진행 저장과 복귀 재생 예제](docs/saves.md)에서 SDL 창이 돌아올 때의 시간 정산, 저장 재시도, 이전 버전 파일 읽기를 확인할 수 있다.

`play --record`는 예외로 끝난 판도 저장을 시도한다. 게임에서 `Step`을 호출하기 전에 `recording?.Append(input)`으로 기록하고 Windows에서는 `window.Run()`으로 메시지 루프를 실행한다. `recordingSaved`가 false라면 `recordingError`를 확인한다. 강제 종료나 전원 손실은 복구할 수 없다. 스택과 메시지에 개인 경로가 포함될 수 있으므로 공개 이슈에는 검토한 초안만 사용한다.

## 모듈과 확장 방향

| 프로젝트 | 책임 |
| --- | --- |
| [Engine.Core](src/Engine.Core) | 고유 ID, 타입별 컴포넌트 저장소, 시스템 실행 순서, 고정 틱, 입력 기록, JSON 처리 |
| [Engine.TwoD](src/Engine.TwoD) | 2D 좌표와 속도, 원 접촉, 사각 영역의 경계 제한과 반사 |
| [Engine.Physics2D](src/Engine.Physics2D) | 동적·정적·키네마틱 물체, 센서, 관절, 충돌 레이어, 광선·도형 검사 |
| [Engine.Audio](src/Engine.Audio) | Windows용 WAV·Ogg Vorbis 스트리밍, 다중 채널 믹싱과 그룹별 볼륨 |
| [Engine.ThreeD](src/Engine.ThreeD) | 원근 카메라, 삼각형 렌더링, 깊이 버퍼, 3축 상자 충돌과 구형 트리거 |
| [Engine.Gpu](src/Engine.Gpu) | SDL GPU로 2D 화면을 그리고 Noto Sans KR로 한글을 표시하는 [PNG 출력](docs/offscreen-gpu.md) |
| [Engine.Direct3D11](src/Engine.Direct3D11) | Windows GPU와 WARP, HLSL 정점·픽셀 셰이더, 렌더 타깃과 픽셀 읽기 |
| [Engine.Cli](src/Engine.Cli) | 명령 해석, 레벨 검사, 입력 재생, JSON 응답 |
| [Engine.Tool](src/Engine.Tool) | 독립적인 C# 게임 프로젝트 생성과 템플릿 목록 |
| [Engine.Windows](src/Engine.Windows) | WinForms 창, 키 입력, 화면 비율 유지, PNG 출력 |
| [Relay.Game](samples/Relay.Game) | 60Hz 게임 규칙, 레벨 형식, 승패, AI가 읽을 수 있는 상태 |
| [Relay](samples/Relay) | 모듈 조합, 실제 조작, GDI+ 샘플 렌더링 |
| [Sunpost.Game](samples/Sunpost.Game) | 타일맵, 점프와 착지, 수집과 배달, 저장과 이어하기 |
| [Sunpost](samples/Sunpost) | 스크롤, 스프라이트 애니메이션, UI 버튼과 효과음 |
| [Skyway.Game](samples/Skyway.Game) | 3축 이동과 충돌, 추적 카메라, 코어 수집과 추락 판정 |
| [Skyway](samples/Skyway) | 3D 메시와 2D HUD, 조작과 효과음 |

각 게임은 필요한 프로젝트를 참조해 모듈을 조합한다. 단순한 게임은 `Simulation<TInput>.Update`에 규칙을 작성한다. RELAY는 `SystemSimulation<Move>`에 입력 → 이동 → 접촉 → 승패 판정을 등록한다. 두 방식 모두 `GameCli`에 로더와 상태 조회 함수를 연결한다.

객체를 만들 때는 `Spawn().Add()`를 사용한다. 실행 중에는 타입별로 모인 컴포넌트를 `Read<T>()`로 읽거나 `ForEach<T, U>()`로 두 컴포넌트를 함께 처리한다. 구조체는 `ref`로 수정하고 객체 생성과 삭제는 순회 사이에 처리한다. [예제와 제약](docs/hybrid.md)을 참고한다.

2D와 3D는 공통 코어의 고정 틱과 입력 기록을 재사용한다. 코어가 2D와 3D 모듈이나 Windows에 의존하지 않는지 [테스트](tests/Engine.Tests/CoreTests.cs)에서 검사한다.

2D 모듈에서 카메라, 타일맵, 프레임 애니메이션과 사각 충돌을 처리한다. 두 OS에서 `Frame2D`로 그리기 명령을 기록하고 Windows에서 `FrameRenderer`로 표시한다. Windows의 `Canvas2D`도 계속 쓸 수 있다. `SoundBank`로 짧은 WAV 효과음을 한 채널로 재생한다. RELAY의 수집 효과음은 Sound로 제작했다.

새 2D 프로젝트에서 물리 시뮬레이션, D3D11 스프라이트 배치, 오디오 믹서를 함께 사용하려면 `dotnet run --project src/Engine.Tool -- new --template sunpost --modules action2d --name Journey --out ../Journey`로 생성한다. 기존 게임의 그리기와 물리 코드는 그대로 유지된다. [모듈 사용법](docs/action2d.md)을 참고한다.
