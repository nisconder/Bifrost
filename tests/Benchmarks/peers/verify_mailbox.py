"""Recalculate a completed mailbox benchmark from its raw samples, with optional on-disk checks."""
import argparse
from collections import defaultdict
import hashlib
import json
import math
from pathlib import Path


def check(condition, message):
    if not condition:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def verify(directory, files=False):
    def read(name):
        return json.loads((directory / name).read_bytes())

    manifest, summary = read("manifest.json"), read("summary.json")
    check(manifest["surface"] == summary["surface"] == "protocol" and
          manifest["modelCalls"] == summary["modelCalls"] == 0, "Unexpected measurement surface")
    check(not summary["errors"], "Run contains an incomplete product block")
    routes = ("baseline", "candidate", "nexus", "intercom")
    directions = ("codex-to-agy", "agy-to-codex")
    batches = ("A", "B")
    warm, hot = manifest["warmupPerDirectionPerBatch"], manifest["measuredPerDirectionPerBatch"]
    check(warm >= 0 and hot > 0 and manifest["bytesPerFile"] == 1024, "Unexpected benchmark design")
    check(manifest["directions"] == list(directions) and manifest["orders"] == {
        "A": list(routes), "B": list(reversed(routes))}, "Unexpected route order")
    expected = {f'{manifest["seed"]}/{batch}/{i}/{direction}': (batch, direction, i < warm)
                for batch in batches for i in range(warm + hot) for direction in directions}
    seen = defaultdict(set)
    identifiers = defaultdict(set)
    timings = defaultdict(list)
    warmups = 0
    for line in (directory / "samples.jsonl").read_text(encoding="utf-8").splitlines():
        sample = json.loads(line)
        pair, route = sample["pair"], sample["route"]
        check(pair in expected and route in routes and route not in seen[pair], f"Unexpected or duplicate {pair}/{route}")
        batch, direction, is_warm = expected[pair]
        check(sample["surface"] == "protocol" and sample["outcome"] == "ok" and
              (sample["batch"], sample["direction"], sample["warmup"]) == (batch, direction, is_warm),
              f"Unexpected treatment or result in {pair}")
        key = sample["requestId"]
        check(key and key not in identifiers[batch, route], f"Repeated request ID in {batch}/{route}")
        identifiers[batch, route].add(key)
        seen[pair].add(route)
        token = sha(pair.encode())[:20]
        payload = (token + "\n").encode()
        unit = "协作回传\n".encode()
        while len(payload) + len(unit) <= 1024:
            payload += unit
        payload = payload.ljust(1024, b".")
        transformed = payload.replace(b"\n", b"|")
        check((sample["inputSha256"], sample["outputSha256"]) == (sha(payload), sha(transformed)),
              f"File hashes did not match the seeded bytes for {pair}/{route}")
        check((sample["requestBytes"], sample["replyBytes"]) == (110, 111), "Unexpected message sizes")
        if files:
            location = directory / batch / route / "artifacts"
            check((location / (token + ".in")).read_bytes() == payload and
                  (location / (token + ".out")).read_bytes() == transformed, f"Disk bytes differ for {pair}/{route}")
        phases = ("sendStart", "sent", "inbox", "fileReady", "replied", "verified")
        times = [sample["ticksNs"][name] for name in phases]
        check(all(a < b for a, b in zip(times, times[1:])), f"Phase order differs in {pair}")
        elapsed = (times[-1] - times[0]) / 1_000_000
        check(elapsed == sample["roundTripMs"], f"Duration differs in {pair}")
        if is_warm:
            warmups += 1
        else:
            timings[route, direction, batch].append(elapsed)
    check(set(seen) == set(expected) and all(len(group) == len(routes) for group in seen.values()),
          "At least one matching input is missing a route")

    def compare(values, reported):
        values = sorted(values)
        n = len(values)
        check(reported == {"planned": n, "attempted": n, "verified": n, "failed": 0, "notRun": 0,
                           "verifiedP50Ms": values[math.ceil(n * .50) - 1],
                           "verifiedP95Ms": values[math.ceil(n * .95) - 1], "maxVerifiedMs": values[-1]},
              "Aggregate differs from raw monotonic timestamps")

    for route in routes:
        for direction in directions:
            combined = []
            for batch in batches:
                subset = timings[route, direction, batch]
                compare(subset, summary["batches"][route][direction][batch])
                combined.extend(subset)
            compare(combined, summary["groups"][route][direction])
    return {"surface": "protocol", "nexusMode": manifest.get("nexusMode", "stdio"),
            "measured": sum(map(len, timings.values())), "warmups": warmups, "routesPerInput": len(routes),
            "matchedInputsIncludingWarmups": len(seen), "verifiedFilePairsOnDisk": len(seen) * len(routes) if files else 0,
            "recomputedHashesAndPhaseTimes": True, "recomputedBatchAndPooledPercentiles": True}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--files", action="store_true", help="Also verify the original per-route .in/.out files on disk")
    args = parser.parse_args()
    print(json.dumps(verify(args.directory, files=args.files), indent=2))
