"""Predeclared descriptive statistics for the independent M0 task sets."""
from collections import Counter, defaultdict
import json
from math import exp, isfinite, log1p, sqrt
import random
from statistics import fmean, mean, median

from fixtures import LIBRARY, MAKE, TASKS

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


# All token and time ratios refer to the same direction: engine / godot.
METRICS = ("tokens", "uncached_tokens", "command_seconds")
EXCLUSIONS = {
    "unpaired": "짝 없음", "timeout": "시간 초과", "failed": "오답",
    "tokens_unknown": "토큰 미확인", "tokens_nonpositive": "토큰 0 이하",
    "cache_unknown": "캐시 미확인", "uncached_nonpositive": "캐시 제외 0 이하",
    "time_unknown": "시간 미확인", "time_nonpositive": "시간 0 이하",
}


MAKE_METRICS = ("tokens", "uncached_tokens", "output", "commands", "command_seconds")


def collect_ratios(pair, logs, excluded, sums=None):
    if len(pair) != 2:
        excluded["unpaired"] += 1
        return
    rows = (pair["engine"], pair["godot"])
    if any(r["reason"] != "passed" for r in rows):
        excluded["timeout" if any(r["reason"] == "timeout" for r in rows) else "failed"] += 1
        return

    def record(name, values, missing, nonpositive):
        if any(v is None or not isfinite(v) for v in values):
            excluded[missing] += 1
        elif min(values) <= 0:
            excluded[nonpositive] += 1
        else:
            left, right = values
            # Compute reciprocal logs with the same magnitude and opposite signs.
            # Otherwise log(10) + log(0.1) can spuriously put the interval above 1.
            magnitude = log1p(abs(left - right) / min(left, right))
            logs[name].append(magnitude if left >= right else -magnitude)
            if sums is not None:
                sums[name][0] += left
                sums[name][1] += right
            return True
        return False

    totals = [total(r) for r in rows]
    if not record("tokens", totals, "tokens_unknown", "tokens_nonpositive"):
        return
    # Missing auxiliary observations cannot change the primary sample.
    net = []
    for r, count in zip(rows, totals):
        tokens = r["tokens"]
        cached = tokens.get("cache")
        net.append(count - cached if cached is not None and 0 <= cached <= tokens["input"] else None)
    record("uncached_tokens", net, "cache_unknown", "uncached_nonpositive")
    record("command_seconds", [r.get("command_seconds") for r in rows], "time_unknown", "time_nonpositive")
    if "output" in logs:
        record("output", [r["tokens"]["output"] for r in rows], "output_unknown", "output_nonpositive")
        record("commands", [r.get("commands") for r in rows], "commands_unknown", "commands_nonpositive")


def ratio_stats(groups):
    # Resample tasks, not individual attempts. Unequal repeat counts do not reweight a task.
    values = [fmean(group) for group in groups if group]
    result = dict(pairs=sum(map(len, groups)), task_count=len(values), ratio=None, interval=None)
    if not values:
        return result
    result["ratio"] = exp(fmean(values))
    if len(values) == 1:
        result["interval"] = [result["ratio"]] * 2
    else:
        rng = random.Random(20261224)
        samples = sorted(fmean(rng.choices(values, k=len(values))) for _ in range(10000))
        result["interval"] = [exp(samples[i]) for i in (249, 9749)]
    return result


def paired_ratios(rows):
    pairs = defaultdict(dict)
    for row in rows:
        if row["task"] in SHARED and row["reason"] in VALID:
            pairs[row["task"], row["repeat"]][row["engine"]] = row
    logs = {task: {name: [] for name in METRICS} for task in SHARED}
    excluded = {task: Counter() for task in SHARED}
    for (task, _), pair in pairs.items():
        collect_ratios(pair, logs[task], excluded[task])

    def summarize(tasks):
        return {name: ratio_stats([logs[t][name] for t in tasks]) for name in METRICS}

    kinds = defaultdict(list)
    for task in SHARED:
        kinds[KIND[task]].append(task)
    return dict(overall=summarize(SHARED),
                kinds={kind: summarize(tasks) for kind, tasks in kinds.items()},
                tasks={t: dict(summarize([t]), excluded=dict(excluded[t])) for t in SHARED})


def verdict(success, tokens):
    tasks = success["tasks"].values()
    if any(t["pairs"] < 3 or t["unpaired"] for t in tasks) or sum(t["both_passed"] > 0 for t in tasks) < 6:
        return "판정 보류"
    interval = tokens["interval"]
    if success["conclusion"] == "godot 우세" or (interval and interval[0] > 1):
        return "기준 미달"
    if success["difference"] >= 0 and interval and interval[1] < 1:
        return "기준 충족"
    return "구분되지 않음"


