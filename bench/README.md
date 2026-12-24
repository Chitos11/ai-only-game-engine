# 헤드리스 과제 채점기

Linux x64에서 Python 3.10 이상(표준 라이브러리), Git, curl, .NET 10 SDK를 쓴다. 저장소 루트의 깨끗한 체크아웃에서 실행한다. 첫 복원에는 NuGet 연결이 필요하다. 보정용 명령은 정해진 파일만 편집한다. AI 호출이나 API 키는 쓰지 않는다.

## 한 번 실행하기

```sh
python3 bench/run.py shared-feature engine --answer correct --results artifacts/pilot.jsonl
python3 bench/run.py shared-feature godot --answer near --results artifacts/pilot.jsonl
```

첫 명령은 충전판을 한 번만 작동시키는 답을 적용한다. 두 번째 명령은 칸에 다시 들어갈 때 점수를 또 주는 오답이다. 각각 종료 코드 0과 1을 기대한다. 같은 파일에 다시 실행해도 이전 줄은 보존된다.

| 과제 | 대상 | 확인할 동작 |
|---|---|---|
| `shared-feature` | engine, godot | 배터리, 충전판, 재진입, 승리 후 정지 |
| `shared-bug` | engine, godot | 순찰대에 잡혀 부활한 뒤 대기하거나 되돌아올 때 배터리 중복 득점 방지 |
| `shared-gate` | engine, godot | 수문 개폐 주기, 수평·수직 진입, 닫히는 순간 칸에 있는 플레이어 |
| `shared-sight` | engine, godot | 벽 뒤 시야, 드론 추격, 두 틱 대기와 순찰 복귀 |
| `shared-crate` | engine, godot | 상자 연쇄 밀기의 이동 허용, 벽과 경계에서 전체 이동 취소 |
| `shared-shield` | engine, godot | 일시정지 중과 재개 후 보호 시간, 점프와 착지 |
| `shared-save` | engine, godot | 열쇠 획득·소모, 별과 상자, 이전 저장 파일, 새 게임에서 불러온 뒤의 진행 |
| `shared-stage` | engine, godot | 1단계 진행 유지, 점수 계승, 2단계 초기화와 최종 승리 |
| `engine-save` | engine | 실제 이동 거리, 기존 기록, 모든 틱 경계에서 같은 인스턴스와 새 인스턴스로 복원 후 다른 경로 선택 |
| `engine-regression` | engine | 배율과 동결이 섞인 시간 누적, 기존 테스트 보존, 결함을 검출하는 새 테스트 |
| `engine-platform` | engine | SUNPOST의 이동 발판, 방향 전환, 착지와 이탈, 벽 끼임 |
| `engine-loot` | engine | 128개 시드에서 이동별 전리품과 장식 효과의 독립성 |
| `engine-dash` | engine | RELAY의 한 틱 대시와 누름 상태 복원, 기존 승리·충돌 기록의 매 틱 해시 |
| `engine-trace` | engine | 2,048틱 배달 기록과 다른 입력에서 화물·배달 수량, 이동과 종료 시점 |
| `engine-rooms` | engine | 두 방의 공용 열쇠, 방별 문과 수집 상태, 매 틱 복원 후 분기 |
| `engine-gate3d` | engine | SKYWAY의 단방향 통과, 역주행, 빠른 대각선 이동과 기존 승리·추락 |
| `engine-links` | engine | 올바른 순환과 전방 참조, 잘못된 연결의 종료 코드·엔티티 ID·JSON 경로 |
| `engine-order` | engine | 삭제 이후 생존자 순서와 결함을 재현하는 새 테스트 |
| `engine-memo` | engine | 선택 메모의 왕복과 스키마, 메모 없는 출력 바이트, 기존 샘플 재생 |
| `engine-longdiff` | engine | 추적 비교의 할당량 증가율, 반환값과 오류 처리 |

`--answer`는 시작 상태 그대로인 `start`, 정답 `correct`, 다른 정답 `alternate`, 조건을 놓친 `near`, 오답 `wrong`을 받는다. `tamper`는 검사 파일 변조를 시험할 때만 쓴다.

