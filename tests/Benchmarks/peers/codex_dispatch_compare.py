"""Windows native Codex dispatch benchmark. Both products use the same zero-inference RPC fixture."""

import argparse
from contextlib import ExitStack, closing
import ctypes
from datetime import datetime, timezone
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess
import time
import uuid

from peer_bench import StdioMcpClient


def counter(api="QueryPerformanceCounter"):
    result = ctypes.c_longlong()
    if not getattr(ctypes.windll.kernel32, api)(ctypes.byref(result)):
        raise OSError(api)
    return result.value


def get_receipt(path, index):
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        try:
            with path.open(encoding="utf-8") as stream:
                for position, line in enumerate(stream):
                    if position == index:
                        return json.loads(line)
        except (FileNotFoundError, json.JSONDecodeError, PermissionError):
            pass
        time.sleep(.003)
    raise TimeoutError(f"Missing native turn {index} in {path}")


def open_client(stack, command, env, cwd):
    client = stack.enter_context(closing(StdioMcpClient(command, env, cwd)))
    client.call("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                               "clientInfo": {"name": "dispatch-benchmark", "version": "1"}})
    client.notify("notifications/initialized")
    return client


def start_sidecar(stack, exe, root, env):
    proc = subprocess.Popen([exe, "--antigravity-sidecar", "--data", str(root)], env=env,
                            stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL)
    def stop():
        if proc.poll() is None:
            proc.terminate()
        proc.wait(timeout=10)
    stack.callback(stop)
    db = root / "dispatch-from-antigravity.sqlite"
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        if proc.poll() is not None:
            raise RuntimeError("Benchmark sidecar exited before ready")
        if db.is_file():
            try:
                with closing(sqlite3.connect(db.as_uri() + "?mode=ro", uri=True)) as con:
                    if con.execute("SELECT beat FROM sidecar WHERE id=1").fetchone():
                        return
            except sqlite3.OperationalError:
                pass
        time.sleep(.02)
    raise TimeoutError("No sidecar heartbeat")


def run(args):
    root = args.output.resolve()
    root.mkdir(parents=True, exist_ok=False)
    workspace = root / "workspace"
    subprocess.run(["git", "init", "-q", str(workspace)], check=True)
    subprocess.run(["git", "-C", str(workspace), "-c", "user.name=Benchmark", "-c",
                    "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false", "-c",
                    f"core.hooksPath={root / 'no-hooks'}", "commit", "-qm", "fixture", "--allow-empty"], check=True)
    chat, session = str(uuid.uuid4()), str(uuid.uuid4())
    (root / "fixture.json").write_text(json.dumps(dict(benchmark=True, folder=str(workspace), chat=chat,
                                                       dedicated=str(uuid.uuid4()))), encoding="utf-8")
    shim = root / "shims"
    shim.mkdir()
    (shim / "agentapi.cmd").write_text("@exit /b 1\r\n", encoding="ascii")
    binary = str(args.fixture.resolve(strict=True))
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("ANTIGRAVITY_")}
    env.pop("CODEX_THREAD_ID", None)
    env.update(CODEX_BINARY_PATH=binary, HARNESSBRIDGE_CODEX_CLI=binary, HB_TEST_CODEX=str(root))
    data = root / "data"
    data.mkdir()
    timings, tickets, threads, jobs, turns = [], set(), set(), set(), set()
    frequency = counter("QueryPerformanceFrequency")
    peer = args.peer is not None
    recorded_at = datetime.now(timezone.utc).isoformat()
    idle = None
    with ExitStack() as stack, (root / "samples.jsonl").open("w", encoding="utf-8") as log:
        if peer:
            node = shutil.which("node")
            if not node:
                raise RuntimeError("Node.js required for agy-whip-codex")
            server = args.peer.resolve(strict=True) / "src" / "server.mjs"
            lead = open_client(stack, [node, str(server), "--data-dir", str(data)], env, workspace)
        else:
            exe = str(args.bifrost.resolve(strict=True))
            env["PATH"] = str(shim)
            start_sidecar(stack, exe, data, env)
            lead = open_client(stack, [exe, "--side", "antigravity", "--data", str(data)], env, workspace)
            worker = open_client(stack, [exe, "--side", "codex", "--data", str(data)],
                                 {**env, "CODEX_THREAD_ID": chat}, workspace)
        for i in range(args.count + 1):
            mark = "HBMARK-" + uuid.uuid4().hex
            start = counter()
            if peer:
                approved = start
                if args.followup and i:
                    reply = lead.tool("codex_whip", dict(session_id=session, job_id=job_id, prompt=mark, wait_seconds=15))
                else:
                    reply = lead.tool("codex_dispatch", dict(session_id=session, cwd=str(workspace), prompt=mark,
                                      model="fixture-model", reasoning_effort="medium", sandbox="read-only", wait_seconds=15))
                returned = counter()
                receipt = get_receipt(root / "native.jsonl", i)
                job = re.search(r"cx_[0-9a-f]{24}", reply)
                if not job or receipt["mark"] != mark or "ACK " + mark not in reply:
                    raise AssertionError(f"Missing peer return for {mark}: {reply[:1200]}")
                reused = args.followup and i > 0
                if (job[0] in jobs) != reused or (receipt["thread"] in threads) != reused:
                    raise AssertionError("Incorrect peer job or thread")
                job_id = job[0]
                jobs.add(job_id)
                threads.add(receipt["thread"])
                persisted = json.loads((data / "jobs.json").read_text(encoding="utf-8"))
                record = next(j for j in persisted if j["jobId"] == job_id)
                received = record["lastResponse"]
                if record["status"] != "completed" or record["threadId"] != receipt["thread"] or received != "ACK " + mark:
                    raise AssertionError("Peer terminal record did not match the native turn and returned marker")
            else:
                task = dict(id="proof", assignee="worker", instruction=mark, acceptance="Return ACK and the marker")
                plan = json.loads(lead.tool("plan_draft", dict(project="bench", workspace=str(workspace),
                                  plan="Return marker", context="Isolated fixture", tasks=[task],
                                  targets=[dict(agent="worker", conversationId=chat, host="codex")])))
                approved = counter()
                run = json.loads(lead.tool("plan_execute", dict(draftId=plan["draftId"], revision=plan["revision"])))
                receipt = get_receipt(root / "native.jsonl", i)
                ticket = receipt["ticket"]
                if not ticket or ticket in tickets or receipt["thread"] != chat:
                    raise AssertionError("Wrong target or duplicate ticket")
                tickets.add(ticket)
                member = json.loads(worker.tool("work_start", dict(ticket=ticket)))["member"]
                claim = json.loads(worker.tool("work_next", dict(member=member, waitSeconds=0)))["assignment"]
                assigned = claim["work"]["task"]
                if assigned["id"] != "proof" or assigned["instruction"] != mark:
                    raise AssertionError("Incorrect task received")
                worker.tool("work_finish", dict(member=member, taskId="proof", result="ACK " + assigned["instruction"]))
                status = json.loads(lead.tool("plan_status", dict(draftId=plan["draftId"])))
                returned = counter()
                author = status["originalHandoff"]["tasks"][0]
                received = status["tasks"][0]["result"]
                if (not run["member"] or received != "ACK " + mark or
                        status["state"] != "complete" or author["submittedFrom"] != "codex" or
                        author["submittedBy"] != "worker" or not author["completionEvent"]):
                    raise AssertionError("Incorrect original author or return")
            tick = receipt["tick"]
            if receipt["turnId"] in turns:
                raise AssertionError("Duplicate native turn")
            turns.add(receipt["turnId"])
            if receipt["frequency"] != frequency or not start <= approved <= tick <= returned:
                raise AssertionError("Incompatible or out-of-order timestamps")
            def ms(t):
                return round(t * 1000 / frequency, 3)
            row = dict(index=i, temperature="first" if i == 0 else "hot", marker=mark, received=received, thread=receipt["thread"],
                       turn=receipt["turnId"], dispatch=job_id if peer else ticket, frequency=frequency,
                       startTick=start, approvedTick=approved, nativeTick=tick, returnTick=returned, prepareMs=ms(approved-start),
                       nativeMs=ms(tick-approved), returnMs=ms(returned-approved), totalMs=ms(returned-start))
            if not peer:
                row.update(owner=author["submittedBy"], host=author["submittedFrom"], completionEvent=author["completionEvent"])
            log.write(json.dumps(row) + "\n")
            log.flush()
            if i:
                timings.append(row)
        if len((root / "native.jsonl").read_text(encoding="utf-8").splitlines()) != args.count+1:
            raise AssertionError("Unexpected extra native dispatch")
        if args.idle_seconds:
            def live_native():
                return sum(not (root / name.name.replace("init-", "exit-", 1)).exists() for name in root.glob("init-*"))
            before = live_native()
            time.sleep(args.idle_seconds)
            idle = dict(seconds=args.idle_seconds, nativeAtStart=before, nativeAtEnd=live_native())
            print(json.dumps(idle))
    summary = dict(samples=len(timings), nativeProcesses=len(list(root.glob("init-*"))))
    for name in ("prepareMs", "nativeMs", "returnMs", "totalMs"):
        values = sorted(row[name] for row in timings)
        summary[name] = {f"p{p}": values[math.ceil(len(values)*p/100)-1] for p in (50, 95)}
    files = [Path(binary).with_suffix(".dll")]
    files += [server] if peer else [Path(exe).with_suffix(".dll"), Path(exe).with_name("HarnessBridge.Core.dll")]
    summary.update(recordedAt=recorded_at, idle=idle, sha256={f.name: hashlib.sha256(f.read_bytes()).hexdigest() for f in files})
    (root / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(json.dumps(summary))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    target = parser.add_mutually_exclusive_group(required=True)
    target.add_argument("--peer", type=Path, help="Extracted agy-whip-codex release root")
    target.add_argument("--bifrost", type=Path, help="Release HarnessBridge.Mcp.exe")
    parser.add_argument("--fixture", type=Path, required=True, help="Release HarnessBridge.Checks.exe")
    parser.add_argument("--output", type=Path, required=True, help="New isolated directory")
    parser.add_argument("--count", type=int, default=25, help="Hot samples, plus one cold sample")
    parser.add_argument("--followup", action="store_true", help="Measure codex_whip on the original peer job's thread")
    parser.add_argument("--idle-seconds", type=int, default=0, help="Observe native processes after the last return")
    options = parser.parse_args()
    if options.count < 1:
        parser.error("count must be positive")
    if options.followup and not options.peer:
        parser.error("--followup requires --peer")
    run(options)
