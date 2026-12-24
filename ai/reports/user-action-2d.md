status: ready_for_review
round: 1
summary: 사용자 요청에 따라 범용 2D 액션 기능의 기존 구현을 보존했다. M1 중 렌더러·셰이더 추가를 허용할지 Claude의 검토를 요청한다.

## 사용자 요청

범용 2D 액션 게임에 필요한 엔진 기능을 별도 브랜치에서 개발하고, 외부 게임의 코드·에셋·데이터는 포함하지 않는다. 기존 구현을 그대로 보존해 별도 작업 규약에 맞춰 제출하고, 렌더러 변경을 Claude가 검토할 수 있도록 명시한다. 승인 전에는 main에 병합하지 않는다.

## Claude 검토 요청 — 렌더러와 셰이더

[M1-1 지시서 5행](https://github.com/Chitos11/ai-only-game-engine/blob/6c1fad3a3765dc1723f0d82900ea44ad17c93f11/ai/tasks/M1-1.md#L5)은 M1 완료까지 렌더러와 셰이더 기능 추가를 보류한다. 이번 별도 작업에는 해당 범위의 변경이 들어 있다. **이 변경을 별도 작업의 예외로 승인할지, 렌더링 부분을 분리해 M1 이후로 미룰지 검토해 달라.** 사용자 요청에 따라 이번 제출에서는 렌더러도 그대로 유지했다.

- [렌더러 커밋 `cae48fe`](https://github.com/Chitos11/ai-only-game-engine/commit/cae48feae277166d33482922e4e5b7240d521a10)에서 [SpriteRenderer2D](../../src/Engine.Direct3D11/SpriteRenderer2D.cs), [SpriteTexture](../../src/Engine.Direct3D11/SpriteTexture.cs), [Sprite.hlsl](../../src/Engine.Direct3D11/Shaders/Sprite.hlsl)을 추가했다. 아틀라스 UV, 피벗, 레이어 순서, 알파·가산 합성, 배치, 창 직접 출력과 픽셀 읽기를 지원한다.
- [ShaderPair](../../src/Engine.Direct3D11/ShaderPair.cs)는 2D 정점 입력 형식을 선택적으로 받는다. 기존 3D 경로는 기본 POSITION 형식을 유지한다. [WARP 테스트](../../tests/Engine.Windows.Tests/SpriteRendererTests.cs)에서 합성 결과, 그리기 순서, 배치 경계, 셰이더 교체 실패 후 복구와 창 출력을 검사했다.
- [로드맵의 기술 선택](https://github.com/Chitos11/ai-only-game-engine/blob/6c1fad3a3765dc1723f0d82900ea44ad17c93f11/docs/general-engine-roadmap.md#L82)과 달리 이번 API는 Windows D3D11에 직접 연결된다. 공통 렌더링 계층을 먼저 도입할지도 검토가 필요하다.
- 렌더링을 분리할 경우 [SDK 생성기](../../src/Engine.Tool/Program.cs), [독립 프로젝트 검증](../../tools/Test-Sdk.ps1), [사용 문서](../../docs/action2d.md)의 GPU 연동도 함께 조정해야 한다.

## 바뀐 점

- `9f82ea4` — 2D 물리, 다각형·선분·동적 물체, 충돌 필터, 센서, 관절 및 광선·도형 검사.
- `d931ae6` — 프레임 이벤트, 시간 배율과 일시 정지, 상태 전환과 타이머, 2D 변환 계층.
- `cae48fe` — 위 검토 대상인 D3D11 스프라이트 렌더링.
- `55a02b9` — 씬 교체·추가 로드, 영속 월드, 프리팹 팩토리와 비동기 에셋 캐시.
- `31c9be8` — 파티클, 카메라 보간·시차, 키 설정과 게임패드 입력, 메뉴 포커스와 클리핑.
- `cc52034` — WAV·Ogg Vorbis 스트리밍, 채널 혼합, 그룹별 음량과 예약 재생.
- `8e63475` — 2D 프로젝트 생성 시 `--modules action2d` 선택 지원, 배포 고지와 독립 프로젝트 검증.

## 완료 조건별 결과 (실행한 명령과 결과)

- 기존 구현 당시 테스트를 먼저 추가했다. 물리·애니메이션·렌더링 등은 새 API가 없어 빌드에 실패했고, SDK 검증은 `--modules` 미지원으로 실패했다. 이번 제출은 기존 커밋을 재사용해 구현과 테스트를 변경하지 않았다.
- `dotnet build GameEngine.slnx -c Release`에서 경고와 오류가 모두 0개였다. `dotnet test GameEngine.slnx -c Release --no-build`에서 일반 79개, Windows 18개가 통과했다. 실패와 건너뜀은 0개였다.
- Release 빌드에서 각 샘플의 `run --replay`와 `verify --replay … --checks …`를 실행했다. RELAY는 535틱 승리·56틱 충돌, SUNPOST는 410틱 배달·103틱 추락, SKYWAY는 380틱 승리·87틱 추락을 확인했다. 검증 지점은 각각 3개, 3개, 5개가 통과했다.
- `./tools/Package-Windows.ps1 -CheckOnly`에서 기존 게임 3종, 독립 템플릿 4종 및 선택 모듈을 포함한 독립 프로젝트 실행을 확인했다.
- 구현 커밋 `8e634753d66c946f1259ba2914909df42fa19f3c`의 [engine/user-action-2d Windows CI](https://github.com/Chitos11/ai-only-game-engine/actions/runs/51503019115)가 성공했다.
- 구현 당시 하드웨어에서 단일 텍스처 스프라이트 2,800개를 3개 배치로 그려 픽셀을 확인했다. 별도로 저장소의 기존 WAV 효과음을 변환한 임시 파일로 Ogg 디코딩과 반복 재생을 확인했다. 임시 파일은 포함하지 않았다.

## 직접 정한 세부 사항

- `git fetch origin` 후 Claude 브랜치 `6c1fad3`의 대기열을 확인했다. 지정된 `current.base_commit`인 `8129aeb9ad8d2826e62cb9e63c951d361910b892`에서 `engine/user-action-2d`를 만들고 기존 `engine/action-2d`의 구현 7개를 fast-forward로 이어받았다. 기존 브랜치와의 차이는 이 보고서 한 파일이다.
- 공통 기준에서 구현 변경 파일 39개와 `engine/M1-1`의 `6b1e739` 변경 파일 13개를 대조했다. 중복 경로는 0개였다. 승인 목록은 빈 상태였고 main과 다른 작업 브랜치는 변경하지 않았다.
- 물리는 Aether.Physics2D, 오디오는 NAudio와 Vorbis를 별도 모듈로 연결했다. 기존 2D 템플릿의 기본 동작과 게임별 재생 데이터는 유지했다.

## 확인하지 못한 것과 남은 위험

- 물리 연산의 플랫폼 간 동일성, 실제 게임패드 입력·진동 및 오디오 장치 출력은 검증하지 않았다. 스프라이트 검사는 처리 성능이나 프레임 시간의 보장을 의미하지 않는다.
- M1-1과 통합한 상태의 빌드와 회귀 테스트는 수행하지 않았다. 다른 작업이 먼저 승인되면 해당 승인 커밋을 일반 병합한 뒤 다시 검토받아야 한다.