추가 재현용 답은 다음 조합에서 사용한다.

| 과제 | 대상 | 답과 기대 결과 |
|---|---|---|
| `shared-feature` | godot | `named`(별도 스크립트의 `class_name`), `resource`(`pad.tres`) 합격 |
| `shared-feature` | engine | `embedded`(프로젝트에 포함한 JSON 리소스) 합격 |
| `shared-feature` | 양쪽 | `loop`(무한 반복), `syntax`(구문 오류) 불합격 |
| `engine-regression` | engine | `crash`(무한 재귀), `duplicate`(테스트 이름 중복) 불합격 |

## 외부 명령과 작업 폴더

`--answer` 대신 `--` 뒤에 실행 파일과 인수를 적는다. 명령은 셸 해석 없이 별도 프로세스로 실행된다. 현재 디렉터리는 저장소 밖의 새 프로젝트다. 표준 입력으로 UTF-8 과제 지시문을 끝까지 읽고 그 프로젝트만 편집한 뒤 0으로 종료하면 채점한다. 다음은 같은 보정 명령을 외부 명령으로 지정하는 예다.

```sh
python3 bench/run.py engine-save engine --results artifacts/pilot.jsonl --timeout 480 \
  -- python3 -I "$PWD/bench/answers.py" engine-save engine alternate
```

- `--timeout`은 외부 명령에만 적용하며 기본 480초다. 준비 명령에는 총 300초를 준다. 채점은 .NET 빌드 120초, Godot 가져오기 60초, 게임 실행 `--play-limit` 기본 10초, .NET 테스트 실행 1회당 240초로 각각 제한한다. 부모가 먼저 끝나거나 자식이 다른 세션을 만들더라도 Linux에서 고아 프로세스를 인계받아 회수한다. 한 프로세스에서 한 시도만 실행한다.
- 우리 엔진 게임은 저장소 밖에서 빌드한 `engine new`로 만든다. SUNPOST, RELAY, SKYWAY는 각각 `sunpost`, `relay`, `skyway` 템플릿을 사용한다. 나머지는 `starter`의 게임 규칙과 데이터를 바꾼다. 생성된 `AGENTS.md`의 Linux 명령과 배포 라이브러리를 그대로 쓸 수 있다. 각 검사 묶음은 같은 생성기를 임시 폴더에서 한 번 빌드해 재사용한다.
- Godot 게임은 입력 액션, GDScript와 텍스트 씬으로 구성한다. 플레이어와 순찰대의 실제 노드 위치를 물리 프레임마다 갱신한다. 엔진 회귀 과제는 전체 엔진 소스, 테스트, 예제, 도구와 문서를 복사한다. 협업 기록, 채점 폴더와 CI 설정은 제외하고 원격 저장소 표기를 예시로 바꾼 다음 독립적인 첫 커밋을 만든다.
- 시작 폴더에 원본 경로, 원격, 이력이나 채점 파일이 섞였는지 검사한다. 원본 입력과 제출 폴더의 해시를 각각 대조한다. 채점 후 임시 폴더를 지우므로 보존할 결과 파일은 작업 폴더 밖에 둔다.
- 이 분리는 보정 실험용이다. 파일 시스템과 네트워크를 차단하는 보안 샌드박스는 제공하지 않는다. 검토한 로컬 명령과 답만 사용한다. 외부 명령의 표준 출력, 개인 경로, 환경 변수는 결과 JSONL에 기록하지 않는다.

## 실행 자료와 사용량 기록

```sh
python3 bench/run.py shared-stage godot --answer alternate \
  --results artifacts/pilot.jsonl --keep artifacts/private
```

