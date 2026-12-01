"""Check the three-build, counterbalanced queue fixture archive and recalculate its percentiles."""
import argparse
from collections import defaultdict
import json
import math
import re
from zipfile import ZipFile


def check(condition, message):
    if not condition:
        raise ValueError(message)


def stats(rows):
    result = {}
    for name in ("dispatch", "hostAck"):
        values = sorted(row[name + "Ms"] for row in rows)
        for pct in (50, 95):
            result[f"{name}P{pct}Ms"] = values[math.ceil(pct * len(values) / 100) - 1]
    return result


def verify(archive):
    with ZipFile(archive) as bundle:
        check(sorted(bundle.namelist()) == ["cells.jsonl", "manifest.json", "samples.jsonl"],
              "Expected a manifest, cell summaries and raw samples")
        manifest = json.loads(bundle.read("manifest.json"))
        cells = [json.loads(line) for line in bundle.read("cells.jsonl").splitlines()]
        samples = [json.loads(line) for line in bundle.read("samples.jsonl").splitlines()]

    builds = ("release", "previous", "fixed")
    directions = ("codex", "antigravity")
    order_a = [(direction, build) for direction in directions for build in builds]
    sequence = [("A", *cell) for cell in order_a] + [("B", *cell) for cell in reversed(order_a)]
    check(manifest["surface"] == "fixture" and set(manifest["builds"]) == set(builds),
          "Unexpected surface or build selection")
    for binary in manifest["builds"].values():
        check(set(binary) == {"core", "driver", "mcp"} and
              all(re.fullmatch(r"[0-9a-f]{64}", digest) for digest in binary.values()),
              "Incomplete build fingerprint")
    check(manifest["sequence"] == [list(key) for key in sequence], "Unexpected batch order")
    hot = manifest["rounds"]
    check(hot > 0 and manifest["warmupPerCell"] == 1, "Unexpected fixture design")
    check(len(cells) == len(sequence) and len(samples) == (hot + 1) * len(cells), "Incomplete run")
    groups = defaultdict(list)
    run_ids = set()
    for position, (key, summary) in enumerate(zip(sequence, cells)):
        batch, origin, build = key
        target = next(host for host in directions if host != origin)
        start = position * (hot + 1)
        block = samples[start:start + hot + 1]
        for index, row in enumerate(block):
            check((row["batch"], row["origin"], row["build"]) == key and row["target"] == target
                  and row["index"] == index and row["surface"] == "fixture", f"Wrong sample in {key}")
            check(row["temperature"] == ("hot" if index else "first") and row["targetMark"] is None
                  and row["sourceReceived"] is None, f"Unexpected sample class in {key}")
            check(re.fullmatch(r"[a-f0-9]{32}", row["runId"]) and row["runId"] not in run_ids,
                  f"Invalid or repeated run ID in {key}")
            run_ids.add(row["runId"])
            ready, published, claimed, ack = (row[k] for k in (
                "readyTick", "publishReturnedTick", "dispatchObservedTick", "hostAckObservedTick"))
            check(0 < ready <= published <= claimed <= ack and row["frequency"] > 0,
                  f"Invalid monotonic timestamps in {key}")
            for field, tick in (("dispatchMs", claimed), ("hostAckMs", ack)):
                calc = (tick - ready) * 1000 / row["frequency"]
                check(abs(calc - row[field]) <= 0.00011, f"Incorrect {field} in {key}")
        check((summary["batch"], summary["origin"], summary["build"]) == key and
              summary["target"] == target and summary["surface"] == "fixture" and
              summary["samples"] == hot and summary["warmup"] == 1, f"Wrong summary for {key}")
        for name, value in stats(block[1:]).items():
            check(abs(summary[name] - value) <= 0.00051, f"Incorrect {name} in {key}")
        groups[origin, build].extend(block[1:])
    results = {}
    for origin in directions:
        results[origin] = {}
        for build in builds:
            measured = groups[origin, build]
            percentiles = {name: round(value, 3) for name, value in stats(measured).items()}
            results[origin][build] = {"measured": len(measured), **percentiles}
    return {"surface": "fixture", "measured": hot * len(cells),
            "warmups": len(cells), "directions": results}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive")
    print(json.dumps(verify(parser.parse_args().archive), indent=2))
