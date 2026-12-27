# AI-Only Game Engine for Windows

Extract the entire ZIP. Playing requires .NET 10 Desktop Runtime x64. Creating a project requires the .NET 10 SDK or later.

The packaged executables target Windows. A generated source project also runs headless on Linux. Copy the whole project including `Directory.Build.props` and `lib/windows`. Use `dotnet run -- --help` there. Use `play`, `play --record round.json` and `render --out view.png` on both x64 systems. The default window uses SDL. Windows `capture` produces the same PNG as `render`. Choose `--renderer winforms` for the original RELAY or SUNPOST view, or `--renderer auto` for the original SKYWAY view. To isolate SUNPOST saves, set `ENGINE_SAVE_DIR` to an existing directory's absolute path.

- Open `Games/Relay/Relay.exe`. Move with WASD or the arrow keys, collect the yellow cores and avoid drones.
- Open `Games/Sunpost/Sunpost.exe`. Use A and D to run and Space to jump. Collect every envelope and reach the red mailbox. F5 saves the game, F9 loads it, and P resumes.
- Open `Games/Skyway/Skyway.exe`. Use WASD or the arrow keys to guide the robot around barriers. Collect three gold cores, then enter the gate. P pauses and resumes.
- Use R to restart, M to mute effects, and Esc to close the game.

Create a game from this directory in PowerShell.

```powershell
.\SDK\engine.exe templates
.\SDK\engine.exe new --template starter --name FirstGame --out ..\FirstGame
Set-Location ..\FirstGame
dotnet run -- describe
dotnet run -- validate --scene data/level.json
dotnet run -- inspect --replay data/win.json --ticks 60
dotnet run -- snapshot --replay data/win.json --ticks 60 --out tick-60.json
dotnet run -- verify --replay data/win.json --checks data/checks.json
dotnet run -- play
dotnet publish -c Release -o ..\FirstGame-build
```

All four templates load registered scenes. Open `data/level.json` in the new starter project. The goal accepts 1–500. The player starts at `x` and moves one unit per tick while you hold D or Right.

```json
{
  "format": 1,
  "resources": { "starter.rules": { "goal": 120 } },
  "entities": [
    { "id": "player", "components": { "starter.position": { "x": 0 } } }
  ]
}
```

Use the `scene` schema in `describe` for field names. Supply every coordinate of each vector. After editing, run `validate` to check game rules. Use `inspect` for component values and `snapshot` for a state hash. Pick a new filename for each snapshot. Press R to restart from the initial scene.

Use `--template skyway` to start a 3D game. Read the generated AGENTS.md before editing. Use [REPORTING.md](REPORTING.md) to file a public engine issue with permission.

For 2D projects, add `--modules action2d` to `engine.exe new` for optional physics, GPU sprites and streaming audio. Open ACTION2D.md in the generated project. Keep the associated notices with your build.

From the extracted root, preview the alternate shader by running `.\Games\Skyway\Skyway.exe play --shader .\Games\Skyway\data\Prism.hlsl`. Use `--renderer warp` for HLSL without hardware or `--renderer cpu` without a shader. Ship THIRD-PARTY-NOTICES.txt with 3D builds.

## 한국어

압축을 모두 해제한 뒤 Games에서 각 폴더의 실행 파일을 연다. 플레이에는 .NET 10 데스크톱 런타임 x64가 필요하다. 새 게임 제작에는 .NET 10 이상의 SDK를 사용한다. SDK의 `engine.exe new`로 새 프로젝트를 만들고 생성된 AGENTS.md를 AI에게 전달한다. 이슈 등록 절차는 REPORTING.md에 있다.

2D 프로젝트에는 `starter`, `relay`, `sunpost`를, 3D 프로젝트에는 `skyway`를 선택한다. SKYWAY는 WASD로 장애물을 피하며 황금 코어 3개를 모아 관문까지 가는 게임이다. P로 일시 정지하고 R로 다시 시작한다.

네 템플릿은 위 예시처럼 `data/level.json`에서 공통 씬을 읽는다. `resources`에는 공유 값, `entities`에는 생성할 순서대로 엔티티와 컴포넌트를 넣는다. `starter`의 목표는 1~500이고 시작 위치는 `starter.position`의 `x`다. 씬을 고친 뒤에는 `validate`로 검사한다. 같은 틱의 컴포넌트와 상태 해시를 보려면 위의 `inspect`, `snapshot` 명령을 쓴다. SUNPOST는 새 저장 파일에 씬과 입력을 기록한다. 이전 버전의 저장 파일은 보존되지만 이어할 수 없다.

2D 프로젝트에 물리, GPU 스프라이트, 오디오 믹서가 필요하면 생성 명령에 `--modules action2d`를 추가한다. 생성된 ACTION2D.md에서 각 모듈의 사용법을 확인할 수 있다.

SDL이 기본 창이다. SUNPOST 저장을 시험할 때는 기존 임시 폴더의 절대 경로를 `ENGINE_SAVE_DIR`로 지정한다. SKYWAY의 Direct3D 11 기본 셰이더는 `Games/Skyway/data/Surface.hlsl`이다. 위 명령으로 다른 예제인 `Prism.hlsl`을 적용할 수 있다. 셰이더를 수정하면 다음 Direct3D 11 실행부터 적용된다.