def completion(rows):
    """Only adapter-confirmed turns with an actual grade form the denominator."""
    reasons = Counter(r["reason"] for r in rows)
    excluded = Counter()
    seen = set()
    wrong = graded = finished = retries = 0
    known = True
    for r in rows:
        key = r.get("id")
        if key is None and {"task", "engine", "repeat"} <= r.keys():
            key = (r["task"], r["engine"], r["repeat"])
        if key is not None:
            retries += key in seen
            seen.add(key)
        done = r.get("command_completed")
        if type(done) is not bool:
            known = False
        if done is True:
            finished += 1
            if r["reason"] in ("passed", "incorrect"):
                graded += 1
                wrong += r["reason"] == "incorrect"
                continue
        excluded[r["reason"] if r["reason"] not in ("passed", "incorrect")
                 else "unconfirmed"] += 1
    return dict(started=len(rows), completed=finished if known else None,
                **{k: reasons[k] for k in ("passed", "incorrect", "timeout", "service_error",
                                          "grader_error", "interrupted", "quota", "running")},
                retries=retries, numerator=wrong, denominator=graded, excluded=dict(excluded),
                wrong_rate=wrong / graded if graded and known else None)


def creation(rows):
    tasks = {}
    for name in MAKE:
        subset = [r for r in rows if r["task"] == name]
        if not subset:
            continue
        data = tasks[name] = {}
        pairs = defaultdict(dict)
        for engine in ("engine", "godot"):
            part = [r for r in subset if r["engine"] == engine]
            scores = []
            for r in part:
                if r["reason"] in VALID:
                    pairs[r["repeat"]][engine] = r
                if r["reason"] in ("passed", "incorrect") and r.get("items_total"):
                    scores.append(r["items_passed"] / r["items_total"])
            data[engine] = dict(stats(part), completion=completion(part),
                                items=fmean(scores) if scores else None, item_attempts=len(scores))
        logs = {k: [] for k in MAKE_METRICS}
        sums = {k: [0, 0] for k in MAKE_METRICS}
        excluded = Counter()
        for pair in pairs.values():
            collect_ratios(pair, logs, excluded, sums)
        data["sums"] = sums
        data.update({k: ratio_stats([v]) for k, v in logs.items()}, excluded=dict(excluded))
    return tasks


