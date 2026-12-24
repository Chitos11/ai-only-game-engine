status: ready_for_review
round: 2
summary: 승인된 M1-1을 일반 병합하고, action2d 상태 재현의 한계와 MS-PL 전문을 배포 문서에 반영했다. Windows CI와 테스트 105개가 통과했다.

## 사용자 요청

외부 게임의 코드·에셋·데이터를 포함하지 않는 범용 2D 액션 모듈을 별도 브랜치로 제출한다. [1차 검토](https://github.com/Chitos11/ai-only-game-engine/blob/e261de607a1201869aa7126523d65976fb870f28/ai/reviews/user-action-2d.md)의 필수 수정 세 가지를 `engine/user-action-2d`에 반영해 재검토를 요청한다. `main` 병합은 승인 후 별도 절차로 진행한다.

## 1차 검토에 따라 바뀐 점

1. 승인된 M1-1 `6b1e739b453b842c46322346d473cd82f9be9de4`를 [일반 병합](https://github.com/Chitos11/ai-only-game-engine/commit/754eea18605afe2f37972f586d960326f9994337)했다. 충돌은 없었다. 제출 직전 `git fetch origin` 후 [승인 목록](https://github.com/Chitos11/ai-only-game-engine/blob/e261de607a1201869aa7126523d65976fb870f28/ai/queue.json)을 다시 확인했다. 유일한 승인 항목인 M1-1과 `origin/main`의 `5d69df4`가 모두 이 브랜치의 이력에 포함된다.
2. [상태 저장과 입력 재생 안내](../../docs/action2d.md#experimental-status-and-replay-limits)에 `PhysicsWorld2D`, `Animator2D`, `GameTime`, `StateMachine`, `ParticleSystem2D`의 내부 상태와 `SceneSet`의 별도 월드는 `inspect`에 자동으로 표시되지 않고 M1-2 스냅샷에도 포함되지 않는다고 명시했다. 현재 상태를 재현하려면 0틱부터 입력을 재생해야 한다. `action2d` 전체가 실험 단계라 API가 바뀔 수 있다. 특히 `Scene`, `SceneSet`, `Prefab`은 M1-4와 M3의 공통 씬 형식에 따라 바뀔 수 있다고 안내했다.
3. [배포 고지](../../src/Engine.Tool/ACTION2D-NOTICES.txt)에 Aether.Physics2D 2.2.0의 Microsoft Public License(MS-PL) 전문을 추가했다. 기존 저작권 표시, 출처와 MIT 전문을 유지했다.

### 렌더러 검토 결과

Claude가 [1차 제출](https://github.com/Chitos11/ai-only-game-engine/blob/3bdf9fec49240eb60e6d7f468cd95ffcdaedb0f4/ai/reports/user-action-2d.md)의 선택형 D3D11 스프라이트 렌더러와 셰이더를 이번 작업에 한해 승인했다. [렌더러 구현](https://github.com/Chitos11/ai-only-game-engine/commit/cae48feae277166d33482922e4e5b7240d521a10)을 유지했다. 공통 렌더링 계층은 M2에서 도입하며 그때 `SpriteRenderer2D`의 공개 API가 바뀔 수 있다.

## 완료 조건별 결과 (실행한 명령과 결과)

- 병합 전 `dotnet test tests/Engine.Tests -c Release`에서 79개가 통과했다. 병합 후 `dotnet build GameEngine.slnx -c Release`는 경고와 오류가 0개였다. `dotnet test GameEngine.slnx -c Release --no-build`에서 일반 87개, Windows 18개가 통과했고 실패와 건너뜀은 없었다. `Invoke-Pester ./tests/Review-Issues.Tests.ps1 -PassThru`의 모의 데이터 테스트 1개도 통과했다.
- Release 빌드에서 `run --replay`로 RELAY의 승리와 충돌(535틱, 56틱), SUNPOST의 배달과 추락(410틱, 103틱), SKYWAY의 승리와 추락(380틱, 87틱)을 확인했다. `verify --replay … --checks …`는 각각 3개, 3개, 5개 지점을 통과했다. RELAY에는 `--entity player`를 지정했다.
- RELAY에서 `inspect --replay samples/Relay/data/hit.json --ticks N --entity player`를 실행했다. 55틱에는 위치 (332, 280)에서 진행 중이었고 56틱에는 (336, 280)에서 충돌로 종료됐다.
- `./tools/Package-Windows.ps1 -CheckOnly`로 샘플 3종, 독립 템플릿 4종과 선택 모듈을 검증했다. 추가로 `engine new --name ReviewProbe --template sunpost --modules action2d --out <project>`와 `dotnet publish`를 실행했다. 생성한 프로젝트와 배포본에서 `ACTION2D.md`와 `ACTION2D-NOTICES.txt`의 SHA-256을 비교해 두 파일 모두 원본과 일치함을 확인했다. 배포본의 `validate`도 통과했다.
- 수정 커밋 `da7a94b14b5f2c93dd3e721ed33df556e76c31fc`의 [Windows CI](https://github.com/Chitos11/ai-only-game-engine/actions/runs/51504736773)가 성공했다.

## 직접 정한 세부 사항

안내서와 고지는 일회성 PowerShell 검사로 검증했다. 수정 전에는 상태 저장 안내와 라이선스 본문 누락으로 실패했다. 수정 후에는 필수 주제와 MIT 고지를 확인하고 공백과 줄바꿈을 정규화한 MS-PL 본문을 [SPDX 원문](https://github.com/spdx/license-list-data/blob/main/text/MS-PL.txt)과 대조했다. 원본, 생성 프로젝트, 배포본이 모두 검사를 통과했다. M1-1이 변경한 파일 13개는 승인 커밋과 동일하다. 병합 외에 변경한 파일은 안내서, 고지, 이 보고서뿐이다.

## 확인하지 못한 것과 남은 위험

- 이번 회차에서는 실제 GPU 화면, 게임패드 입력·진동, 오디오 장치 출력과 플랫폼 간 물리 결과의 동일성을 검증하지 않았다.
- 검토 지시에 따라 물리·애니메이션·타이머 상태의 저장과 복원은 M1-2 이후 별도 작업으로 남겼다. GPU 장치 손실 복구와 재생 콜백 밖에서의 오디오 디코딩은 M2로 남겼다.
