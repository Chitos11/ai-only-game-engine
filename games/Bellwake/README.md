# Bellwake · 잠든 종탑의 마지막 파수꾼

![바다 밑 종탑으로 내려가는 파수꾼](data/art/title.png)

잠긴 부두에서 물속 종탑까지 세 방을 지나 종지기를 쓰러뜨리자. 적의 예고가 끝나기 직전에 구르고 적 여럿을 모아 한 번에 벤다. 한 방에서 두 무리를 물리치면 북쪽 문이 열린다. 문 앞에서 유물 하나를 고르면 다음 방으로 넘어간다. 보스의 체력이 절반으로 줄면 십자 탄막이 여덟 방향으로 바뀐다.

[기획과 전투 수치](BRIEF.md) · [제작 중 겪은 문제](FRICTION.md) · [독립 실행 검사](../../tests/Bellwake/ci.py)

## 새 폴더에서 실행하기

저장소 루트에서 .NET 10 SDK로 시작한다. 이 폴더에는 starter에서 추가하거나 바꾼 파일만 있다. 새로 만든 프로젝트의 `lib`, 글꼴, 라이선스, 프로젝트 설정은 유지한다. 창과 PNG 출력에는 Windows 또는 Linux x64와 그래픽 드라이버가 필요하다. Linux에서는 [Mesa lavapipe](../../docs/offscreen-gpu.md)도 쓸 수 있다.

### Linux

```sh
out="$(mktemp -d)/Bellwake"
dotnet run --project src/Engine.Tool -c Release -p:EnableWindowsTargeting=true -- new --template starter --name Bellwake --out "$out"
cp -R games/Bellwake/. "$out/"
cd "$out"
dotnet build -c Release
dotnet run -c Release --no-build -- play --seed 0
```

### Windows PowerShell

```powershell
$out = Join-Path ([System.IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString() + '/Bellwake')
dotnet run --project src/Engine.Tool -c Release -- new --template starter --name Bellwake --out $out
Copy-Item -Path games/Bellwake/* -Destination $out -Recurse -Force
Set-Location $out
dotnet build -c Release
dotnet run -c Release --no-build -- play --seed 0
```

## 조작

| 행동 | 키보드 | 게임패드 |
|---|---|---|
| 시작, 선택 | Enter | A |
| 이동, 메뉴 선택 이동 | WASD 또는 방향키 | 방향 패드 |
| 베기, 길게 누르면 연속 공격 | J | X |
| 구르기 | Space | B |
| 일시 정지, 복귀 | P | Start |
| 제목으로 돌아가기 | R | Y |
| 종료 | Esc | Back |

- 집게의 붉은 원을 벗어나고 외눈의 점선을 가로질러 움직인다. 뿔의 갈매기표 모양 화살표는 돌진 방향이다. 기둥은 탄환도 막는다.
- 틈이 생기면 하트를 줍는다. 체력이 가득 찼으면 하트가 남는다. 마지막 적과 동시에 쓰러지면 패배한다.
- 일시 정지 메뉴에서 계속하기, 첫 방부터 다시, 음량, 언어를 선택한다. 음량은 25%씩 바뀌고 100% 다음은 무음이다. 한국어와 영어를 지원한다. `play --language en`으로 영어로 시작할 수 있다. R이나 Y로 다시 해도 음량과 언어가 유지된다. 메뉴에서 언어를 바꾼 기록은 `render`에도 같은 시작 언어를 지정하면 같은 언어로 보인다.

## 데이터 수정

생성된 프로젝트에서 아래 명령으로 편집할 파일을 직접 지정한다. 프로그램을 실행한 채로 `data/quay.json`을 바꿔 볼 수 있다.

```sh
dotnet run -c Release --no-build -- play --scene data/level.json --start-scene quay --watch true
```

