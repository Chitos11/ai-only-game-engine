# 헤드리스 과제 채점기

Linux x64에서 Python 3.10 이상(표준 라이브러리), Git, curl, .NET 10 SDK를 쓴다. 저장소 루트의 깨끗한 체크아웃에서 실행한다. 첫 복원에는 NuGet 연결이 필요하다. 보정용 명령은 정해진 파일만 편집한다. AI 호출이나 API 키는 쓰지 않는다.

## M4-8e 공용 과제 비교 계획

`python3 bench/measure.py bench/shared.json --dry-run`으로 AI 호출 없이 순서와 시도 상한을 확인한다. 공용 8과제를 두 엔진에서 각각 3회씩 풀어 총 48건을 잰다. 재시도를 포함한 `max_attempts`는 96이다. 모델과 추론 수준은 비워 둔다.

공용 8과제만 담은 계획도 M4 전체 측정과 같은 공식 문서를 제공하고 목록을 기록한다. 시드 20261224, 과제당 1,800초, 지시문, 시작 게임 규칙, 채점과 짝 비교는 M4-8c와 같다. 자체 엔진의 시작 프로젝트에는 M4-8d의 안내가 들어간다. 새 게임의 문구와 검사를 고쳐도 이전 점수에는 반영하지 않는다.

## M4-8a 새 게임 비교 계획

아래 규칙으로 측정 전에 판정을 고정한다. 이 단계에서는 예시 답안과 가짜 실행만 쓴다. 두 계획의 순서와 건수는 저장소 루트에서 확인한다.

```sh
python3 bench/measure.py bench/make-trial.json --dry-run
python3 bench/measure.py bench/m4-full.json --dry-run
python3 -u bench/check_make.py
```

- `make-trial.json`은 새 게임 3개를 양쪽에서 한 번씩, 총 6번 시도한다. `m4-full.json`은 기존 20개와 새 게임 3개를 한 차례에 34번, 3회 반복해 102번 시도한다. 한 번씩 재시도할 수 있게 최대 시도 수를 각각 12와 204로 두었다. 시드, 짝 순서 교대와 재시도 사유는 기존 규칙을 따른다. 기본 풀이 한도는 1,800초다. 새 게임 3개에는 각 3,600초를 준다. `m4-full.json`에서는 엔진 개선 4개(`engine-regression`, `engine-order`, `engine-memo`, `engine-longdiff`)에도 각 3,600초를 준다. M0에서는 이 네 과제에 각 1,800초를 줬다.
- M0-3과 같은 Godot 4.8 stable, Codex CLI 0.180.0, `gpt-6.3-astra`, `medium`을 기준으로 한다. 공개 계획의 모델과 추론 수준은 비어 있다. 승인된 측정 때 복사본에 채운다. M4-8b에서 모델을 사용할 수 없으면 중단하고 보고한다.
- [종탑](prompts/make-arena.md), [이슬우편국](prompts/make-idle.md), [구름 베틀](prompts/make-loft.md) 각각에 [연결 안내](prompts/make.md)와 같은 문서 안내만 붙인다. [36개 항목의 근거와 판정 경계](make/FAIRNESS.md)를 공개한다. [우리 엔진](make/engine.txt)은 `engine new --template starter --modules action2d`에서 예제 게임의 규칙과 기록을 빼고 명령, 창, 입력 설정, 글꼴, 개발 안내, 독립 빌드 설정과 2D·3D 라이브러리를 유지한다. [고도](make/godot.txt)는 빈 프로젝트와 씬을 쓴다. 양쪽 모두 빈 Game과 입출력 연결부로 시작한다. 게임, 기록, 시험 상황과 정답은 작업 공간에 넣지 않는다.
- 각 상황은 새 게임에서 시작한다. 제출 종료 후 복사본에서만 입력을 넣고 30Hz로 한 박 처리한 직후의 값을 받는다. Godot도 물리 프레임에서 한 번씩 읽는다. 시험마다 별도 저장 경로를 주며 같은 경로로 게임을 새로 만들어 복구도 검사한다. 상태 이름의 첫 글자만 대소문자를 무시하고 중첩된 중복 키도 거절한다. 기대값과 판정은 격리 공간 밖에 있다. 예시 답안은 두 종류씩, 오답은 `faults`가 각 규칙 한 곳만 바꾼다. CI가 격리된 엔진의 `--help`, `run`, `verify`, `report`, `render`, 시작 상태, 독립 오답, 같은 빌드로 새 프로세스 10회씩, 시간 초과·실행 예외·빌드 오류·연결 변조 뒤의 복구 및 가짜 측정을 검사한다.
- 화면은 별도 관찰 대상으로 90박 직후 기본 창 한 장을 기준으로 한다. 현재 격리 환경은 창 서버를 공유하지 않고 Godot은 헤드리스로 돈다. 같은 방식으로 두 창을 캡처할 수 없어 **확인하지 못함**으로 남긴다. 그림이나 해시로 점수를 바꾸지 않는다.