- `--keep DIR`을 주면 시도마다 DIR 아래에 새 폴더를 만든다. 같은 과제를 다시 실행해도 기존 폴더를 덮어쓰지 않는다. `project/`는 캐시를 제외한 제출본, `changes.diff`는 시작 상태와의 차이, `command.log`와 `grading.log`는 두 단계의 표준 출력과 오류 출력이다. 외부 명령 도중 실패한 경우에도 중간 제출물을 남기고 실행하지 않은 채점의 로그는 비워 둔다.
- 명시한 환경 변수 값은 로그와 차이에서 가린다. 제출 파일, 명령 출력, 측정 파일에 개인 경로나 키가 들어갈 수 있으므로 보관 자료를 저장소에 올리지 않는다. `--keep`을 생략하면 임시 프로젝트를 정리한다.
- `--pass-env NAME`을 반복해 외부 명령에 필요한 변수만 전한다. 예를 들어 `--pass-env FAKE_COUNTER`는 실행 환경에 값이 있을 때만 이를 전달한다. 변수 이름에는 영문자, 숫자, 밑줄을 쓰며 숫자로 시작할 수 없다. 기본 실행 환경에는 도구 검색 경로, 언어, SDK 위치와 격리한 홈 디렉터리 등만 있다.
- `--metrics FILE`은 외부 명령을 감싸는 도구가 끝날 때 갱신할 별도 JSON 파일이다. 도구가 미리 알고 있는 작업 폴더 밖 경로를 지정한다. 실행기가 이 위치를 지시문, 작업 파일이나 자식 환경 변수에 넣지 않는다. 다음은 가상 입력이다.

```json
{"commands":4,"tokens":{"input":55,"output":8,"cache":5},"interventions":0,"model":"fixture"}
```

항목은 생략 가능하다. 횟수와 토큰 값은 0 이상의 정수, 모델 이름은 빈칸이 아닌 문자열이다. 파일이 없거나 이전 실행 이후 바뀌지 않으면 측정값을 읽지 않는다. 누락한 값은 `null`이다. 잘못된 JSON이나 자료형, 64 KiB를 넘는 파일은 수치 전체를 버리고 `metrics_error: true`를 남긴다. 채점은 계속한다.

## Godot 고정 버전

