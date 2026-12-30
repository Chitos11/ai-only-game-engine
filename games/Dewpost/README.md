# 이슬우편국 · Dewpost

떠다니는 섬에 이슬을 보내는 작은 우편국을 운영한다. 유리병을 채워 첫 깔때기를 사고, 열두 설비의 수입을 모아 출항한다. 첫 우표를 받은 뒤에도 새벽 등대까지 배달을 이어가자.

## 새로 실행하기

.NET 10 SDK와 x64 Windows 또는 Linux PC가 필요하다. Linux에서는 SDL 창과 Vulkan 드라이버를 사용할 수 있어야 한다. [그래픽 준비](../../docs/offscreen-gpu.md)를 참고한다. 저장소 루트에서 **비어 있는 새 출력 경로**를 고른다. 아래 예시는 저장소의 이웃 폴더를 쓴다.

```sh
dotnet run -c Release --project src/Engine.Tool -p:EnableWindowsTargeting=true -- new --template starter --name Dewpost --out ../Dewpost
python -c "import shutil; shutil.copytree('games/Dewpost','../Dewpost',dirs_exist_ok=True)"
cd ../Dewpost
dotnet build -c Release -p:EngineHeadless=true
dotnet bin/Release/net10.0/Dewpost.dll play
```

Linux에서 Python 실행 파일 이름이 `python3`이면 위 복사 명령도 그 이름을 쓴다. 빌드한 프로젝트는 생성 시 포함된 라이브러리만 필요하다. 기본 창은 720×900이고, 창을 늘리면 밤하늘이 더 보인다. Windows에서도 같은 SDL 창을 쓴다.

## 첫 배달부터 출항까지

1. 유리병 버튼으로 한 번에 5방울을 얻는다. 30방울이면 첫 설비를 살 수 있다. 맨 위 숫자는 보유량이고 그 아래는 초당 생산량이다.
2. 설비의 단계가 하나라도 있으면 다음 설비를 살 수 있다. 각 줄에는 현재 생산량과 한 단계 가격이 나온다. 오른쪽은 선택한 수량의 합계 또는 부족분이다. 10개는 정확히 열 단계, 최대는 살 수 있는 만큼이다.
3. 설비를 5단계까지 올려 개량에서 은빛 코팅을 붙인다. 15단계부터 같은 설비에 금빛 코팅도 붙일 수 있다. 단계별로 생산량이 두 배가 된다.
4. 이번 항로의 누적 실적이 230만에 도달하면 항로 탭에서 보너스를 확인하고 출항한다. 설비와 개량을 다시 사야 하지만 우표 한 장마다 생산 배율이 1씩 오른다. 다음 목표는 위쪽의 살구색 문구로 확인한다.
5. 마지막 배달을 마치면 결과창에서 계속할 수 있다. [세부 수치](BRIEF.md)와 [개발 기록](FRICTION.md)에 기획과 조정 이유를 적었다.

| 장치 | 이동 | 선택 | 창 닫기 |
|---|---|---|---|
| 마우스 | 목록 위에서 휠 | 버튼 클릭 | 창 닫기 버튼 |
| 키보드 | 방향키 | Enter | Escape |
| 게임패드 | 방향 패드 | A | Back |

확인창은 취소 또는 돌아가기 버튼으로 닫는다. 설정에서 음량, 언어, 숫자 표기를 바꿀 수 있다. 처음부터 다시 시작하면 우표와 설정도 사라진다. 삭제를 두 번 확인해야 한다. 영어로 시작하려면 `play --language en`을 쓴다. 저장한 언어 전환은 실행 시 선택한 기본 언어를 기준으로 적용되므로 매번 같은 옵션으로 실행한다.

## 저장과 실제 시간

사용자별 `LocalApplicationData` 아래 `Dewpost/post.json`에 저장한다. Windows에서는 보통 `%LOCALAPPDATA%\Dewpost`, Linux에서는 `$XDG_DATA_HOME/Dewpost` 또는 `~/.local/share/Dewpost`다. 시험은 `DEWPOST_HOME`에 전용 폴더를 지정한다. 같은 저장을 두 창에서 열지 않는다.

