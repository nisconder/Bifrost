"""Score explicitly matched desktop crossover trials from perf_trace.py reports."""
import argparse
import json
import math
import random
from pathlib import Path


def quantile(values, probability):
    return sorted(values)[math.ceil(len(values) * probability) - 1]


def compare(samples, design, repetitions=4000):
    required = {"hostVersions", "models", "effort", "permissions", "promptSha256"}
    conditions = design.get("conditions", {})
    missing = sorted(key for key in required if not conditions.get(key))
    result = {"eligible": False, "clearLead": False, "groups": []}
    if missing:
        return {**result, "reason": "missing matched test conditions", "missing": missing}
    by_run = {}
    for sample in samples:
        run = sample["runId"]
        if run in by_run:
            raise ValueError("Duplicate sample in input: " + run)
        by_run[run] = sample
    rng = random.Random(13829)
    used = set()
    groups = {}
    for case in design["pairs"]:
        ids = [case[side] for side in ("candidate", "peer")]
        if len(set(ids)) != 2 or any(run in used for run in ids):
            raise ValueError("A trial cannot serve twice")
        used.update(ids)
        if any(run not in by_run for run in ids):
            return {**result, "reason": "a declared trial has no recorded observation"}
        group = (case["direction"], case["batch"])
        rows = [by_run[run] for run in ids]
        for side, row in zip(("candidate", "peer"), rows):
            if [row["tool"], row["build"]] != design[side] or (row["direction"], row["batch"]) != group:
                raise ValueError("Trial identity differs from crossover design")
            if row["surface"] != "desktop" or row["temperature"] != "hot" or row["scenario"] != "roundtrip":
                raise ValueError("Only hot original-chat round trips qualify")
            if row["outcome"] not in ("complete", "failed", "timeout"):
                return {**result, "reason": "a declared trial is pending or has no actual attempt"}
        groups.setdefault(group, []).append(rows)
    expected = {(direction, batch) for direction in ("codex-to-agy", "agy-to-codex") for batch in design["batches"]}
    for run, row in by_run.items():
        relevant = ([row["tool"], row["build"]] in (design["candidate"], design["peer"])
                    and (row["direction"], row["batch"]) in expected and row["surface"] == "desktop"
                    and row["temperature"] == "hot" and row["scenario"] == "roundtrip")
        if relevant and run not in used:
            return {**result, "reason": "a recorded trial in these batches was omitted from the crossover design"}
    if len(set(design["batches"])) != 2 or set(groups) != expected or any(len(pairs) != 25 for pairs in groups.values()):
        return {**result, "reason": "two matched batches of 25 pairs per direction are required"}
    result["eligible"] = True
    for (direction, batch), pairs in sorted(groups.items()):
        values, successes = [], [0, 0]
        for rows in pairs:
            scored = []
            for i, row in enumerate(rows):
                ok = row["outcome"] == "complete"
                successes[i] += int(ok)
                if ok and any(k not in row["spansMs"] for k in ("claimMs", "roundTripMs")):
                    raise ValueError("A successful run needs both original-chat receipts")
                elapsed = row["spansMs"]["roundTripMs"] if ok else 120000
                if not 0 < elapsed <= 120000:
                    raise ValueError("Invalid latency at the 120 second deadline")
                scored.append(elapsed)
            values.append(scored)
        def ratio(draw):
            return quantile([row[0] for row in draw], .95) / quantile([row[1] for row in draw], .95)
        point = ratio(values)
        estimates = [ratio(rng.choices(values, k=len(values))) for _ in range(repetitions)]
        ci = [quantile(estimates, .025), quantile(estimates, .975)]
        result["groups"].append(dict(direction=direction, batch=batch, pairs=len(values), successes=successes,
            scoredP95Ratio=point, pairedBootstrap95=ci,
            clearLead=successes[0] > 0 and successes[0] >= successes[1] and point <= .8 and ci[1] < 1))
    result["clearLead"] = all(g["clearLead"] for g in result["groups"])
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("design", type=Path)
    parser.add_argument("samples", nargs="+", type=Path)
    args = parser.parse_args()
    rows = [json.loads(line) for path in args.samples for line in path.read_text(encoding="utf-8-sig").splitlines() if line.strip()]
    print(json.dumps(compare(rows, json.loads(args.design.read_text(encoding="utf-8-sig"))), indent=2))