### 판정과 기록

- M0의 기존 공용 8개만 종전의 짝 비교·신뢰구간·판정에 넣는다. 기존 20개 과제와 정답, 지시문과 채점 기준은 유지한다. M4 측정에서 양쪽 공식 문서가 늘어난 차이를 결과에 함께 쓴다.
- 새 게임은 각각 12개 항목을 모두 맞히면 합격이다. 합격 수의 분모는 합격·오답·명령 시간 초과다. 항목 비율은 합격·오답별 맞힌 수/12의 산술평균이다. 관측 불가능한 제출 오류는 0개로 센다. 명령 시간은 유효 시도의 중앙값·최솟값·최댓값을 초 단위로 싣는다. 동일 과제·회차에서 양쪽 모두 합격하고 양수가 확인된 쌍의 토큰(입력+출력)과 시간에 기존의 우리/고도 기하평균을 적용한다. 수치가 1보다 작으면 우리 쪽이 적고 1보다 크면 고도 쪽이 적다. 과제별 방향만 기술하며 세 과제의 종합 우열은 판정하지 않는다.
- `command_completed`는 명령 처리기가 정상 완료를 확인한 직후 채점 전에 남긴다. `completion.json`과 `completion.md`에 전체 및 과제·엔진별 시작, 정상 종료, 합격, 오답, 시간 초과, 서비스 오류, 채점기 오류, 중단과 재시도 건수를 싣는다. 같은 시도 ID의 두 번째 실행부터 재시도다. 정상 종료 후 오답률은 이 표시가 참인 오답 수를 표시가 참인 합격과 오답 수의 합으로 나눈 값이다. 채점기 오류처럼 정상 종료해도 분모에서 빠진 사유와 건수를 남긴다. 분모 0 또는 기재가 없는 M0-3은 `null`(미확인)이다. 답변자가 성공을 주장했는지는 판단하지 않는다.

### 문서 범위와 재현

