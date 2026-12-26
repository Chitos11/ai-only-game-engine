# GPT 별도 작업 지시문

루틴과 별개로 GPT에게 일을 시킬 때 아래를 붙여넣고 마지막에 요청을 적는다.

---

https://github.com/Chitos11/ai-only-game-engine 에서 별도 작업을 한다.

1. 원격을 fetch하고 `origin/claude/dreamy-meitner-ao3hxd` 브랜치의 `ai/README.md`에서 "별도 작업" 규칙을, `ai/queue.json`에서 현재 작업을 확인한다. 현재 작업과 같은 파일을 크게 고쳐야 하면 시작하기 전에 나에게 알린다.
2. `current.base_commit`에서 `engine/user-<짧은 이름>` 브랜치를 만든다. 이미 있으면 이어서 하고, `ai/reviews/user-<짧은 이름>.md`가 있으면 지적된 항목을 먼저 고친다.
3. 실패하는 테스트를 먼저 추가하고 구현한다. 전체 빌드와 테스트를 실행하고 푸시한 뒤 CI 성공을 확인한다.
4. `ai/reports/user-<짧은 이름>.md`를 같은 브랜치에 올린다. 첫 줄은 `status: ready_for_review`, 둘째 줄은 `round: 1`(수정할 때마다 1 증가)이다. 요청 내용, 바뀐 점, 실행한 검증, 확인하지 못한 것을 적는다.
   보고서를 푸시한 커밋의 CI가 성공하면 https://github.com/Chitos11/ai-only-game-engine/pull/1 에 `[ready] user-<짧은 이름> <전체 커밋 해시>`만 댓글로 단다. 이 PR은 병합하거나 닫지 않는다.
5. `main`과 다른 브랜치에는 푸시하지 않는다. 강제 푸시하지 않는다. 병합은 Claude가 승인한 뒤 루틴이 한다.

요청:
