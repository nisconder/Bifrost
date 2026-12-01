"""Record local benchmark events. Python 3.10+; no third-party packages."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import sqlite3
import stat
import sys
import time

PHASES = ("ready", "dispatch", "host_ack", "target_mark", "artifact_ready",
          "source_received", "page_visible", "failed")
STAGES = {"dispatchMs": "dispatch", "hostAckMs": "host_ack",
          "claimMs": "target_mark", "roundTripMs": "source_received", "visibleMs": "page_visible"}
GROUP = ("tool", "build", "surface", "direction", "temperature", "scenario", "batch")

def connect(path, create=False):
    if create:
        path.parent.mkdir(parents=True, exist_ok=True)
    elif not path.is_file():
        raise ValueError("Trace database does not exist")
    db = sqlite3.connect(path, timeout=10)
    db.row_factory = sqlite3.Row
    db.execute("PRAGMA foreign_keys=ON")
    if create:
        db.executescript("""
            CREATE TABLE IF NOT EXISTS runs(id TEXT PRIMARY KEY, meta TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS events(
                run TEXT NOT NULL REFERENCES runs(id), phase TEXT NOT NULL,
                attempt INTEGER NOT NULL, timestampNs INTEGER NOT NULL, wallNs INTEGER NOT NULL,
                thread TEXT NOT NULL, outcome TEXT NOT NULL, digest TEXT, calls INTEGER, tokens INTEGER,
                PRIMARY KEY(run,phase,attempt));
        """)
    return db

def add_event(db, run, phase, attempt, thread, outcome, digest=None, calls=None, tokens=None):
    now = time.monotonic_ns()
    previous = db.execute("SELECT * FROM events WHERE run=? AND phase=? AND attempt=?",
                          (run, phase, attempt)).fetchone()
    payload = (thread, outcome, digest, calls, tokens)
    if previous:
        if tuple(previous[key] for key in ("thread", "outcome", "digest", "calls", "tokens")) != payload:
            raise ValueError("Conflicting event at the same attempt")
        return previous["timestampNs"]
    db.execute("INSERT INTO events VALUES(?,?,?,?,?,?,?,?,?,?)",
               (run, phase, attempt, now, time.time_ns(), *payload))
    return now

def existing_path(path):
    try:
        return path.resolve(strict=True)
    except PermissionError as error:
        # AppContainer may deny GetFinalPathNameByHandle even when this exact file can be read.
        # On a link, junction, device path or parent traversal, physical resolution is required.
        if os.name != "nt" or getattr(error, "winerror", None) != 5 or ".." in path.parts:
            raise
        absolute = path.absolute()
        if absolute.drive.startswith("\\\\"):
            raise
        for component in (*reversed(absolute.parents), absolute):
            if component.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                raise
        return absolute

def begin(db, args):
    if args.source_thread == args.target_thread:
        raise ValueError("Use distinct, stable aliases for the two conversations")
    folder = existing_path(args.workspace)
    if not folder.is_dir():
        raise ValueError("Workspace must be a directory")
    meta = dict(tool=args.tool, build=args.build, surface=args.surface, workspace=str(folder),
                direction=args.direction, sourceThread=args.source_thread, targetThread=args.target_thread,
                taskId=args.task, temperature=args.temperature, scenario=args.scenario, batch=args.batch)
    encoded = json.dumps(meta, sort_keys=True, ensure_ascii=False)
    db.execute("BEGIN IMMEDIATE")
    db.execute("INSERT OR IGNORE INTO runs VALUES(?,?)", (args.run, encoded))
    if db.execute("SELECT meta FROM runs WHERE id=?", (args.run,)).fetchone()[0] != encoded:
        raise ValueError("Run identifier already belongs to a different sample")
    return add_event(db, args.run, "ready", 1, args.source_thread, "ok")

def record(db, args):
    db.execute("BEGIN IMMEDIATE")
    row = db.execute("SELECT meta FROM runs WHERE id=?", (args.run,)).fetchone()
    if not row:
        raise ValueError("Unknown run")
    meta = json.loads(row["meta"])
    dst = args.phase in ("target_mark", "artifact_ready")
    if dst or args.phase == "source_received":
        expected = meta["targetThread" if dst else "sourceThread"]
        if args.thread != expected:
            raise ValueError("Marker observed in a different thread")
    if args.attempt < 1 or any(v is not None and v < 0 for v in (args.calls, args.tokens)):
        raise ValueError("Invalid attempt or usage count")
    digest = None
    if args.phase in ("artifact_ready", "source_received"):
        if not args.artifact:
            raise ValueError("An artifact file is required")
        artifact = existing_path(args.artifact)
        if not artifact.is_relative_to(Path(meta["workspace"])) or artifact.stat().st_size > 4096:
            raise ValueError("Expected a small file in the registered workspace")
        content = artifact.read_bytes()
        if content != (meta["taskId"] + "\n").encode("utf-8"):
            raise ValueError("Artifact must contain the sample nonce and one LF")
        digest = hashlib.sha256(content).hexdigest()
        prior = "target_mark" if args.phase == "artifact_ready" else "artifact_ready"
        found = db.execute("SELECT digest FROM events WHERE run=? AND phase=? ORDER BY timestampNs LIMIT 1",
                           (args.run, prior)).fetchone()
        if not found or (args.phase == "source_received" and found["digest"] != digest):
            raise ValueError("Missing owner evidence or inconsistent digest")
    elif args.artifact:
        raise ValueError("This phase has no artifact")
    if args.phase == "failed" and args.outcome == "ok":
        raise ValueError("Supply a failure reason using --outcome")
    if args.phase != "failed" and args.outcome != "ok":
        raise ValueError("Record failures using the failed phase")
    return add_event(db, args.run, args.phase, args.attempt, args.thread, args.outcome,
                     digest, args.calls, args.tokens)

def distribution(values):
    if not values:
        return None
    arr = sorted(values)
    return {key: round(arr[math.ceil(len(arr)*q)-1], 3)
            for key,q in (("p50", .50), ("p95", .95), ("max", 1.0))}

def report(db, out, deadline):
    if deadline <= 0:
        raise ValueError("Deadline must be positive")
    out.mkdir(parents=True, exist_ok=True)
    now = time.monotonic_ns()
    groups = {}
    db.execute("BEGIN")
    with (out/"events.jsonl").open("w", encoding="utf-8") as log, \
         (out/"samples.jsonl").open("w", encoding="utf-8") as samples:
        for r in db.execute("SELECT id,meta FROM runs ORDER BY id"):
            meta = json.loads(r["meta"])
            events = list(db.execute("SELECT * FROM events WHERE run=? ORDER BY timestampNs,phase", (r["id"],)))
            times = {}
            for e in events:
                event = dict(e)
                event["runId"] = event.pop("run")
                print(json.dumps({**meta, **event}, ensure_ascii=False), file=log)
                times.setdefault(e["phase"], e["timestampNs"])
            start = times["ready"]
            spans = {k:(times[p]-start)/1e6 for k,p in STAGES.items() if p in times}
            elapsed = spans.get("roundTripMs", (now-start)/1e6)
            errors = [e["outcome"] for e in events if e["phase"]=="failed"]
            state = "failed" if errors else "timeout" if elapsed >= deadline*1000 else \
                    "complete" if "source_received" in times else "pending"
            receipt = next((e for e in events if e["phase"] == "source_received"), None)
            sample = dict(runId=r["id"], **meta, outcome=state, errors=errors, spansMs=spans,
                          missing=[p for p in PHASES[:-1] if p not in times],
                          calls=receipt["calls"] if receipt else None,
                          tokens=receipt["tokens"] if receipt else None)
            print(json.dumps(sample, ensure_ascii=False), file=samples)
            groups.setdefault(tuple(meta[k] for k in GROUP), []).append(sample)
    output=[]
    for key, rows in sorted(groups.items()):
        counts={state:sum(r["outcome"]==state for r in rows)
                for state in ("complete","failed","timeout","pending")}
        complete=[r for r in rows if r["outcome"]=="complete"]
        output.append({**dict(zip(GROUP,key)), "samples":len(rows), "outcomes":counts,
                       "successRate":len(complete)/len(rows),
                       "observedMs":{k:distribution([r["spansMs"][k] for r in rows if k in r["spansMs"]]) for k in STAGES},
                       "successfulRoundTripMs":distribution([r["spansMs"]["roundTripMs"] for r in complete]),
                       "deadlineScoredRoundTripMs":None if counts["pending"] else distribution([
                           r["spansMs"]["roundTripMs"] if r["outcome"]=="complete" else deadline*1000 for r in rows]),
                       "reportedCalls":sum(r["calls"] for r in complete if r["calls"] is not None),
                       "runsReportingCalls":sum(r["calls"] is not None for r in complete),
                       "reportedTokens":sum(r["tokens"] for r in complete if r["tokens"] is not None),
                       "runsReportingTokens":sum(r["tokens"] is not None for r in complete)})
    data={"deadlineSeconds":deadline,"clock":"time.monotonic_ns, one machine and boot","groups":output}
    (out/"summary.json").write_text(json.dumps(data,ensure_ascii=False,indent=2)+"\n",encoding="utf-8")
    return data

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    sub=parser.add_subparsers(dest="command", required=True)
    new=sub.add_parser("begin")
    mark=sub.add_parser("mark")
    summary=sub.add_parser("report")
    for child in (new,mark,summary):
        child.add_argument("db",type=Path)
    for child in (new,mark):
        child.add_argument("--run",required=True)
    for name in ("tool","build","direction","source-thread","target-thread","task","batch"):
        new.add_argument("--"+name,required=True)
    new.add_argument("--workspace",type=Path,required=True)
    new.add_argument("--surface",required=True,choices=("desktop","cli","fixture"))
    new.add_argument("--temperature",required=True,choices=("hot","cold"))
    new.add_argument("--scenario",default="roundtrip")
    mark.add_argument("--phase",choices=PHASES[1:],required=True)
    mark.add_argument("--thread",required=True)
    mark.add_argument("--attempt",type=int,default=1)
    mark.add_argument("--outcome",default="ok")
    mark.add_argument("--artifact",type=Path)
    mark.add_argument("--calls",type=int)
    mark.add_argument("--tokens",type=int)
    summary.add_argument("--out",type=Path,required=True)
    summary.add_argument("--deadline",type=float,default=120)
    args=parser.parse_args()
    with connect(args.db,args.command=="begin") as db:
        if args.command=="report":
            print(json.dumps(report(db,args.out,args.deadline),ensure_ascii=False))
        else:
            tick=begin(db,args) if args.command=="begin" else record(db,args)
            print(json.dumps({"runId":args.run,"timestampNs":tick}))
if __name__=="__main__":
    try:
        main()
    except (ValueError, OSError, sqlite3.Error) as ex:
        print(str(ex),file=sys.stderr)
        sys.exit(1)