- M4 계획의 첫 시도 전에 [문서 구성](make/documents.json)대로 준비한다. 각 측정의 `documents.json`에 상대 경로, 바이트, SHA-256, 전체 목록의 해시를 남긴다. 재개 시 대조한다. 이 단계의 명세는 [우리 엔진](make/engine-docs.tsv)과 [Godot](make/godot-docs.tsv)에 있다.
- 배포 빠른 시작, 신고 안내, 라이선스·고지와 공개 가이드를 포함한다. README의 세 게임 소개 6줄과 drive의 풀이 기록 링크 1줄을 제외한다. 로드맵 두 개와 issue-review를 싣지 않는다. 문서 밖의 샘플·소스와 제외된 문서를 가리키는 링크가 남아 있어 목록의 `external_files`에 적었다. 엔진 개선용 복사본에서도 games 및 그 세 게임의 시험 자료를 제외한다.
- Godot의 기존 클래스 XML과 [공식 4.8 원문](https://github.com/godotengine/godot-docs/tree/d9f779cf200bef3c865a76aa9b2e61cd90e85ed3)을 함께 준다. 생성된 XML에서 설명이 비어 있어도 `manual/classes`의 원문을 읽을 수 있다. Godot Engine contributors 저작, CC BY 3.0 Unported. 출처와 원본 LICENSE.txt도 제공한다. `manuals.py`가 내려받은 압축 파일 또는 `GODOT_MANUAL`로 지정한 캐시의 SHA-256을 먼저 대조한다. 설명서 본문과 압축 파일은 저장소 밖에만 둔다.

## 격리 측정 준비

`measure.py`는 Linux x64에서 작동한다. 아래의 `run.py`는 검토한 답안을 보정하는 별도 도구다. 기록 기능과 채점은 가짜 도구로 확인할 수 있다. 실제 시험은 측정 전용 로그인이 준비되고 실행이 승인된 뒤에만 시작한다.

### 새 환경에서 확인하기

1. 위 기본 도구와 Python 표준 라이브러리, 시스템 `/usr/bin/python3`, Bash, GNU 기본 명령, Git, CA 인증서, `bubblewrap`(`bwrap`)을 준비한다. Ubuntu에서 빠진 패키지는 관리자가 `sudo apt-get install bubblewrap python3 git curl ca-certificates`로 설치할 수 있다. .NET 10 SDK의 `dotnet`을 PATH에서 찾을 수 있어야 한다. 실행 자체에는 관리자 권한을 쓰지 않는다.
2. 일반 사용자에게 사용자·마운트·네트워크·PID 네임스페이스, 중첩 격리, `--disable-userns`와 `/dev/shm` 사용이 허용된 환경을 쓴다. 임시 공간은 저장소 밖에 둔다. 정책이나 도구 문제로 격리가 안 되면 중단한다. 호스트에서 대신 실행하거나 보안 설정을 낮추지 않는다.
3. 깨끗한 체크아웃에서 아래 명령을 실행한다. 준비 폴더와 격리 루트의 임시 `global.json`으로 설치된 정식 10.0 SDK 중 최신 버전을 선택한다. 준비 단계에서 NuGet 패키지를 복원하고 고정 Godot을 받는다. 오프라인 캐시는 아래의 `GODOT_ZIP` 설명을 참고한다. 실제 시도에는 외부 NuGet 소스를 제거한 설정과 복원에 쓰인 패키지만 읽기 전용으로 준다.
4. 가짜 시험은 실제 로그인과 서비스가 필요 없다. `--dry-run`은 작업 순서와 최대 시도 수만 출력한다. 원본 계획의 모델과 추론 수준은 의도적으로 비워 뒀다. 가짜 실행도 복사본을 채워야 한다.

```sh
python3 bench/measure.py bench/trial.json --dry-run
python3 -u bench/check_evidence.py
python3 -u bench/check_measure.py Contracts Sandbox.test_isolation Sandbox.test_network Sandbox.test_adapter Sandbox.test_offline Sandbox.test_timeout_evidence
scratch=$(mktemp -d)
python3 -c 'import json; p=json.load(open("bench/trial.json")); p.update(model="example",reasoning="medium"); print(json.dumps(p))' > "$scratch/mock.json"
python3 bench/measure.py "$scratch/mock.json" --fake start --out "$scratch/demo"
```

`--fake start`는 8개 모두 시작 상태를 채점한다. `--fake correct`는 기존 정답을 적용한다. 두 경우 모두 서비스 연결을 만들지 않으며 토큰과 명령 수는 합성값이다. `python3 -u bench/check_measure.py`는 중단과 재개, 20개 과제의 28개 조합에서 시작 상태의 실패 항목과 정답의 통과 여부도 확인한다. CI에서는 이 검사를 네 작업으로 나누고 공식 CLI 통합 검사를 별도로 실행한다.

### 로그인 없이 공식 CLI 점검하기

바깥 격리가 동작해도 CLI가 내부 격리를 만들지 못할 수 있다. 사전 점검은 실패한 과제와 원인을 구분하는 고정 문구만 표시한다. 격리 설정을 완화하거나 점검을 생략하지 말고 실제 측정 환경에서 세 점검이 모두 통과하는지 확인한다.

일반 사용자로 아래 명령을 실행한다. root에서는 내부 사용자 ID 매핑이 실패하므로 `--codex`는 시작할 때 거부한다. 준비 스크립트는 [공식 npm 배포본](https://registry.npmjs.org/@openai/codex/-/codex-0.180.0-linux-x64.tgz)을 받아 버전 0.180.0-linux-x64의 고정 SHA-512와 대조한다. 일치할 때만 새 임시 폴더에 `codex`, `codex-code-mode-host`, `rg`, `codex-resources/bwrap`을 꺼낸다. 바깥 격리는 시스템의 `bwrap`이 담당하고, CLI 내부에서는 배포본에 포함된 전용 `bwrap`을 사용한다. `tar`와 `sha512sum`이 필요하다. 기존 설치와 로그인은 바꾸지 않는다.

```sh
CODEX_BIN=$(sh bench/prepare_codex.sh)
python3 bench/measure.py --preflight --codex "$CODEX_BIN"
python3 -u bench/check_codex.py "$CODEX_BIN"
```

- 두 번째 명령은 계획·구독·키·로그인 폴더 없이 실행한다. 새 작업 복사본에 가짜 로그인 파일을 두고 서비스 중계기 없이 `codex sandbox`에 실측과 같은 내부 권한 설정을 적용한다. 로그인 파일과 `/run` 차단, 외부 연결 차단, 로컬 소켓, 게임 재생, 저장소 복사본의 테스트 결과, Godot 가져오기와 실행을 확인한다. 하나라도 실패하면 중단한다. 실제 `--codex` 측정과 재개에서도 로그인 파일을 전달하거나 측정 기록을 만들기 전에 같은 점검을 거친다.
- 세 번째 명령은 CI의 `pilot-codex`와 같은 검사다. 위 사전 점검과 함께, 외부 호스트 허용 목록이 빈 격리 환경에서 공식 `codex exec`와 루프백 가짜 응답 서버로 한 턴을 실행한다. 셸 명령 한 번과 별도 패치 한 번을 확인한다. 응답 두 건의 합성 사용량은 입력 40, 출력 6, 캐시 4다. 실제 모델의 성능이나 구독 인증을 검증하는 절차로 쓸 수 없다.

### 격리 범위

- 매번 빈 루트에서 `/work`만 작업용으로 붙인다. 공통 시스템 라이브러리와 선별한 명령, 대상 런타임, 임시 홈, 가상 사용자 항목, 별도 `/proc`, 읽기 전용 `/docs`, 도구 실행 파일과 최소 설정만 노출한다. 엔진 개선 과제에는 원격과 원래 이력을 제거한 사본을 준다. `ai`, `bench`, CI, 로드맵, 이슈 검토 문서는 제외한다. 채점은 도구가 종료된 뒤 제출 사본에서 별도 격리로 한다. 채점에는 로그인과 통신 경로가 없다.
- 지시 마지막에 두 엔진 모두 “공식 문서는 /docs 폴더에서 읽을 수 있어.” 한 문장만 추가한다. 엔진은 README, AGENTS, hybrid, platforms, action2d, 3d, REPORTING 및 각 프로젝트에 생성된 안내서를 쓴다. Godot은 고정 실행 파일의 `--headless --doctool` 클래스 XML을 제공한다. 시작할 때 `DOCS`에 각 문서 폴더의 파일 수와 바이트가 나온다.
- 바깥 네트워크 공간에는 루프백만 있다. 내부 권한은 .NET 초기화용 임시 홈 쓰기와 테스트 호스트가 쓰는 로컬 소켓을 허용한다. 바깥의 CONNECT 중계기는 시도마다 새로 만든 인증값을 요구한다. 도구에만 인증된 프록시 주소를 주고 `shell_environment_policy.exclude`로 명령 환경에서 프록시 변수를 뺀다. 중계기는 계획의 `hosts`와 TLS ClientHello의 서버 이름을 검사한다. 실측에서 허용 가능한 대상은 `chatgpt.com`, `auth.openai.com`의 443 포트뿐이다. 임의 주소, 와일드카드, GitHub와 검색 사이트는 허용하지 않는다. 인증서 검증은 클라이언트가 맡는다. 도구가 프록시를 무시하거나 다른 필수 호스트를 요구하면 연결이 실패한다.

### 실측 연결 검사

- 실제 `--codex` 시작과 재개는 오프라인 사전 점검 뒤에 계정 없는 별도 격리 공간을 만든다. 실제 중계기로 허용된 두 호스트의 TLS 연결과 인증서를 검사한다. 서비스 요청 본문과 계정 정보는 보내지 않는다. 실패하면 로그인 파일을 읽거나 측정 기록을 만들기 전에 멈춘다. `--preflight` 단독 실행과 모의 시험은 오프라인으로 유지한다.
- 바깥 중계기는 호스트의 `HTTPS_PROXY`를 우선하며 비어 있으면 `https_proxy`를 쓴다. 둘 다 없을 때만 직접 연결한다. HTTP 프록시의 CONNECT와 선택적 Basic 인증을 지원한다. 다른 형식은 사전에 거부한다. 프록시 연결 실패나 정책 거부 시 직접 연결을 재시도하지 않는다. 격리 안에는 시도별 루프백 중계기 정보만 전달한다. 양쪽 중계기의 유휴 제한은 10분이다.
- 시스템 인증서로 검증한다. 환경이 `CODEX_CA_CERTIFICATE`, `SSL_CERT_FILE`, `REQUESTS_CA_BUNDLE`, `CURL_CA_BUNDLE` 중 하나를 지정했으면 순서대로 처음 설정된 파일을 읽기 전용으로 연결한다. CLI에는 격리 안의 경로만 `CODEX_CA_CERTIFICATE`로 전달한다.
- `python3 -u bench/check_proxy.py`는 루프백 가짜 프록시와 임시 인증서로 경유, 거부, TLS 오류, 진단 자료 보호와 사전 중단을 검사한다. 검사에서만 쓰는 인증서는 OpenSSL 명령으로 만들며 시스템 신뢰 목록을 바꾸지 않는다.

### 실제 측정 전에 사용자가 할 일

1. **모델 선택.** 계정에서 사용할 수 있는 Codex 모델 ID와 추론 수준을 확인한다. 저장소 밖에 `bench/trial.json`을 복사하고 `model`과 `reasoning`만 먼저 채운다. 예시는 `gpt-6.3-astra`, `medium`이다. 같은 계획을 두 엔진에 적용한다. 전체 반복 수는 시험 결과를 보고 결정한다.
2. **구독 로그인.** 사전 점검을 통과한 네이티브 ELF 파일을 `CODEX_BIN`으로 쓴다. npm의 JS 진입점은 쓸 수 없다. 보조 파일도 같은 배포본에서 가져온다. `LOGIN_DIR`은 저장소와 결과 밖의 측정 전용 디렉터리(0700)다. 이미 전용 파일 로그인이 있다면 재사용한다. 없다면 사용자가 별도로 `CODEX_HOME="$LOGIN_DIR" "$CODEX_BIN" -c 'cli_auth_credentials_store="file"' login`을 실행해 ChatGPT 구독으로 로그인한다. `auth.json`은 소유자만 읽고 쓰는 일반 파일(0600)이어야 한다. API 키와 공유 로그인 사본을 사용하지 않는다.
3. **위험 확인.** 구독 한도와 크레딧·추가 사용 설정을 확인한다. 같은 계정의 다른 작업까지 한도에 걸릴 수 있다. 전용 로그인을 동시에 쓰는 세션을 모두 종료하고, 실제 CLI의 내부 파일 차단 정책과 서비스 연결 조건을 확인한 뒤에만 시작한다. 시험 중에는 동시에 하나만 실행한다.

실제 측정이 승인된 뒤에만 다음 명령을 쓴다. `PLAN`은 채운 JSON, `OUT`은 저장소·로그인 밖의 새 비공개 결과 폴더다. 시험 계획은 첫 시도 뒤에 한 번 멈춘다. 먼저 로그인 없이 사전 점검을 마친다.

```sh
python3 bench/measure.py --preflight --codex "$CODEX_BIN"
python3 bench/measure.py "$PLAN" --dry-run
python3 bench/measure.py "$PLAN" --codex "$CODEX_BIN" --login-home "$LOGIN_DIR" --out "$OUT" --stop-after-first
```

`--stop-after-first`는 시도 번호 1을 기록하고 `first_attempt`로 멈춘다. 사용 한도나 사용량 누락으로 인한 중지가 우선한다. 서비스 연결, 토큰 집계, 전용 로그인 유지와 첫 시도 자료 저장을 확인한 뒤에만 같은 커밋과 계획에서 아래 명령으로 이어 간다. Codex 실행이 `first_attempt`에서 멈췄다면 첫 시도의 `evidence`가 `saved` 또는 `truncated`일 때만 재개할 수 있다. 시도 번호와 예산을 초기화하지 않는다.

```sh
python3 bench/measure.py "$PLAN" --codex "$CODEX_BIN" --login-home "$LOGIN_DIR" --out "$OUT" --resume
```

**로그인 위험과 갱신.** 전용 폴더를 잠그고 `auth.json`만 임시 메모리 파일 시스템의 `CODEX_HOME`으로 전달한다. 개인 설정·MCP 구성·기록·기억은 전달하지 않는다. Codex의 파일 로그인은 약 8일이 지나거나 401을 받으면 자체 갱신할 수 있다. 변경이 있으면 원본의 동시 변경 여부를 검사한 뒤 전용 파일을 교체한다. 기존 시드로 덮어쓰지 않는다. 동시 갱신, 강제 종료, 토큰 폐기 시 이전 로그인이 무효가 될 수 있다. 이런 경우 사용자가 전용 로그인을 복구한다.

바깥 격리만으로는 같은 권한의 하위 명령이 로그인 파일을 읽을 수 있다. 공식 CLI의 내부 프로필에서 `/session`과 `/run` 읽기 차단을 가짜 파일로 확인한다. 하위 명령은 루프백 중계기 포트에 접근할 수 있으므로 중계기 인증과 환경 변수 제외가 모두 필요하다. 실계정 로그인과 갱신, 실제 서비스 연결은 이 검사에 포함하지 않는다. 신뢰할 수 없는 도구에 로그인 파일을 제공하지 않는다. 원본 이벤트 스트림과 표준 오류, 프로젝트 전체, 계정 파일은 결과에 남기지 않는다. 시도별 진단 자료는 아래 규칙으로 선별한다.

### 도구와 기록 형식

2026-12-24에 확인한 [Codex CLI 0.180.0](https://github.com/openai/codex/releases/tag/rust-v0.180.0) 기준이다. [비대화형 실행](https://developers.openai.com/codex/noninteractive), [옵션](https://developers.openai.com/codex/cli/reference), [설정](https://developers.openai.com/codex/config-reference), [권한](https://developers.openai.com/codex/permissions), [로그인](https://developers.openai.com/codex/auth), [갱신](https://developers.openai.com/codex/auth/ci-cd-auth), [모델](https://developers.openai.com/codex/models), [이벤트 정의](https://github.com/openai/codex/blob/rust-v0.180.0/codex-rs/exec/src/exec_events.rs)를 참고했다.

- `codex_adapter.py`는 `codex exec --json --ephemeral --skip-git-repo-check --ignore-user-config --ignore-rules --web-search disabled`에 `--model`과 `--effort`를 주고 표준 입력으로 지시한다. 실측에는 ChatGPT 파일 로그인만 쓰고 웹 검색, 앱, 플러그인, 기억, 훅과 하위 에이전트를 끈다. 새 도구는 이 연결 부분에서 분리한다.
- JSONL의 `turn.completed.usage`에서 입력·출력·캐시를 읽고 `command_execution` 항목은 같은 ID를 한 번만 센다. 한 셸 안의 하위 명령은 별도로 세지 않는다. 기존 `--metrics`와 같은 JSON으로 전달한다. 출력에 요청 모델과 일치하는 명시적 이름이 있을 때만 `model`에 넣는다. 공식 이벤트에서 모델명이 보장되지 않으며 누락값은 `null`이다. `model_requested`는 사용자 선택이다. `turn.failed`와 오류의 구독 한도 문구 판별은 가짜 출력으로만 확인했다. 알 수 없는 오류·형식 오류는 `service_error`다.

### 시도별 비공개 자료

`measure.py`는 채점과 별개로 저장소 밖의 비공개 결과 폴더에 `attempt-0001.json`과 같은 파일을 만든다. 번호는 `attempts.json`의 `number`와 일치한다. 재개해도 앞선 파일을 덮어쓰지 않는다. 결과 폴더는 소유자만 접근하고 파일은 소유자만 읽고 쓸 수 있다. 이 자료는 커밋하거나 공개 로그에 복사하지 않는다.

- `diff`는 시작 상태와 제출물의 텍스트 차이다. 빌드·캐시 폴더, 버전 관리 정보, 바이너리와 링크는 제외한다.
- `commands`는 명령별로 `command`, `exit_code`, `output_tail`, `truncated`를 담는다. 실행 중 시간 초과가 나면 그때까지 받은 완전한 JSONL 이벤트와 작업 폴더를 사용한다. 끝나지 않은 명령의 종료 코드는 `null`이다. `last_answer`에는 마지막으로 받은 답변을 남긴다.
- UTF-8 JSON 기준 명령 한 건은 4,096바이트, 한 시도는 2,097,152바이트 이하다. 긴 명령은 앞부분, 출력은 끝부분을 남긴다. 전체 한도를 넘으면 세 항목이 공간을 나누고 남는 공간을 긴 항목에 배분한다. 잘린 곳이 있으면 `truncated`가 참이다.
- 저장 전에는 자르지 않은 후보를 갱신 전후 로그인 파일의 16자 이상 문자열 값과 대조한다. JSON을 해석한 뒤 문자 수를 세고, 조건을 충족하면 원문과 JSON 이스케이프 형태를 모두 검사한다. 짧은 요금제 이름 등 16자 미만의 로그인 값은 보호 대상에서 빠진다. 시도별 중계기 비밀값과 그 Base64 인증값은 길이에 관계없이 검사한다.
- `errors`에는 `error`와 `turn.failed` 이벤트를 합쳐 UTF-8 JSON 문자열 기준 최대 4,096바이트까지 남긴다. 자르기 전 모든 이벤트를 검사한다. 호스트 프록시 주소와 인증값, Basic 인코딩도 비밀값 검사에 포함한다.
- `network`는 호스트별 연결 성공, 이름 해석 실패, 연결 실패, 프록시 거부, 서버 이름 불일치, 호스트 거부, 인증 실패, 유휴 종료 횟수다. 허용하지 않은 호스트 이름은 이 비공개 자료에만 기록한다. 이름으로 볼 수 없는 값과 한도를 넘는 새 이름은 `other`로 묶는다.
- 비교할 값이 하나도 없거나, 로그인 값을 안전하게 확인할 수 없거나, 일치하는 값이 하나라도 있으면 해당 시도의 자료 전체를 버린다. 어느 값이 어디서 발견됐는지는 적지 않는다.
- 시도 기록의 `evidence`는 저장 성공 시 `saved`, 잘린 경우 `truncated`, 비밀값 검사로 보관을 거부한 경우 `withheld`, 기록할 수 없는 경우 `unavailable`이다. 결과를 쓰지 못해도 판정과 집계는 유지한다.

### 계획과 재개

- `tool`은 `codex`, `tasks`는 과제별 엔진 목록이다. `repeats`번 순회하며 `seed`로 과제 순서를 섞는다. 같은 과제의 두 엔진은 연속으로 배치하고 먼저 나오는 엔진을 과제와 반복 사이에 교대한다. 전용 과제는 `engine`만 허용한다.
- `timeout`은 시도당 AI 실행 시간(초)이다. 준비와 채점 시간은 별도로 기록한다. `max_attempts`는 중단·한도 도달·재시도까지 포함한다. 시험은 8건, 1회 1,800초, 총 12회 이내다. `grader_error`와 `service_error`만 `retries`회까지 자동으로 다시 시도한다. 소진된 건은 제외 건수로 남긴다. `quota`면 즉시 중지하고 한도가 풀린 후 재개한다.
- `max_tokens`는 양의 정수 또는 명시적 `"unlimited"`다. 매 시도 후 전체 입력과 출력 합을 확인한다. 입력에 포함된 캐시를 두 번 더하지 않는다. **한 번의 시도 중 한도를 넘을 수 있다.** 한도에 이르면 다음 시도를 시작하지 않는다. 무제한 계획에서 AI 실행 시간 초과로 사용량을 알 수 없으면 `tokens: null`을 남기고 다음 건으로 진행한다. 유한 계획에서 누락이 있거나, 무제한이라도 다른 사유로 사용량을 모르면 중지한다. 유한 계획은 누락 시 재개할 수 없고 무제한 계획은 확인 후 명시적으로 재개할 수 있다.
- `attempts.json`에 실행 전 `running`을 먼저 쓰고 매번 원자적으로 교체한다. 중단된 시도는 `interrupted`로 남기고 새 시도로 잇는다. 계획 내용, 커밋, 도구 모드 또는 Godot 버전이 바뀌면 재개를 거부한다. 같은 결과 폴더를 동시에 사용하지 않는다. 종료 시 `stop`과 시도·채점 건수를 확인한다. `complete`도 오류 소진으로 채점 수가 부족할 수 있다.

### 집계 방법

`summary.json`과 `summary.md`에 공용 게임 8개, 전용 게임 8개, 엔진 개선 4개를 분리해 기록한다. M0-2b의 종류를 고정해 각 집합 안에서 엔진별, 종류·엔진별, 과제·엔진별로 집계한다.

- `passed`만 성공이다. `incorrect`와 `timeout`은 실패다. 나머지 사유는 분모에서 빼고 건수를 공개한다. 성공률은 양측 95% Wilson 구간과 함께 표시한다. 채점된 시도의 토큰 합, 명령 수, AI 실행 초는 각 항목에서 관측된 값만으로 중앙값, 최소, 최대, 표본 수를 낸다. 값이 없으면 `null`이다.
- 공용 과제에서 같은 과제·같은 반복 번호끼리 짝을 지어 성공 지표의 차이(engine − godot)를 구한다. 과제 안에서 평균한 뒤 과제별 동일 가중치로 평균한다. 양쪽 성공·양쪽 실패는 과제별로 따로 세고, 모든 짝이 같은 결과인 과제 목록도 JSON에 남긴다.
- 8개 과제 모두 3쌍 이상이고 짝 없는 채점 결과가 없을 때만 방향을 판단한다. 과제를 단위로 8개씩 복원 추출해 평균을 10,000번 계산한다(시드 20261224). 정렬한 250번째와 9,750번째를 95% 구간으로 삼는다. 0이 포함되면 “구분되지 않음”이다. 이것은 측정한 과제 집합에 대한 기술 통계다. 8회 시험처럼 자료가 적을 때는 결론을 비운다.

#### 전체 측정 계획

`bench/full.json`은 20개 과제를 세 번 순회한다. 공용 8개는 각 엔진에서, 전용 게임 8개와 엔진 개선 4개는 자체 엔진에서 실행하므로 회당 28건, 총 84건이다. 중단과 재시도를 포함해 최대 100회, 시도당 1,800초이며 토큰 상한은 없다. 재시도는 1회이며 시드와 허용 호스트는 `trial.json`과 같다.

저장소에 있는 모델과 추론 수준은 빈 값이다. `python3 bench/measure.py bench/full.json --dry-run`으로 호출 없이 순서와 건수를 확인할 수 있다. 전체 측정은 새 계획 사본과 새 결과 폴더로 시작한다. 시험 8건은 커밋과 계획이 다르므로 합산하지 않는다.

#### 공용 과제의 사용량 비교

**주 지표는 입력과 출력 토큰의 합**이다. 캐시는 입력에 포함된다. 캐시를 제외한 토큰(입력 − 캐시 + 출력)과 AI 실행 시간(`command_seconds`)은 보조 지표다. 시험 측정에서 공용 과제 3쌍을 이미 확인한 뒤 전체 측정 전에 이 규칙을 정했다. 시험에서 두 토큰 지표는 방향이 반대였다. 전체 결과를 보고 주 지표를 바꾸지 않는다.

- 같은 공용 과제와 같은 반복 번호에서 두 엔진 모두 통과한 짝만 비교한다. 짝이 없거나, 시간이 초과됐거나, 오답이 있거나, 입력·출력 중 하나라도 알 수 없거나, 양쪽 중 한쪽의 합이 0 이하라면 이 순서로 사유 하나를 세고 제외한다. 채점되지 않은 서비스 오류 등은 앞의 시도 집계에 남기며 재시도와 중복해 세지 않는다.
- 캐시 토큰 수를 모르거나 입력 범위를 벗어나면 캐시 제외 지표에서만 더 뺀다. 시간이 없으면 시간 지표에서만 더 뺀다. 로그를 계산할 수 없는 0 이하의 보조 지표도 해당 열에서만 뺀다. 과제별 제외 사유와 수를 함께 공개한다.
- 각 짝의 `engine / godot` 비율에 자연로그를 취한다. 같은 과제 안에서 평균한 다음 과제별 평균에 같은 가중치를 주어 다시 평균하고 지수로 되돌린다. 1 미만이면 자체 엔진의 사용량이 더 적다. 종류별 집계도 그 종류에 속한 과제에 같은 가중치를 준다.
- 각 지표에 관측이 있는 과제가 n개면 그 과제의 로그 평균에서 n개씩 복원 추출한다. 시드 20261224로 10,000번 계산한 평균을 정렬하고 250번째와 9,750번째를 지수로 되돌려 95% 구간으로 쓴다. 과제가 하나면 양 끝이 그 비율로 같고, 없으면 비율과 구간이 모두 `null`이다. 자료가 적어도 계산 가능한 비율은 표시한다.
- `summary.json`의 기존 `comparison`은 성공률 비교다. 새 `ratios`에 전체(`overall`), 종류별(`kinds`), 과제별(`tasks`) 결과를 싣는다. 각 지표는 과제 수, 짝 수, 비율과 구간을 담는다. 과제의 `excluded`에서 생략된 사유는 0건이다. `summary.md`는 같은 표에 주 지표와 두 보조 지표를 함께 보여 준다.

#### 최종 판정

자동 측정에서 사람 개입은 양쪽 모두 0회이므로 판정에 사용하지 않는다. 다음 중 처음 해당하는 한 가지를 `verdict`에 기록한다. 구간과 1을 비교할 때는 표시용으로 반올림하기 전의 값을 쓴다.

1. 공용 과제 중 하나라도 채점된 짝이 3개 미만이거나 짝 없는 관측이 있으면 **판정 보류**다. 양쪽 모두 통과한 짝이 있는 과제가 6개 미만일 때도 보류한다.
2. 성공률 결론이 `godot 우세`이거나 주 지표 구간의 하한이 1보다 크면 **기준 미달**이다.
3. 성공률 차이(engine − godot)가 0 이상이고 주 지표 구간의 상한이 1보다 작으면 **기준 충족**이다.
4. 나머지는 **구분되지 않음**으로 기록한다. 구간이 정확히 1에 닿는 것만으로는 토큰 기준의 충족이나 미달이 되지 않는다.

## 보정 도구로 한 번 실행하기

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

- `--timeout`은 외부 명령에만 적용하며 기본 480초다. 준비 명령에는 총 300초를 준다. 채점은 .NET 빌드 120초, Godot 가져오기 60초, 게임 실행 `--play-limit` 기본 10초, 저장소의 .NET 테스트 실행 1회당 900초로 각각 제한한다. 부모가 먼저 끝나거나 자식이 다른 세션을 만들더라도 Linux에서 고아 프로세스를 인계받아 회수한다. 한 프로세스에서 한 시도만 실행한다.
- 우리 엔진 게임은 저장소 밖에서 빌드한 `engine new`로 만든다. SUNPOST, RELAY, SKYWAY는 각각 `sunpost`, `relay`, `skyway` 템플릿을 사용한다. 나머지는 `starter`의 게임 규칙과 데이터를 바꾼다. 생성된 `AGENTS.md`의 Linux 명령과 배포 라이브러리를 그대로 쓸 수 있다. 각 검사 묶음은 같은 생성기를 임시 폴더에서 한 번 빌드해 재사용한다.
- Godot 게임은 입력 액션, GDScript와 텍스트 씬으로 구성한다. 플레이어와 순찰대의 실제 노드 위치를 물리 프레임마다 갱신한다. 엔진 회귀 과제는 전체 엔진 소스, 테스트, 예제, 도구와 문서를 복사한다. 협업 기록, 채점 폴더와 CI 설정은 제외하고 원격 저장소 표기를 예시로 바꾼 다음 독립적인 첫 커밋을 만든다.
- 시작 폴더에 원본 경로, 원격, 이력이나 채점 파일이 섞였는지 검사한다. 원본 입력과 제출 폴더의 해시를 각각 대조한다. 채점 후 임시 폴더를 지우므로 보존할 결과 파일은 작업 폴더 밖에 둔다.
- `run.py`는 보정 실험용이다. 파일 시스템과 네트워크를 차단하지 않으므로 검토한 로컬 명령과 답만 사용한다. 외부 명령의 표준 출력, 개인 경로, 환경 변수는 결과 JSONL에 기록하지 않는다. 구독 로그인은 위의 격리 측정 절차에서만 사용한다.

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
