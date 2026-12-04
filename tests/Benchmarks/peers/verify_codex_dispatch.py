"""Package or independently verify the two opposite-order Windows dispatch batches."""

import argparse
import json
import math
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile


ARMS = ("new-job", "same-job", "baseline", "candidate")
METRICS = {"prepareMs": ("startTick", "approvedTick"), "nativeMs": ("approvedTick", "nativeTick"),
           "returnMs": ("approvedTick", "returnTick"), "totalMs": ("startTick", "returnTick")}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def percentiles(values):
    ordered = sorted(values)
    return {f"p{p}": ordered[math.ceil(len(ordered) * p / 100) - 1] for p in (50, 95)}


def verify(archive):
    report, markers, turns = {}, set(), set()
    for arm in ARMS:
        hot, cold, processes, builds = [], [], [], []
        for number in (1, 2):
            base = f"{arm}/batch{number}/"
            rows, native = ([json.loads(line) for line in archive.read(base + name).splitlines()]
                            for name in ("samples.jsonl", "native.jsonl"))
            batch = json.loads(archive.read(base + "summary.json"))
            require(len(rows) == len(native) == batch["samples"] + 1 and batch["samples"] > 0, base + "sample count")
            threads, dispatches = set(), set()
            for index, (row, receipt) in enumerate(zip(rows, native)):
                where = base + str(index)
                require(row["index"] == index and row["temperature"] == ("hot" if index else "first"), where + " order")
                require(row["marker"] not in markers and row["received"] == "ACK " + row["marker"], where + " result")
                require(row["turn"] == receipt["turnId"] and row["turn"] not in turns and row["thread"] == receipt["thread"],
                        where + " native identity")
                require(row["nativeTick"] == receipt["tick"] and row["frequency"] == receipt["frequency"] > 0,
                        where + " native clock")
                for metric, (a, b) in METRICS.items():
                    elapsed = (row[b] - row[a]) * 1000 / row["frequency"]
                    require(elapsed >= 0 and abs(elapsed - row[metric]) <= 0.000501, where + " " + metric)
                if arm in ("baseline", "candidate"):
                    require(row["dispatch"] == receipt["ticket"] and row["owner"] == "worker" and
                            row["host"] == "codex" and row["completionEvent"] > 0, where + " board receipt")
                else:
                    require(receipt["mark"] == row["marker"], where + " peer prompt")
                markers.add(row["marker"])
                turns.add(row["turn"])
                threads.add(row["thread"])
                dispatches.add(row["dispatch"])
            require(len(threads) == (len(rows) if arm == "new-job" else 1), base + " thread reuse")
            require(len(dispatches) == (1 if arm == "same-job" else len(rows)), base + " ticket/job reuse")
            for metric in METRICS:
                require(percentiles([r[metric] for r in rows[1:]]) == batch[metric], base + metric)
            builds.append(batch["sha256"])
            processes.append(batch["nativeProcesses"])
            cold.append(rows[0]["totalMs"])
            hot.extend(rows[1:])
        require(builds[0] == builds[1], arm + " binary changed between batches")
        report[arm] = {"hot": len(hot), **{m: percentiles([r[m] for r in hot]) for m in METRICS},
                       "firstTotalMs": cold, "processesPerBatch": processes}
    report["verified"] = len(markers)
    report["idle"] = {name: json.loads(archive.read(f"idle/{name}.json"))["idle"] for name in ("candidate", "peer")}
    return report


def package(root, prefix, archive):
    for arm in ARMS:
        for number in (1, 2):
            batch = root / f"{prefix}{number}-{arm}"
            for name in ("samples.jsonl", "native.jsonl", "summary.json"):
                archive.write(batch / name, f"{arm}/batch{number}/{name}")
    for name in ("candidate", "peer"):
        archive.write(root / f"{prefix}-idle-{name}" / "summary.json", f"idle/{name}.json")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--pack", type=Path, help="Package the benchmark output root before verifying")
    parser.add_argument("--prefix", default="report", help="Prefix of per-batch directory names")
    args = parser.parse_args()
    if args.pack:
        with ZipFile(args.archive, "x", compression=ZIP_DEFLATED) as output:
            package(args.pack, args.prefix, output)
    with ZipFile(args.archive) as source:
        print(json.dumps(verify(source), indent=2))
