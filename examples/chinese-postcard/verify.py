import hashlib
import json
from pathlib import Path


ROOT = Path(__file__).resolve().parent


def require(condition, message):
    if not condition:
        raise ValueError(message)


def checked_file(record, name):
    require(record["path"] == name, f"Unexpected artifact name for {name}")
    data = (ROOT / name).read_bytes()
    require(len(data) == record["bytes"], f"Byte count differs for {name}")
    require(hashlib.sha256(data).hexdigest() == record["sha256"], f"SHA-256 differs for {name}")
    return data


def check_run(run, owners):
    require(run["state"] == "complete" and run["allSubmittedByOwners"], "Incomplete run")
    require(run["deliveryMode"] == "native_chat", "Unexpected delivery mode")
    steps = run["nativeCallSteps"]
    require(0 < steps["work_start"] < steps["work_finish"], "Invalid native call order")
    if "work_next" in steps:
        require(steps["work_start"] < steps["work_next"] < steps["work_finish"], "Invalid work_next step")
    tasks = run["tasks"]
    require([t["taskId"] for t in tasks] == list(owners), "Original task list differs")
    previous = 0
    for task in tasks:
        owner = owners[task["taskId"]]
        require(task["owner"] == task["submittedBy"] == task["submittedFrom"] == owner,
                f"Owner differs for {task['taskId']}")
        timing = task["timing"]
        ready, claimed, completed = (timing[stage]["event"] for stage in ("ready", "claimed", "completed"))
        require(previous <= ready < claimed < completed == task["completionEvent"],
                f"Invalid handoff order for {task['taskId']}")
        previous = completed


def verify():
    report = json.loads((ROOT / "evidence.json").read_text(encoding="utf-8"))
    plan = json.loads((ROOT / "plan.json").read_text(encoding="utf-8"))
    first, repeat = report["runs"]
    require((first["case"], repeat["case"]) == ("original", "reuse"), "Missing acceptance run")
    inputs = checked_file(first["input"], "request.txt")
    receipt = checked_file(first["artifact"], "receipt.txt")
    marker, phrase, end = inputs.decode("utf-8").split("\n")
    require(marker and phrase and not end and not marker.startswith("\ufeff") and b"\r" not in inputs,
            "Expected two UTF-8 lines with LF and no BOM")
    require(receipt == f"{marker}\n{phrase[::-1]}\n".encode("utf-8"), "Postcard contents differ")
    check_run(first, {task["id"]: task["assignee"] for task in plan["tasks"]})
    check_run(repeat, {"echo": "antigravity", "check": "codex"})
    failure = first["initialFailure"]
    require(first["deliveryAttempts"] == 3 and failure["state"] == "blocked_before_claim"
            and failure["nativeRequestStep"] < failure["nativeRefusalStep"] < first["nativeCallSteps"]["work_start"],
            "The original recovery does not match the host's recorded refusal and subsequent claim")
    require(first["workerChatAlias"] and first["workerChatAlias"] == repeat["workerChatAlias"],
            "The two runs refer to different chats")
    require(repeat["route"] == "workspace_binding" and repeat["deliveryAttempts"] == 1,
            "The repeat run did not return through the existing binding in one dispatch")
    require(repeat["expectedReply"].startswith("ACK BIFROST-REUSE-")
            and repeat["expectedReply"] == repeat["actualReply"], "Repeat marker differs")
    print(f"PASS postcard ({len(receipt)} bytes), file hashes, four owner submissions and same-chat reply.")


if __name__ == "__main__":
    try:
        verify()
    except (ValueError, KeyError, OSError) as error:
        raise SystemExit(str(error))
