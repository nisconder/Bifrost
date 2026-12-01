"""Measure a normal project_send while an independent SQLite connection briefly holds the writer lock."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing
import hashlib
import json
import math
import os
from pathlib import Path
import sqlite3
import threading
import time

from peer_bench import StdioMcpClient


def run(adapter, output):
    output.mkdir(parents=True, exist_ok=False)
    command = [str(adapter), "--side", "codex", "--data", str(output)]
    rows = []
    with closing(StdioMcpClient(command, os.environ.copy(), output, timeout=10)) as rpc:
        rpc.call("initialize", {"protocolVersion": "2025-03-26", "capabilities": {},
                 "clientInfo": {"name": "sqlite-contention-fixture", "version": "1"}})
        rpc.notify("notifications/initialized")
        member = json.loads(rpc.tool("project_join", {"project": "sqlite-contention-fixture", "agent": "probe"}))["member"]
        rpc.tool("project_plan", {"member": member, "plan": "Write fixture notes", "context": "Private timing fixture",
                 "tasks": [{"id": "note", "assignee": "probe", "instruction": "Keep the fixture open",
                            "acceptance": "Notes have unique keys"}]})
        board, = (output / "projects").glob("*/project.sqlite")
        with closing(sqlite3.connect(board, isolation_level=None)) as db, ThreadPoolExecutor(max_workers=1) as pool:
            def post(index, started):
                start = time.perf_counter_ns()
                started.set()
                reply = json.loads(rpc.tool("project_send", {"member": member, "key": f"m{index}", "text": f"sample-{index}"}))
                return start, time.perf_counter_ns(), reply["sequence"]

            for index, hold in enumerate([0, 25, 75] * 12):
                started = threading.Event()
                released = None
                if hold:
                    db.execute("BEGIN IMMEDIATE")
                try:
                    pending = pool.submit(post, index, started)
                    if not started.wait(2):
                        raise TimeoutError("Fixture producer failed to start")
                    if hold:
                        time.sleep(hold / 1000)
                finally:
                    if hold:
                        db.commit()
                        released = time.perf_counter_ns()
                start, end, seq = pending.result(timeout=10)
                saved = db.execute("SELECT body FROM events WHERE seq=? AND kind='note'", (seq,)).fetchone()
                if saved != (f"sample-{index}",):
                    raise ValueError(f"Missing or incorrect note at index {index}")
                rows.append({"index": index, "holdMs": hold, "elapsedMs": round((end - start) / 1e6, 4),
                             "releaseAfterStartMs": None if released is None else round((released - start) / 1e6, 4)})
    summary = {}
    for hold in (0, 25, 75):
        hot = sorted(row["elapsedMs"] for row in rows[3:] if row["holdMs"] == hold)
        summary[str(hold)] = {"samples": len(hot), "p50Ms": hot[math.ceil(.50 * len(hot)) - 1],
                              "p95Ms": hot[math.ceil(.95 * len(hot)) - 1]}
    result = {"surface": "isolated-stdio-project-write", "warmups": 3, "summary": summary, "rows": rows,
              "coreSha256": hashlib.sha256(adapter.with_name("HarnessBridge.Core.dll").read_bytes()).hexdigest()}
    (output / "lock-samples.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    return summary


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--adapter", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(run(args.adapter.absolute(), args.out.absolute()), indent=2))