2026-12-24에 공식 안정 릴리스에서 확인한 Linux x86_64용 [Godot 4.8-stable ZIP](https://github.com/godotengine/godot/releases/download/4.8-stable/Godot_v4.8-stable_linux.x86_64.zip)을 사용한다. 다운로드 시 HTTPS를 사용하며 압축을 풀기 전에 ZIP의 SHA-256을 검사한다. 실행 파일도 SHA-256과 버전 `4.8.stable.official.6b1d9928d`를 확인한다.

| 대상 | SHA-256 |
|---|---|
| ZIP | `df6cc1aa1dab73ae61bfe9607a4cbcd8e9d8312f1c2792bc7234c2c3bb3b8893` |
| 실행 파일 | `282e94c68452b889e85f8ce42bc08ddc3bab8fce0633c567ddd4856c02e1942a` |

기본 실행은 새 임시 폴더에 내려받는다. 이미 받은 ZIP은 `GODOT_ZIP`으로 지정할 수 있다. 이때도 같은 검사를 적용한다. 외부 명령의 `PATH` 맨 앞에 검증한 바이너리의 별도 복사본을 둔다. 채점은 따로 보존한 실행 파일의 해시를 다시 확인한 뒤 사용한다. 실행 파일과 ZIP은 커밋하지 않는다.

## 채점과 보정

아래 명령으로 전체를 한 번 보정한다. 20개 과제 중 공용 8개는 두 엔진으로 실행하므로 총 28개 조합이다. 각 조합에서 시작 상태, 오답 두 개, 대안 한 개, 정답 세 번을 실행해 총 196회다. 시작 상태와 오답은 지정한 항목에서만 실패해야 한다. 대안과 정답은 모두 합격하고 반복한 정답의 관측값 해시는 같아야 한다.

```sh
python3 bench/check.py && python3 bench/check_extra.py && python3 bench/check_engine.py
```

정답 하나로 모든 조합을 한 번씩만 채점하고 결과를 한 파일에 모으려면 아래 명령을 쓴다. 수문 보정만 다시 실행할 때는 `python3 bench/check_extra.py Extra.test_gate`, 순회 순서는 `python3 bench/check_engine.py Engine.test_order`를 쓴다.

```sh
python3 - <<'PY'
import subprocess, sys
sys.path.insert(0, "bench")
from fixtures import TASKS
for task in TASKS:
    for engine in (("engine", "godot") if task.startswith("shared-") else ("engine",)):
        subprocess.run([sys.executable, "bench/run.py", task, engine, "--answer", "correct",
                        "--results", "artifacts/pilot.jsonl"], check=True)
PY
```

1. 제출한 프로젝트 전체를 새 폴더에 복사한다. Git 기록, 캐시와 빌드 결과를 제외하고 프로젝트 설정과 새 리소스 파일까지 유지한다. 채점 입력과 기준 테스트는 채점기가 보관한 원본을 쓴다. 관측 파일은 제출물과 겹치지 않는 이름으로 새로 만든다. C#에서는 프로젝트에 있는 식별자도 피해서 진입 타입을 정한다. Godot은 이 복사본에서 `--import`를 먼저 실행한다.
2. 공용 과제는 채점 시점에만 C#과 Godot 관측 코드를 넣는다. 경로마다 새 게임에서 시작한다. 배달 게임은 19개 경로, 항구와 산등성이는 `scenarios.py`의 과제별 경로를 사용한다. 산등성이는 60Hz에서 좌표 오차를 축당 0.001까지 허용한다. 나머지 수치와 불리언은 정확히 대조한다. 항구의 저장 과제는 새 인스턴스에서 파일을 불러온 뒤 동작을 대조한다. 두 엔진의 저장 형식은 서로 다르다.
3. 저장 과제는 기존 기록의 매 틱을 독립적으로 계산한다. 스냅샷마다 원래 인스턴스를 더 진행시킨 뒤 되돌리거나 새 인스턴스로 복원한다. 두 경우 모두 다른 입력을 이어서 확인한다.
4. 독립 게임은 제공된 씬과 기록 또는 별도 입력을 실제로 실행한다. `engine-links`는 CLI의 장면 검증을 사용하고 오류 문구는 비교하지 않는다. `engine-dash`는 수정 전 프로젝트도 별도로 빌드해 모든 틱의 해시를 대조한다. `engine-trace`는 풀이 과정에서 어떤 도구를 썼는지 검사하지 않는다.
5. 엔진 개선 네 과제는 원본 테스트 전체에 독립 검사를 더해 실행한다. 결함은 임시 복사본에만 넣는다. `engine-regression`과 `engine-order`에서는 제출한 테스트도 확인한다. 수정한 엔진에서는 새 테스트까지 통과하고 초기 결함을 넣은 엔진에서는 새 테스트가 실제로 실패해야 한다. 두 실행의 테스트 이름과 TRX 결과를 대조한다.
6. `engine-longdiff`는 동일 기록과 첫 틱부터 다른 기록을 각각 비교한다. 파일 작성과 예열을 제외하고 동기식 비교 명령 전후의 `GC.GetAllocatedBytesForCurrentThread()` 차이를 읽는다. 512행과 2,048행을 각각 10회 재고 같은 순번끼리 큰 쪽을 작은 쪽으로 나눈다. 모든 비율이 6 이하여야 한다. 보정에서는 오답의 해당 항목은 모두 6 초과, 정답은 모두 5 미만인지 추가로 확인한다. 비율 자체는 관측 해시에 넣지 않는다.

별도로 `parity.py`에서 공용 과제 8개마다 시드 20261224로 생성한 128개 경로와 고정 경로를 두 엔진의 시작 상태와 정답에 각각 입력한다. 동시 입력도 포함한다. `PARITY` 출력의 `random_changes`와 `fixed_changes`는 규칙 구현에 따라 최종 관측값이 달라진 경로 수다. `max_error`는 같은 입력에서 두 엔진 사이에 관측한 최대 좌표 차이다.

엔진 전용 게임 7개는 Linux 외부 명령에서 안내서의 헤드리스 명령과 배포를 실행한다. Windows CI의 `python -X utf8 bench/check_desktop.py`는 같은 시작 프로젝트를 데스크톱 대상으로 각각 배포하고 기존 기록 검증과 PNG 캡처를 실행한다. SKYWAY는 WARP를 사용한다. 창에서 직접 조작하는 플레이와 녹화는 자동 검사 범위에 포함하지 않는다.

## 결과 읽기

표준 출력과 결과 파일에 같은 JSON 객체를 한 줄씩 쓴다. 파일 잠금 아래에서 같은 과제·엔진 조합의 마지막 번호에 1을 더한다. 실패한 시도도 번호를 차지한다. 불완전한 기존 파일은 덮어쓰지 않는다.

| 필드 | 의미 |
|---|---|
| `task`, `engine`, `revision` | 과제 ID, 대상, 실행 시 체크아웃한 엔진 커밋 또는 Godot 버전 |
| `command`, `attempt` | 명령 이름과 해당 조합의 시도 번호 |
| `success`, `failed`, `observation` | 성공 여부, 실패 항목, 재현성 비교용 관측값 SHA-256 |
| `seconds`, `exit_code` | 준비부터 정리까지 경과 초와 외부 명령 종료 코드 |
| `setup_seconds`, `command_seconds`, `grading_seconds` | 준비, 외부 명령, 채점 각각의 경과 초. 실행하지 않은 단계는 `null` |
| `allocation_ratios` | 긴 추적 비교에서만 기록하는 `equal`, `changed`별 할당량 비율 목록 |
| `reason` | `passed`, `incorrect`, `timeout`, `command_failed`, `grader_error` |
| `commands`, `tokens`, `interventions`, `model` | 풀이 명령 수, 입력·출력·캐시 토큰, 사람 개입 횟수와 모델 이름. 모르는 값은 `null` |

내장 보정은 명령 1회, 사람 개입 0회다. 옵션으로 지정한 외부 명령의 내부 횟수는 추정하지 않는다. `timeout`은 외부 명령이 한도를 넘겼을 때만 쓴다. 제출 코드의 충돌, 구문 오류, 중복 테스트, 채점 단계의 시간 초과는 `incorrect`로 센다. 빌드나 실행 도구의 실패 원인이 불분명하면 시작 프로젝트로 다시 확인한다. 준비나 채점 환경에 문제가 생기면 `grader_error`로 기록하고 풀이 오답 집계에서 뺀다.

## 과제 추가하기

1. 먼저 `check_extra.py`의 `NEW`와 `FAILURES`에 공용 과제와 기대하는 실패 항목을 넣고, 새 검사가 실패하는지 확인해 별도 커밋한다. 엔진 전용 과제는 `check_engine.py`의 `GAMES` 또는 `LIBRARY`에 검사를 추가한다.
2. `prompts/`에 목표, 보존 조건, 공개 인터페이스와 허용 오차를 적는다. `fixtures.py`에 과제와 시작 상태를 등록한다. 항구와 산등성이는 각각 `HARBOR`, `RIDGE`에서 공통 설명과 시작 게임을 선택한다. `start/`에 게임 자료만 둔다.
3. `scenarios.py`에 고정 입력·기대 동작과 관측기 이름을 등록한다. 새 게임이면 `probes/`에 관측 코드를 추가하고 `parity.py`에 해당 입력을 반영한다. 별도 채점 절차가 필요하면 `grade.py`에서 분기한다.
4. 공용 과제의 `solutions.py`에 정답, 별도 파일을 쓰는 대안, 오답 두 가지를 추가한다. 엔진 전용 과제는 `games.py` 또는 `library.py`에 추가하고 `answers.py`에서 연결한다. 개별 검사와 기존 검사를 돌리고 `.github/workflows/engine.yml`의 Linux 보정 행렬에 새 과제 작업을 추가한다.
