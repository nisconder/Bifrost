"""Read-only comparison of the Fangcun producer, bridge messages, tested files and release."""
import argparse
import hashlib
import json
import os
import sqlite3
import struct
from datetime import datetime, timezone
from pathlib import Path
from zipfile import ZipFile


def digest(data):
    return hashlib.sha256(data).hexdigest()


def file_hash(path):
    return digest(path.read_bytes()) if path.is_file() else None


def database(path):
    return sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True)


def authored_source(rows, path):
    text, steps = None, []
    for row in rows:
        if row.get("source") != "MODEL":
            continue
        for call in row.get("tool_calls", []):
            args = call["args"]
            if call["name"] not in ("write_file", "edit_file") or Path(args.get("Path", "")) != path:
                continue
            if call["name"] == "write_file":
                text = args["Content"]
            elif text is not None and text.count(args["Target"]) == 1:
                text = text.replace(args["Target"], args["Replacement"], 1)
            else:
                raise ValueError(f"Cannot independently replay edit to {path.name} at step {row['step_index']}")
            steps.append(row["step_index"])
    return {"toolSteps": steps, "replayedSha256": digest(text.encode("utf-8")) if text is not None else None,
            "producerFileSha256": file_hash(path)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--workspace", required=True, type=Path)
    parser.add_argument("--draft", required=True)
    parser.add_argument("--ui-result", required=True, type=Path)
    parser.add_argument("--data", type=Path, default=Path(os.environ["LOCALAPPDATA"]) / "HarnessBridge")
    args = parser.parse_args()
    with database(args.data / "dispatch.sqlite") as db:
        chat, folder = db.execute("""SELECT w.chat,d.workspace FROM wakes w JOIN drafts d ON d.id=w.draft
            WHERE w.draft=? AND w.agent='antigravity'""", (args.draft,)).fetchone()
    if Path(folder) != args.workspace.resolve():
        raise ValueError("The draft belongs to another workspace")
    profile = Path(os.environ["USERPROFILE"]) / ".gemini/antigravity/brain" / chat
    scratch = profile / "scratch"
    stream = profile / ".system_generated/logs/transcript_full.jsonl"
    with stream.open(encoding="utf-8") as src:
        rows = [json.loads(line) for line in src if line.strip()]
    denial_steps = [r["step_index"] for r in rows if "harness_bridge/work_finish" in str(r.get("error", ""))
                    and "denied permission" in str(r["error"]).lower()]
    scope = digest(("HB-" + args.draft).encode())[:32].upper()
    with database(args.data / "projects" / scope / "project.sqlite") as db:
        owner, state = db.execute("SELECT assignee,state FROM tasks WHERE id='desktop'").fetchone()
        receipt = db.execute("""SELECT e.seq,e.actor,m.host FROM events e JOIN members m ON m.name=e.actor
            WHERE e.kind='completed' AND e.task='desktop' AND e.actor=?""", (owner,)).fetchone()
        messages = db.execute("""SELECT e.seq,e.reference,length(e.body) FROM events e JOIN members m ON m.name=e.actor
            WHERE e.kind='message' AND e.task='desktop' AND e.actor=? AND m.host='antigravity' ORDER BY e.seq""",
                              (owner,)).fetchall()
        release_state, release_result = db.execute("SELECT state,result FROM tasks WHERE id='release'").fetchone()
        coordinator, original = db.execute("SELECT owner,original_tasks FROM plan WHERE id=1").fetchone()
        finishes = {task: (actor, host) for task, actor, host in db.execute(
            "SELECT e.task,e.actor,m.host FROM events e JOIN members m ON m.name=e.actor WHERE e.kind='completed'")}
        approved = json.loads(original)
        all_owners = bool(approved) and all(finishes.get(t["Id"]) == (t["Assignee"],
            "codex" if t["Assignee"] == coordinator else "antigravity") for t in approved)
    ui = json.loads(args.ui_result.read_text("utf-8"))
    sources = {}
    for name in ("desktop.js", "desktop.css"):
        item = authored_source(rows, scratch / "desktop" / name)
        item["integratedSha256"] = file_hash(args.workspace / "work/antigravity-integration/public/desktop" / name)
        item["browserLoadedSha256"] = ui["served"].get("desktop/" + name)
        sources[name] = item
    original_bytes = all(s["replayedSha256"] and s["replayedSha256"] == s["producerFileSha256"]
                         == s["integratedSha256"] == s["browserLoadedSha256"] for s in sources.values())
    captures = []
    for name in ("wide-1-initial-files.png", "wide-2-three-windows.png", "narrow-1-desktop.png", "narrow-2-terminal.png"):
        p = scratch / "qa" / name
        data = p.read_bytes()
        if data[:8] != b"\x89PNG\r\n\x1a\n":
            raise ValueError("Not a PNG: " + name)
        captures.append({"file": name, "dimensions": struct.unpack(">II", data[16:24]), "producerSha256": digest(data),
                         "deliveredSha256": file_hash(args.workspace / "work/qa-antigravity" / name)})
    archives = []
    for p in sorted((args.workspace / "outputs").glob("*.zip")):
        with ZipFile(p) as archive:
            contents = {name: digest(archive.read("public/desktop/" + name))
                        for name in sources if archive.namelist().count("public/desktop/" + name) == 1}
            tree = hashlib.sha256()
            public = [n for n in archive.namelist() if n.startswith("public/") and not n.endswith("/")]
            if len(set(public)) != len(public):
                raise ValueError("Ambiguous duplicate public entries in " + p.name)
            for name in sorted(public, key=lambda n: n.encode("utf-8")):
                tree.update(name.removeprefix("public/").encode("utf-8") + b"\0")
                tree.update(hashlib.sha256(archive.read(name)).digest())
        archive_hash = file_hash(p)
        release_text = (release_result or "").replace("\\", "/").casefold()
        named_in_release = p.resolve().as_posix().casefold() in release_text or archive_hash in release_text
        archives.append({"file": p.name, "sha256": archive_hash, "sources": contents,
                         "matchesBrowserTestedTree": tree.hexdigest() == ui["publicTreeSha256"],
                         "namedInReleaseResult": named_in_release,
                         "usesProducerFiles": all(contents.get(n) == s["producerFileSha256"] and contents.get(n)
                                                  for n, s in sources.items())})
    owner_submitted = bool(owner == "antigravity" and state == "done" and receipt and receipt[2] == "antigravity")
    screenshot_match = all(c["producerSha256"] == c["deliveredSha256"] for c in captures)
    passed = bool(all_owners and owner_submitted and original_bytes and messages and screenshot_match and ui["passed"]
                  and release_state == "done" and any(a["usesProducerFiles"] and a["matchesBrowserTestedTree"]
                                                       and a["namedInReleaseResult"] for a in archives))
    print(json.dumps({"checkedAt": datetime.now(timezone.utc).isoformat(), "status": "passed" if passed else "not_passed",
                      "draft": args.draft, "chat": chat, "owner": owner, "taskState": state, "releaseState": release_state,
                      "ownerFinish": receipt, "allApprovedOwnersSubmitted": all_owners,
                      "finishPermissionDeniedAtSteps": denial_steps, "producerMessages": messages,
                      "sources": sources, "sourceReplayedAndMatched": original_bytes, "screenshots": captures,
                      "archives": archives, "independentUi": ui}, ensure_ascii=True))
    return 0 if passed else 1


if __name__ == "__main__":
    raise SystemExit(main())
