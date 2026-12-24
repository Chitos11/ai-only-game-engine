"""Predeclared descriptive statistics for the independent M0 task sets."""
from collections import Counter, defaultdict
import json
from math import sqrt
import random
from statistics import mean, median

from fixtures import LIBRARY, TASKS

VALID = {"passed", "incorrect", "timeout"}
SHARED = sorted(t for t in TASKS if t.startswith("shared-"))
# Labels fixed in the M0-2b calibration table.
KINDS = {
    "기능": "shared-feature shared-gate shared-sight engine-platform engine-gate3d",
    "버그": "shared-bug shared-crate shared-shield engine-loot engine-trace",
    "저장": "shared-save engine-save engine-rooms", "확장": "shared-stage",
    "입력": "engine-dash", "검증": "engine-links", "회귀": "engine-regression engine-order",
    "형식 확장": "engine-memo", "성능 회귀": "engine-longdiff",
}
KIND = {t: kind for kind, tasks in KINDS.items() for t in tasks.split()}


def spread(values):
    known = [v for v in values if v is not None]
    return dict(n=len(known), median=median(known) if known else None,
                min=min(known, default=None), max=max(known, default=None))


def total(row):
    tokens = row.get("tokens") or {}
    if tokens.get("input") is not None and tokens.get("output") is not None:
        return tokens["input"] + tokens["output"]
    return None


def stats(rows):
    valid = [r for r in rows if r["reason"] in VALID]
    n = len(valid)
    passed = sum(r["reason"] == "passed" for r in valid)
    rate = passed / n if n else None
    interval = None
    if n:
        z = 1.959963984540054
        center = passed + z*z/2
        distance = z * sqrt(n*rate*(1-rate) + z*z/4)
        interval = [(center - distance) / (n + z*z) if passed else 0,
                    (center + distance) / (n + z*z) if passed < n else 1]
    return dict(n=n, passed=passed, rate=rate, interval=interval,
                excluded=dict(Counter(r["reason"] for r in rows if r["reason"] not in VALID)),
                tokens=spread(total(r) for r in valid),
                commands=spread(r.get("commands") for r in valid),
                command_seconds=spread(r.get("command_seconds") for r in valid))


def comparison(rows):
    pairs = defaultdict(dict)
    for r in rows:
        if r["task"] in SHARED and r["reason"] in VALID:
            pairs[r["task"], r["repeat"]][r["engine"]] = int(r["reason"] == "passed")
    report = dict(tasks={}, both_passed=[], both_failed=[], difference=None, interval=None, conclusion=None)
    differences = []
    for task in SHARED:
        matches = [pair for (t, _), pair in pairs.items() if t == task]
        paired = [p for p in matches if len(p) == 2]
        n = len(paired)
        passed = sum(p["engine"] == p["godot"] == 1 for p in paired)
        failed = sum(p["engine"] == p["godot"] == 0 for p in paired)
        diff = mean(p["engine"] - p["godot"] for p in paired) if n else None
        report["tasks"][task] = dict(pairs=n, unpaired=len(matches)-n, both_passed=passed,
                                     both_failed=failed, difference=diff)
        if n:
            differences.append(diff)
            if passed == n:
                report["both_passed"].append(task)
            if failed == n:
                report["both_failed"].append(task)
    if differences:
        report["difference"] = mean(differences)
    if any(t["pairs"] < 3 or t["unpaired"] for t in report["tasks"].values()):
        return report
    rng = random.Random(20261224)
    samples = sorted(mean(rng.choices(differences, k=len(differences))) for _ in range(10000))
    lo, hi = samples[249], samples[9749]
    report["interval"] = [lo, hi]
    report["conclusion"] = "구분되지 않음" if lo <= 0 <= hi else ("engine 우세" if lo > 0 else "godot 우세")
    return report


def aggregate(rows):
    report = {"comparison": comparison(rows), "attempts": dict(Counter(r["reason"] for r in rows))}
    for group, tasks in (("shared", SHARED), ("game", set(TASKS)-set(SHARED)-set(LIBRARY)),
                         ("library", LIBRARY)):
        groups = {name: defaultdict(list) for name in ("tasks", "kinds", "engines")}
        for row in rows:
            t, e = row["task"], row["engine"]
            if t in tasks:
                groups["engines"][e].append(row)
                groups["tasks"][f"{t}/{e}"].append(row)
                groups["kinds"][f"{KIND[t]}/{e}"].append(row)
        report[group] = {name: {k: stats(v) for k, v in sorted(values.items())}
                         for name, values in groups.items()}
    return report


def table(report):
    def show(value):
        return "—" if value is None else f"{value:.4g}"

    def metric(m):
        return f'{show(m["median"])} [{show(m["min"])}, {show(m["max"])}] ({m["n"]})'

    def bounds(interval):
        return ", ".join(map(show, interval)) if interval else "—"

    yield "# 측정 요약"
    yield f'\n실행 모드 {report["mode"]}, 종료 상태 {report["stop"]}'
    yield (f'\n전체 시도에서 확인한 토큰 합 {report["known_tokens"]}, '
           f'토큰 합을 알 수 없는 시도 {report["unknown_usage"]}회')
    yield "\n" + ", ".join(f"{k} {v}회" for k, v in report["attempts"].items())
    yield "\n사용량과 시간은 중앙값 [최소, 최대] (관측 수)로 표시한다. —는 관측값이 없다는 뜻이다."
    for group, title in (("shared", "공용 게임"), ("game", "전용 게임"), ("library", "엔진 개선")):
        yield f"\n## {title}\n"
        yield "|구분|대상|성공/채점|성공률|95% 구간|토큰|명령|AI 시간(초)|제외|"
        yield "|---|---|---|---|---|---|---|---|---|"
        for field in ("engines", "kinds", "tasks"):
            for key, s in report[group][field].items():
                values = [field, key, f'{s["passed"]}/{s["n"]}', show(s["rate"]), bounds(s["interval"]),
                          *(metric(s[m]) for m in ("tokens", "commands", "command_seconds")),
                          str(sum(s["excluded"].values()))]
                yield "|" + "|".join(values) + "|"
    c = report["comparison"]
    yield "\n## 공용 게임의 짝 비교\n"
    yield f'engine − godot 평균 차이 {show(c["difference"])}, 95% 구간 [{bounds(c["interval"])}]'
    yield "\n" + (c["conclusion"] or "비교 자료 부족")
    yield "\n|과제|짝|짝 없는 관측|양쪽 성공|양쪽 실패|차이|"
    yield "|---|---|---|---|---|---|"
    for name, t in c["tasks"].items():
        yield (f'|{name}|{t["pairs"]}|{t["unpaired"]}|{t["both_passed"]}|{t["both_failed"]}|'
               f'{show(t["difference"])}|')


def save(folder, rows, *, mode="mock", stop="complete"):
    report = aggregate(rows)
    report.update(mode=mode, stop=stop, known_tokens=sum(total(r) or 0 for r in rows),
                  unknown_usage=sum(total(r) is None for r in rows))
    (folder / "summary.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n")
    (folder / "summary.md").write_text("\n".join(table(report)) + "\n")