- 15초마다 저장하고, 구매·목표·설정 변경이 잇따르면 0.5초 간격으로 합친다. 출항, 초기화, 복귀 지급, 정상 종료 때는 즉시 저장한다. 마지막으로 틱을 진행한 시각을 남기므로 가려진 채 종료해도 다음에 정산할 수 있다.
- 다시 열면 마지막 정산 시각부터의 UTC 차이를 초로 보낸다. 창이 포커스를 잃거나 최소화되면 돌아올 때까지의 시간을 1초부터 정수 초로 내려 지급한다. 활성 상태에서 5초 이상 멈춘 프레임은 엔진이 따라잡는 0.25초를 뺀 뒤 정수 초로 내린다. 이 경우 절전과 긴 프레임을 구분할 수 없다. 두 경우 모두 복귀 직후 첫 입력에 시간을 남긴다. 음수는 0초, 상한은 한 번에 8시간이다. 컴퓨터 시계를 앞으로 옮겨 보상을 받는 것은 방지하지 않는다.
- 저장할 수 없으면 화면 아래에 경고가 뜬다. 게임은 계속되고 0.5초 간격으로 저장을 재시도한다. 저장이 되면 다음 입력에서 경고가 사라진다. 정상 종료 때도 저장할 수 없으면 표준 오류에 이유를 쓰고 종료 코드 1을 반환한다.
- 1분 미만은 즉시 지급하고 화면 아래에 3초간 표시한다. 1분 이상이거나 이전에 닫지 않은 보상이 있으면 합산한 시간과 지급액을 안내창으로 보여 준다. 지급한 양과 시간은 안내창을 닫기 전까지 저장된다. 종료 후에도 그 이전 구간을 두 번 계산하지 않는다. 새로 흐른 시간은 더한다. 예전 형식의 깔때기와 잔액은 현재 형식으로 옮긴다. 손상됐거나 더 높은 버전의 파일은 이름 뒤에 고유 번호와 `.bak`을 붙여 보관하고 새로 시작한다.
- `play --record session.json`은 첫 입력에 이어 할 진행과 경과 초를 남긴다. `snapshot --replay session.json`은 저장 경고의 표시와 해제까지 이 기록만으로 재생한다. 진행과 설정이 담겨 있으니 기록을 공유할 때 유의한다.

## 데이터 편집

생성한 프로젝트에서 `play --scene data/level.json --watch true`로 실행한 뒤 `data/level.json`의 `resources["dew.route"]`를 편집한다. `trays`의 `cost`, `rate`가 첫 비용과 초당 생산량이다. 새 수치로 이전 입력을 다시 적용하므로 과거 구매의 성패도 바뀔 수 있다. 기본 실행에 적용하려면 다시 빌드한다.

`coats`에는 설비 ID, 개방 단계, 선행 코팅, 값과 배율을 쓴다. `goals`는 순서대로 판정한다. `fare`, `stampLimit`, `stampBonus`, `departureLabel`로 출항을 조절한다. 표시 키는 양쪽 `data/languages/*.json`에 모두 등록하고 다시 빌드한다. 검증기는 한 단계씩 올림한 가격이 보유 상한을 넘기 전까지만 살 수 있다고 본다. 코팅 조건은 그 설비에서 살 수 있는 단계 이하여야 한다. 누적 구매 목표의 상한은 모든 설비에서 살 수 있는 단계의 합에 처음 항로와 출항 가능 횟수를 합한 값을 곱해 구한다. 설비와 코팅의 순번을 저장하므로 배열 길이나 순서를 바꿀 때는 별도의 저장 폴더로 시험한다. 새로 그리려면 Pillow를 준비하고 `python postcards.py`, 소리를 다시 만들려면 `python chimes.py`를 실행한 뒤 빌드한다. 기본 실행에는 생성 스크립트가 필요 없다.

## 검증

생성한 프로젝트에서 아래 명령을 쓴다. 첫 출항과 결말 기록은 모두 처음부터 시작한다. 알림 소리와 중복 지급은 짧은 별도 사례로 확인한다.

```sh
dotnet bin/Release/net10.0/Dewpost.dll validate
dotnet bin/Release/net10.0/Dewpost.dll verify --cases data/cases.json
dotnet bin/Release/net10.0/Dewpost.dll ui --size 720x1280 --language all --overflow true
dotnet bin/Release/net10.0/Dewpost.dll render --replay data/finish.json --size 1280x720 --out ending.png
dotnet bin/Release/net10.0/Dewpost.dll perf --replay data/finish.json --from 46000 --ticks 46859
```

저장소 루트에서는 `python tests/Dewpost/ci.py ticks.txt frames`로 새 starter 생성부터 검사한다. 결과 경로는 비어 있어야 한다. Linux에서 데스크톱이 없으면 Xvfb와 Vulkan 드라이버를 준비하고 `SDL_AUDIO_DRIVER=dummy SDL_VIDEO_DRIVER=x11 xvfb-run -a python3 tests/Dewpost/ci.py ticks.txt frames`를 쓴다. 게임용 저장을 건드리지 않도록 이 검사가 별도 폴더를 만든다. 조작 기록 세 개는 검사기가 만든 출항 가능 상태에서 시작한다. `resume.json`은 첫 출항 후 오래 쉬었다 돌아온 상태에서 시작한다. UI 입력 스크립트는 `--drive`, 창에서 기록한 게임 입력은 `--replay`에 넣는다.

검사기는 게임 DLL을 참조하는 독립 콘솔에서 투자금 회수 순서로 자동 플레이한다. 매 틱 상태 해시를 한 줄씩 저장해 두 운영체제에서 비교한다. 세 방침 전체를 다시 볼 때는 새 starter를 빌드한 뒤 저장소 루트에서 아래처럼 실행한다.

```sh
dotnet run -c Release --project tests/Dewpost -p:Port="$(cd ../Dewpost && pwd)" -- ../Dewpost calibrate
```