- `prefabs.claw.components["bell.foe"].speed`를 82에서 97로 올린다. 0은 허용 범위(10~270)를 벗어난다. 창은 이전 상태를 유지하며 표준 오류에 파일과 필드 경로를 쓴다.
- `resources["bell.room"].rows[2]`를 `"#.......#..........#"`로 바꾸면 9열에 기둥이 생긴다. 벽은 `#`, 바닥은 `.`이다. 바깥 테두리는 닫고 북쪽 문, 시작점과 두 번째 무리의 위치(`echo`)를 비워 둔다. 주인공과 적은 원형 충돌체만 사용한다. 원이 벽에 닿아도 되지만 겹치면 검증에 실패한다. 방을 가르는 벽은 검증을 통과해도 적에게 도달하지 못할 수 있으니 이동 경로를 남겨 둔다.
- 방별 `bell.rules`에서 이동 속도, 공격력, 공격 간격, 무적 시간, 회복 확률과 유물 효과를 조정한다. 시작 체력은 제목에서 새 판을 만들 때 정해지고, 다음 방으로 현재 체력과 최대 체력이 넘어간다. 적의 체력과 공격 예고는 `bell.foe`의 `health`와 `tell`이다. 30틱이 1초다.
- 편집 후 `dotnet run -c Release --no-build -- validate --scene data/level.json`으로 검사한다. 씬 이름은 `data/level.json`에서 파일명으로 찾는다. 여기서 `--scene`을 빼면 마지막 빌드 때 복사한 파일을 읽는다.
- 그림과 소리는 포함되어 있다. 다시 만들 때만 Python 3으로 `python art.py`(Pillow 필요)와 `python audio.py`를 실행한다. 생성된 PNG, WAV 및 각 목록이 교체된다. 새 설정과 에셋을 사용하려면 다시 빌드한다.

## 재현과 검증

수정하지 않은 생성 프로젝트에서 실행한다. 출력 파일 이름은 매번 새로 정한다.

```sh
dotnet run -c Release --no-build -- verify --cases data/cases.json
dotnet run -c Release --no-build -- input --keys D,W,J,Space
dotnet run -c Release --no-build -- input --keys Pad.Right,Pad.Up,Pad.X,Pad.B
dotnet run -c Release --no-build -- render --replay data/win.json --ticks 883 --language ko --size 960x600 --out offer.png
dotnet run -c Release --no-build -- render --replay data/win.json --ticks 3459 --language en --size 1152x640 --out boss.png
dotnet run -c Release --no-build -- sound --replay data/win.json
dotnet run -c Release --no-build -- perf --replay data/win.json --ticks 3459
dotnet run -c Release --no-build -- trace --replay data/win.json --every 30 --out journey.jsonl
dotnet run -c Release --no-build -- diff --before journey.jsonl --replay data/win.json
```

기록은 기본 시드 0으로 확인한다. `win.json`은 파도·이빨·박자로 3,723틱에 승리한다. `shell.json`은 껍질·파도·껍질로 4,722틱에 승리한다. `loss.json`은 508틱에 패배하고 `menu.json`은 7틱 동안 일시 정지와 설정을 확인한다. 직접 플레이한 기록은 `play --record dive.json`으로 저장하고 `run --replay dive.json`으로 읽는다.

### 봇과 자동 검사

저장소 루트에서 `python -B -X utf8 tests/Bellwake/ci.py ticks.txt`를 실행하면 임시 폴더에 starter부터 새로 만들고 전투, 저장·복원, 봇 10판, 화면, 키보드·가상 패드와 편집을 검사한다. Linux에서는 표시 서버가 필요하다. CI와 같이 `SDL_VIDEO_DRIVER=x11 SDL_AUDIO_DRIVER=dummy xvfb-run -a python3 -B -X utf8 tests/Bellwake/ci.py ticks.txt`로도 실행할 수 있다. `ticks.txt`는 승리 기록의 틱별 상태 해시다.

100개 시드를 시험하려면 위에서 만든 프로젝트 옆에 검사 폴더를 둔다. 아래 명령은 저장소 루트에서 실행하며 `out`은 앞에서 만든 Bellwake 프로젝트 경로다.

```sh
cp -R tests/Bellwake "$out/../Test"
dotnet build "$out/../Test" -c Release
cd "$out"
dotnet ../Test/bin/Release/net10.0/Probe.dll combat
dotnet ../Test/bin/Release/net10.0/Probe.dll replay data/win.json ticks.txt
dotnet ../Test/bin/Release/net10.0/Probe.dll bot 100
```

봇은 월드를 읽고 조작 입력만 돌려준다. 시드, 전투 시간(틱), 승패, 방별 피해, 선택 순서와 최대 동시 적·탄환 수를 JSON 한 줄씩 출력한다. 유물 번호 0~5는 이빨, 파도, 박자, 껍질, 밀물, 불꽃 순이다. `record 0 1 alternate.json`으로 방어 우선 경로를 다시 만들 수 있다.