def aggregate(rows):
    report = {"comparison": comparison(rows), "attempts": dict(Counter(r["reason"] for r in rows))}
    report["ratios"] = paired_ratios(rows)
    report["verdict"] = verdict(report["comparison"], report["ratios"]["overall"]["tokens"])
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
    if any(r["task"] in MAKE for r in rows):
        report["make"] = creation(rows)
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

    ratios = report["ratios"]
    yield "\n## 공용 과제의 사용량과 최종 판정\n"
    yield f'**{report["verdict"]}**\n'
    yield "주 지표는 입력과 출력의 합이다. 캐시 제외 토큰과 AI 실행 시간은 보조 지표다."
    yield "자동 측정에서 사람 개입은 양쪽 모두 0회이므로 판정에서 제외한다.\n"
    yield "비율은 engine / godot이며 각 칸에 비율 [95% 구간] (과제 수/짝 수)를 표시한다.\n"
    yield "|구분|대상|입력 + 출력|캐시 제외 토큰|AI 실행 시간|"
    yield "|---|---|---|---|---|"

    def ratio_number(value):
        # Do not round a strict upper/lower bound to the decision threshold.
        short = f"{value:.6g}"
        return str(value) if short == "1" and value != 1 else short

    def ratio_cell(m):
        if not m["pairs"]:
            return "— (0/0)"
        lo, hi = map(ratio_number, m["interval"])
        return f'{ratio_number(m["ratio"])} [{lo}, {hi}] ({m["task_count"]}/{m["pairs"]})'

    for label, groups in (("전체", {"공용": ratios["overall"]}), ("종류", ratios["kinds"]),
                          ("과제", ratios["tasks"])):
        for name, group in groups.items():
            cells = [label, name, *(ratio_cell(group[key]) for key in METRICS)]
            yield "|" + "|".join(cells) + "|"

    yield "\n### 비율에서 제외한 짝\n"
    yield "캐시·시간 관련 사유는 해당 보조 지표에서만 추가로 제외한 수다.\n"
    yield "|과제|" + "|".join(EXCLUSIONS.values()) + "|"
    yield "|---|" + "---|" * len(EXCLUSIONS)
    for name, group in ratios["tasks"].items():
        counts = [str(group["excluded"].get(key, 0)) for key in EXCLUSIONS]
        yield "|" + "|".join([name, *counts]) + "|"


    if "make" in report:
        yield "\n## 새 게임 제작 과제별 관측값"
        yield "\n두 엔진 모두 M0보다 많은 문서를 제공했다. 과제 간 우열은 판정하지 않는다."
        yield "\n화면은 확인하지 못함. 두 환경에서 같은 방식으로 창을 캡처할 수 없다."
        yield "\n주 지표는 입력+출력이다. 토큰 비율로 결제 비용이나 모델의 능력 차이를 판단할 수 없다."
        yield "실제로 처리한 모델 이름은 기록에서 확인하지 못했다."
        yield ("\n양쪽 모두 합격한 짝의 자체 엔진/Godot 비율이다. 과제별로 반복의 기하평균을 냈고, "
               "합계는 지표마다 유효한 짝의 자체 엔진 합을 Godot 합으로 나눴다. "
               "입력+출력 누락 또는 0 이하는 모든 지표에서, 보조 지표 누락 또는 0 이하는 해당 열에서 제외했다.\n")
        yield "|과제|입력+출력|캐시 제외|출력|명령 수|AI 실행 시간|"
        yield "|---|---:|---:|---:|---:|---:|"

        def usage_row(label, ratios):
            return "|" + "|".join([label, *("—" if r is None else f"{r:.2f}" for r in ratios)]) + "|"

        tasks = report["make"]
        for task, values in tasks.items():
            yield usage_row(task, (values[k]["ratio"] for k in MAKE_METRICS))

        def total_ratio(key):
            left, right = zip(*(values["sums"][key] for values in tasks.values()))
            return sum(left) / sum(right) if sum(right) else None

        yield usage_row("합계", map(total_ratio, MAKE_METRICS))
        for task, values in tasks.items():
            yield f"\n### {task}"
            for engine in ("engine", "godot"):
                v = values[engine]
                yield (f'\n- {engine} 합격 {v["passed"]}/{v["n"]}, 항목 비율 {show(v["items"])}, '
                       f'명령 시간(초) {metric(v["command_seconds"])}')
            for k, unit in (("tokens", "토큰"), ("command_seconds", "시간")):
                value = values[k]["ratio"]
                direction = ("미확인" if value is None else "같음" if value == 1 else
                             "우리 쪽이 작음" if value < 1 else "고도 쪽이 작음")
                yield f'\n- {unit} 우리/고도 {show(value)} ({values[k]["pairs"]}쌍, {direction})'
        yield "\n정상 종료 후 오답률 및 제외 사유는 [시도 집계](completion.md)에 있다."


def completion_table(rows):
    groups = {"전체": rows}
    for row in rows:
        groups.setdefault(row["task"] + "/" + row["engine"], []).append(row)
    lines = ["# 정상 종료 후 오답률", "",
             "|구분|시작|정상 종료|합격|오답|시간 초과|서비스 오류|채점 오류|중단|재시도|오답률|제외 사유와 건수|",
             "|---|---|---|---|---|---|---|---|---|---|---|---|"]
    summary = {}
    for group, part in groups.items():
        c = summary[group] = completion(part)
        columns = [group] + [str(c[k]) if c[k] is not None else "미확인"
                             for k in ("started", "completed", "passed", "incorrect", "timeout",
                                       "service_error", "grader_error", "interrupted", "retries")]
        columns.append("미확인" if c["wrong_rate"] is None else
                       f'{c["numerator"]}/{c["denominator"]} ({c["wrong_rate"]:.1%})')
        columns.append(", ".join(f"{k} {n}" for k, n in sorted(c["excluded"].items())) or "—")
        lines.append("|" + "|".join(columns) + "|")
    return summary, "\n".join(lines) + "\n"


def save(folder, rows, *, mode="mock", stop="complete"):
    counts, rendered = completion_table(rows)
    (folder / "completion.json").write_text(json.dumps(counts, ensure_ascii=False, indent=2) + "\n")
    (folder / "completion.md").write_text(rendered)
    report = aggregate(rows)
    report.update(mode=mode, stop=stop, known_tokens=sum(total(r) or 0 for r in rows),
                  unknown_usage=sum(total(r) is None for r in rows))
    (folder / "summary.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n")
    (folder / "summary.md").write_text("\n".join(table(report)) + "\n")
