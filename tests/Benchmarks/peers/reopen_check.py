"""Exercise repeated post-completion assignment over two live MCP adapters, without using a desktop host."""
import argparse
from contextlib import ExitStack
import json
from pathlib import Path
import secrets

from mailbox_compare import compact, digest, require, start_pair


def task(key, owner, depends=()):
    return {"id": key, "assignee": owner, "instruction": "Return the test file and hash.",
            "acceptance": "Verify exact task, owner and file bytes.", "dependsOn": list(depends)}


def run(build, output, cycles):
    output = output.absolute()
    output.mkdir(parents=True, exist_ok=False)
    rows = []
    with ExitStack() as stack, (output / "cycles.jsonl").open("x", encoding="utf-8", buffering=1) as log:
        actors = start_pair("candidate", build.absolute(), output, stack)
        members = {}
        hosts = {"origin": "antigravity", "worker": "codex"}
        for role, host in hosts.items():
            joined = json.loads(actors[host].rpc.tool("project_join", {"project": "closed-project-test", "agent": role}))
            members[role] = joined["member"]

        def call(role, tool, **args):
            rpc = actors[hosts[role]].rpc
            return json.loads(rpc.tool(tool, {"member": members[role], **args}))

        def claim(role, key):
            turn = call(role, "work_next", waitSeconds=0)
            packet = turn["assignment"]
            require(turn["status"] == "work" and packet["work"]["task"]["id"] == key
                    and packet["work"]["task"]["assignee"] == role, "Wrong task or assignee")
            return packet

        def complete():
            view = call("origin", "project_context")
            turn = call("origin", "work_next", after=view["revision"], waitSeconds=0)
            require(turn["status"] == "complete", "Board did not return to complete")
            return view

        seed = task("seed", "origin")
        call("origin", "project_plan", plan="Isolated board regression", context="Two protocol clients", tasks=[seed])
        claim("origin", "seed")
        call("origin", "work_finish", taskId="seed", result="Seed accepted")
        previous = complete()["revision"]

        for index in range(1, cycles + 1):
            key = "T9" if index == 1 else f"T9-{index:02}"
            verify = "T10" if index == 1 else f"T10-{index:02}"
            data = (secrets.token_hex(16) + "\n").encode()
            artifact = output / (key + ".txt")
            try:
                for item in (task(key, "worker"), task(verify, "origin", [key])):
                    call("origin", "work_assign", task=item)
                reopened = call("origin", "project_context")
                states = {row["task"]["id"]: row["state"] for row in reopened["tasks"]}
                require(states[key] == "queued" and states[verify] == "queued", "Stale completed board")
                wait = call("origin", "work_next", after=reopened["revision"], waitSeconds=0)
                require(wait["status"] == "timeout" and not wait.get("assignment"), "T10 was claimable before T9")
                claim("worker", key)
                artifact.write_bytes(data)
                sha = digest(artifact.read_bytes())
                evidence = {"files": [{"path": str(artifact), "sha256": sha}]}
                call("worker", "work_finish", taskId=key, result=sha, evidence=evidence)
                packet = claim("origin", verify)
                upstream = packet["inputs"]
                require(len(upstream) == 1 and upstream[0]["task"]["id"] == key and upstream[0]["result"] == sha
                        and upstream[0]["evidence"]["files"] == evidence["files"], "Origin received different evidence")
                require(artifact.read_bytes() == data and digest(artifact.read_bytes()) == sha, "Final bytes differ")
                call("origin", "work_finish", taskId=verify, result="verified " + sha, evidence=evidence)
                final = complete()
                tasks = {row["task"]["id"]: row for row in final["tasks"]}
                handoffs = [h for h in final["activity"]["handoffs"] if h["taskId"] in (key, verify)]
                signed = [(h["taskId"], h["owner"], h["host"], h["tool"]) for h in handoffs]
                require(signed == [(key, "worker", "codex", "work_finish"),
                                   (verify, "origin", "antigravity", "work_finish")], "Missing or duplicate submission")
                t9, t10 = tasks[key]["timing"], tasks[verify]["timing"]
                order = [t9["ready"]["event"], t9["claimed"]["event"], t9["completed"]["event"],
                         t10["claimed"]["event"], t10["completed"]["event"]]
                require(previous < order[0] and all(a < b for a, b in zip(order, order[1:]))
                        and t10["ready"]["event"] == order[2], "Events or dependency were reordered")
                require(len(tasks) == 1 + index * 2 and all(row["state"] == "done" for row in tasks.values()),
                        "Board lost a task or reported an unfinished task as complete")
                row = {"cycle": index, "tasks": [key, verify], "events": order, "sha256": sha, "outcome": "ok"}
                previous = final["revision"]
            except Exception as error:
                log.write(compact({"cycle": index, "outcome": "failed", "error": str(error)}) + "\n")
                raise
            log.write(compact(row) + "\n")
            rows.append(row)
    summary = {"surface": "protocol", "modelCalls": 0, "sameProject": True, "sameAdapterPair": True,
               "cycles": cycles, "verified": len(rows), "tasksIncludingSeed": 1 + len(rows) * 2,
               "coreSha256": digest(build.with_name("HarnessBridge.Core.dll").read_bytes())}
    (output / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    return summary


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--build", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--cycles", type=int, default=20)
    options = parser.parse_args()
    if options.cycles < 1:
        parser.error("cycles must be positive")
    print(json.dumps(run(options.build, options.out, options.cycles)))
