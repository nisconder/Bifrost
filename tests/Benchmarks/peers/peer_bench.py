"""Peer benchmark driver and perf_trace.py adapter for NexusRelay and iambashar/agent-intercom.

Python 3.10+ standard library only. Never modifies personal host configurations
(~/.codex, ~/.gemini, ~/.nexus, ~/.agent-mail) and never simulates desktop peer data.
"""
from __future__ import annotations

import argparse
import contextlib
import hashlib
import importlib.util
import json
import os
import platform
import queue
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path
from typing import Any

PINNED_NEXUS_VERSION = "v1.18.0"
PINNED_NEXUS_COMMIT = "2ca2a8d3a5b18aeaa728089673068957f4e76692"
PINNED_INTERCOM_VERSION = "0.2.6"
PINNED_INTERCOM_COMMIT = "80979b28d6c76643212c5101653000b23c2c18fa"
DIRECTIONS = ("codex-to-agy", "agy-to-codex")


def load_perf_trace(trace_script: Path | None = None):
    candidates = []
    if trace_script is not None:
        candidates.append(trace_script)
    here = Path(__file__).resolve()
    candidates.extend([
        here.parents[2] / "Checks" / "perf_trace.py",
        here.parent / "perf_trace.py",
    ])
    for candidate in candidates:
        if candidate.is_file():
            spec = importlib.util.spec_from_file_location("perf_trace", candidate)
            if spec is None or spec.loader is None:
                continue
            mod = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(mod)
            return mod
    raise FileNotFoundError("Could not locate tests/Checks/perf_trace.py")


def sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def sha256_file(path: Path) -> str:
    return sha256_bytes(path.read_bytes())


def port_open(port: int, host: str = "127.0.0.1", timeout: float = 0.5) -> bool:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock:
        sock.settimeout(timeout)
        return sock.connect_ex((host, port)) == 0


def build_short_prompt(direction: str, nonce: str, rel_artifact: str) -> str:
    """Identical short task prompt across all desktop/CLI comparison groups."""
    return (
        f"[{direction}] Nonce={nonce}. "
        f"1) Record target_mark immediately. "
        f"2) Write '{nonce}\\n' (UTF-8, single LF) to {rel_artifact}. "
        f"3) Reply with the file path and SHA-256."
    )


def thread_aliases(tool: str, direction: str) -> tuple[str, str]:
    slug = tool.lower().replace("/", "-")
    if direction == "codex-to-agy":
        return (f"{slug}-codex-src", f"{slug}-agy-dst")
    if direction == "agy-to-codex":
        return (f"{slug}-agy-src", f"{slug}-codex-dst")
    raise ValueError(f"Unsupported direction: {direction}")


def parse_nexus_room_events(room_dir: Path, message_id: str) -> dict[str, Any]:
    """Parse immutable NexusRelay room event JSON files for a given message ID."""
    events_dir = room_dir / "events"
    observed: dict[str, Any] = {"messageId": message_id, "dispatch": None, "hostAck": None, "read": None, "replied": None, "raw": []}
    if not events_dir.is_dir():
        return observed
    for path in sorted(events_dir.glob("*.json")):
        try:
            payload = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError):
            continue
        if payload.get("message_id") != message_id and payload.get("id") != message_id:
            continue
        kind = str(payload.get("kind") or payload.get("event") or "")
        observed["raw"].append({"file": path.name, "kind": kind, "at": payload.get("at"), "via": payload.get("via")})
        if kind in ("posté", "posted") and observed["dispatch"] is None:
            observed["dispatch"] = payload
        elif kind in ("livré", "delivered", "sonné", "rung") and observed["hostAck"] is None:
            observed["hostAck"] = payload
        elif kind in ("lu", "read") and observed["read"] is None:
            observed["read"] = payload
        elif kind in ("répondu", "answered") and observed["replied"] is None:
            observed["replied"] = payload
    return observed


def probe_intercom_win32(intercom_dir: Path) -> dict[str, Any]:
    """Non-destructively probe iambashar/agent-intercom v0.2.6 push routes on this OS."""
    result: dict[str, Any] = {
        "platform": sys.platform,
        "intercomDir": str(intercom_dir),
        "mcpStdioAvailable": False,
        "codexPushAvailable": False,
        "codexPushReason": None,
        "agyPushAvailable": False,
        "agyPushReason": None,
    }
    node_bin = shutil.which("node")
    if not node_bin:
        result["codexPushReason"] = "node_not_found"
        result["agyPushReason"] = "node_not_found"
        return result
    server_js = intercom_dir / "server.js"
    codex_ws = intercom_dir / "codex-ws.js"
    result["mcpStdioAvailable"] = server_js.is_file()
    if codex_ws.is_file():
        proc = subprocess.run(
            [node_bin, "-e", "try { require('./codex-ws.js').daemonSocks(); console.log('OK'); } catch (e) { console.log(e.name + ': ' + e.message); }"],
            cwd=str(intercom_dir),
            capture_output=True,
            text=True,
            timeout=10,
            check=False,
        )
        msg = (proc.stdout or proc.stderr or "").strip()
        if msg == "OK":
            result["codexPushAvailable"] = True
        else:
            result["codexPushReason"] = msg or f"exit_{proc.returncode}"
    else:
        result["codexPushReason"] = "codex_ws_missing"

    if sys.platform == "win32":
        result["agyPushReason"] = "posix_registration_hook_and_service_unsupported_on_win32"
    elif not shutil.which(os.environ.get("AGY_BIN", "agy")):
        result["agyPushReason"] = "agy_cli_not_on_path"
    else:
        result["agyPushAvailable"] = True
    return result


def probe_environment(intercom_dir: Path | None = None, nexus_exe: Path | None = None) -> dict[str, Any]:
    ports = {str(p): port_open(p) for p in (9223, 9227, 16181)}
    names = ["python", "node", "npx", "git", "gh", "codex"]
    if sys.platform != "win32":
        names.append("agy")
    tools = {name: shutil.which(name) for name in names}
    nexus_status: dict[str, Any] = {
        "pinnedVersion": PINNED_NEXUS_VERSION,
        "pinnedCommit": PINNED_NEXUS_COMMIT,
        "codexCdpPort9223Open": ports["9223"],
        "agyCdpPort9227Open": ports["9227"],
        "daemonPort16181Open": ports["16181"],
        "binaryProvided": str(nexus_exe) if nexus_exe else None,
        "desktopRouteReady": False,
        "blockers": [],
    }
    if not ports["9223"]:
        nexus_status["blockers"].append(
            "codex_cdp_port_9223_closed: NexusRelay AppLifecycle.cs:185 wakes Codex via --remote-debugging-port=9223 and AppAutomation.cs:154-163 CDP DOM input; policy forbids modifying personal app debug flags or simulating input"
        )
    if nexus_exe is None or not nexus_exe.is_file():
        nexus_status["blockers"].append("nexus_relay_binary_not_installed_in_isolated_dir")
    intercom_status = (
        probe_intercom_win32(intercom_dir)
        if intercom_dir is not None and intercom_dir.is_dir()
        else {
            "platform": sys.platform,
            "intercomDir": str(intercom_dir) if intercom_dir else None,
            "mcpStdioAvailable": False,
            "codexPushAvailable": False,
            "codexPushReason": "intercom_checkout_not_provided",
            "agyPushAvailable": False,
            "agyPushReason": "intercom_checkout_not_provided",
        }
    )
    return {
        "timestampUtc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "os": platform.platform(),
        "platform": sys.platform,
        "python": platform.python_version(),
        "ports": ports,
        "cliOnPath": tools,
        "nexusRelay": nexus_status,
        "agentIntercom": intercom_status,
    }


class StdioMcpClient:
    """Minimal newline-delimited JSON-RPC 2.0 MCP client over stdio."""

    def __init__(self, command: list[str], env: dict[str, str], cwd: Path, timeout: float = 30):
        self.timeout = timeout
        self.errors = tempfile.TemporaryFile()
        try:
            self.proc = subprocess.Popen(
                command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=self.errors,
                text=True, encoding="utf-8", env=env, cwd=str(cwd),
            )
        except BaseException:
            self.errors.close()
            raise
        self._next_id = 0
        self.lines = queue.Queue()
        self.reader = threading.Thread(target=self._read_stdout, daemon=True)
        self.reader.start()

    def _read_stdout(self):
        try:
            for line in self.proc.stdout:
                self.lines.put(line)
        finally:
            self.lines.put(None)

    def notify(self, method: str):
        self.proc.stdin.write(json.dumps({"jsonrpc": "2.0", "method": method}) + "\n")
        self.proc.stdin.flush()

    def call(self, method: str, params: dict[str, Any] | None = None) -> dict[str, Any]:
        assert self.proc.stdin is not None and self.proc.stdout is not None
        self._next_id += 1
        req_id = self._next_id
        payload = {"jsonrpc": "2.0", "id": req_id, "method": method, "params": params or {}}
        self.proc.stdin.write(json.dumps(payload) + "\n")
        self.proc.stdin.flush()
        deadline = time.monotonic() + self.timeout
        while True:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError(f"No MCP reply to {method} within {self.timeout}s")
            try:
                line = self.lines.get(timeout=remaining)
            except queue.Empty:
                raise TimeoutError(f"No MCP reply to {method} within {self.timeout}s") from None
            if line is None:
                self.errors.seek(0, os.SEEK_END)
                self.errors.seek(max(0, self.errors.tell() - 1500))
                detail = self.errors.read().decode("utf-8", "replace").strip()
                raise RuntimeError(f"MCP process exited before reply to {method}: {detail}")
            line = line.strip()
            if not line:
                continue
            msg = json.loads(line)
            if msg.get("id") == req_id:
                if "error" in msg:
                    raise RuntimeError(f"MCP error for {method}: {msg['error']}")
                return msg["result"]

    def tool(self, name: str, arguments: dict[str, Any] | None = None) -> str:
        res = self.call("tools/call", {"name": name, "arguments": arguments or {}})
        if res.get("isError"):
            raise RuntimeError(f"MCP tool {name} returned error: {res}")
        blocks = res.get("content") or []
        return "".join(b.get("text", "") for b in blocks if b.get("type") == "text")

    def close(self) -> None:
        with contextlib.suppress(OSError):
            self.proc.stdin.close()
        try:
            self.proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.proc.kill()
            self.proc.wait(timeout=5)
        finally:
            self.reader.join(timeout=1)
            self.proc.stdout.close()
            self.errors.close()


def run_intercom_cli_mailbox_smoke(
    trace_mod: Any,
    intercom_dir: Path,
    out_dir: Path,
    rounds: int = 5,
    batch: str = "smoke-cli-mailbox",
) -> dict[str, Any]:
    """Run real pinned iambashar/agent-intercom v0.2.6 MCP stdio mailbox round trips.

    Explicitly records surface=cli, scenario=mcp_mailbox_polling_only (NOT live push and NOT desktop).
    """
    node_bin = shutil.which("node")
    if not node_bin:
        raise RuntimeError("node is required to run agent-intercom")
    server_js = intercom_dir / "server.js"
    if not server_js.is_file():
        raise FileNotFoundError(f"Missing agent-intercom server.js at {server_js}")

    out_dir.mkdir(parents=True, exist_ok=True)
    mail_dir = out_dir / "isolated-agent-mail"
    workspace = out_dir / "workspace"
    workspace.mkdir(parents=True, exist_ok=True)
    db_path = out_dir / "trace.sqlite"

    base_env = os.environ.copy()
    base_env["AGENT_MAIL_DIR"] = str(mail_dir)

    codex_env = {**base_env, "AGENT_NAME": "codex"}
    agy_env = {**base_env, "AGENT_NAME": "gemini"}
    codex_client = StdioMcpClient([node_bin, str(server_js)], codex_env, intercom_dir)
    agy_client = StdioMcpClient([node_bin, str(server_js)], agy_env, intercom_dir)
    try:
        codex_client.call("initialize", {"protocolVersion": "2025-06-18"})
        agy_client.call("initialize", {"protocolVersion": "2025-06-18"})
        peers_codex = codex_client.tool("mail_peers")
        peers_agy = agy_client.tool("mail_peers")

        with contextlib.closing(trace_mod.connect(db_path, True)) as db:
            for direction in DIRECTIONS:
                src_alias, dst_alias = thread_aliases("agent-intercom", direction)
                src_client, dst_client, src_name, dst_name = (
                    (codex_client, agy_client, "codex", "gemini")
                    if direction == "codex-to-agy"
                    else (agy_client, codex_client, "gemini", "codex")
                )
                for idx in range(1, rounds + 1):
                    nonce = f"ai-{direction}-{idx:02d}-{secrets.token_hex(6)}"
                    run_id = f"intercom-mailbox-{direction}-{idx:02d}"
                    rel_artifact = f"{nonce}.txt"
                    artifact_path = workspace / rel_artifact
                    prompt = build_short_prompt(direction, nonce, rel_artifact)

                    args_begin = argparse.Namespace(
                        run=run_id,
                        tool="agent-intercom",
                        build=f"{PINNED_INTERCOM_VERSION}@{PINNED_INTERCOM_COMMIT[:8]}",
                        surface="cli",
                        workspace=workspace,
                        direction=direction,
                        source_thread=src_alias,
                        target_thread=dst_alias,
                        task=nonce,
                        temperature="cold" if idx == 1 else "hot",
                        scenario="mcp_mailbox_polling_only_no_model",
                        batch=batch,
                    )
                    with db:
                        trace_mod.begin(db, args_begin)

                    sent_reply = src_client.tool("mail_send", {"to": dst_name, "body": prompt})
                    with db:
                        trace_mod.record(
                            db,
                            argparse.Namespace(
                                run=run_id, phase="dispatch", thread=src_alias, attempt=1,
                                outcome="ok", artifact=None, calls=None, tokens=None,
                            ),
                        )

                    # Extract message id from "sent <id> to <name>..."
                    msg_id = sent_reply.split()[1] if sent_reply.startswith("sent ") else None
                    received = dst_client.tool("mail_check", {"wait_seconds": 5})
                    if nonce not in received:
                        raise RuntimeError(f"Target inbox missing nonce {nonce}: {received}")

                    with db:
                        trace_mod.record(
                            db,
                            argparse.Namespace(
                                run=run_id, phase="target_mark", thread=dst_alias, attempt=1,
                                outcome="ok", artifact=None, calls=None, tokens=None,
                            ),
                        )

                    artifact_bytes = (nonce + "\n").encode("utf-8")
                    artifact_path.write_bytes(artifact_bytes)
                    digest = sha256_bytes(artifact_bytes)

                    with db:
                        trace_mod.record(
                            db,
                            argparse.Namespace(
                                run=run_id, phase="artifact_ready", thread=dst_alias, attempt=1,
                                outcome="ok", artifact=artifact_path, calls=None, tokens=None,
                            ),
                        )

                    reply_body = json.dumps({"nonce": nonce, "path": str(artifact_path), "sha256": digest})
                    dst_client.tool("mail_send", {"to": src_name, "body": reply_body, "reply_to": msg_id})
                    back = src_client.tool("mail_check", {"wait_seconds": 5})
                    if digest not in back or nonce not in back:
                        raise RuntimeError(f"Originator did not receive matching digest {digest}: {back}")
                    if sha256_file(artifact_path) != digest:
                        raise RuntimeError("Originator SHA-256 verification failed")

                    with db:
                        trace_mod.record(
                            db,
                            argparse.Namespace(
                                run=run_id, phase="source_received", thread=src_alias, attempt=1,
                                outcome="ok", artifact=artifact_path, calls=4, tokens=None,
                            ),
                        )

            with db:
                summary = trace_mod.report(db, out_dir / "report", 120)
            return {
                "peersCodex": peers_codex,
                "peersAgy": peers_agy,
                "noModelTurn": True,
                "note": "Isolated stdio MCP mailbox polling only; excludes model turns, live push, and desktop wake.",
                "summary": summary,
                "reportDir": str(out_dir / "report"),
            }
    finally:
        codex_client.close()
        agy_client.close()


def record_unavailable_routes(
    out_dir: Path,
    planned_slots_per_direction: int = 5,
    nexus_reason: str = "codex_cdp_9223_closed_and_host_policy_blocks_relaunch_or_dom_input",
    intercom_codex_reason: str = "win32_codex_ws_process_getuid_missing_and_unix_socket_absent",
    intercom_agy_reason: str = "posix_registration_hook_and_service_unsupported_on_win32",
) -> dict[str, Any]:
    """Record preflight-unrunnable routes separately from real delivery failures.

    Writes zero synthetic perf_trace.py ready/failed events: planned slots are reported
    with attemptedSamples=0 and successRate/p95Ms=null (N/A), never 0%.
    """
    out_dir.mkdir(parents=True, exist_ok=True)
    routes = [
        {
            "tool": "NexusRelay",
            "build": f"{PINNED_NEXUS_VERSION}@{PINNED_NEXUS_COMMIT[:8]}",
            "surface": "desktop",
            "scenario": "roundtrip",
            "direction": "codex-to-agy",
            "status": "not_tested",
            "plannedSlots": planned_slots_per_direction,
            "attemptedSamples": 0,
            "completedSamples": 0,
            "failedDeliveries": 0,
            "successRate": None,
            "p95Ms": None,
            "deadlineScoredP95Ms": None,
            "reason": nexus_reason,
        },
        {
            "tool": "NexusRelay",
            "build": f"{PINNED_NEXUS_VERSION}@{PINNED_NEXUS_COMMIT[:8]}",
            "surface": "desktop",
            "scenario": "roundtrip",
            "direction": "agy-to-codex",
            "status": "not_tested",
            "plannedSlots": planned_slots_per_direction,
            "attemptedSamples": 0,
            "completedSamples": 0,
            "failedDeliveries": 0,
            "successRate": None,
            "p95Ms": None,
            "deadlineScoredP95Ms": None,
            "reason": nexus_reason,
        },
        {
            "tool": "agent-intercom",
            "build": f"{PINNED_INTERCOM_VERSION}@{PINNED_INTERCOM_COMMIT[:8]}",
            "surface": "cli",
            "scenario": "cli_live_push",
            "direction": "codex-to-agy",
            "status": "not_applicable",
            "plannedSlots": planned_slots_per_direction,
            "attemptedSamples": 0,
            "completedSamples": 0,
            "failedDeliveries": 0,
            "successRate": None,
            "p95Ms": None,
            "deadlineScoredP95Ms": None,
            "reason": intercom_agy_reason,
        },
        {
            "tool": "agent-intercom",
            "build": f"{PINNED_INTERCOM_VERSION}@{PINNED_INTERCOM_COMMIT[:8]}",
            "surface": "cli",
            "scenario": "cli_live_push",
            "direction": "agy-to-codex",
            "status": "not_applicable",
            "plannedSlots": planned_slots_per_direction,
            "attemptedSamples": 0,
            "completedSamples": 0,
            "failedDeliveries": 0,
            "successRate": None,
            "p95Ms": None,
            "deadlineScoredP95Ms": None,
            "reason": intercom_codex_reason,
        },
    ]
    report = {
        "kind": "preflight_unavailable_routes",
        "recordedAtUtc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "syntheticTraceEventsGenerated": 0,
        "note": "Preflight-blocked or platform-inapplicable routes have attemptedSamples=0 and null (N/A) successRate/P95. They are kept strictly separate from real delivery failure denominators.",
        "routes": routes,
    }
    report_path = out_dir / "unavailable-routes.json"
    report_path.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return report


def init_isolated_profile(profile_dir: Path, rounds: int = 5) -> dict[str, Any]:
    """Generate isolated test configs, synthetic aliases, and identical nonce tasks without touching user home."""
    profile_dir.mkdir(parents=True, exist_ok=True)
    ws_dir = profile_dir / "test-workspace"
    ws_dir.mkdir(parents=True, exist_ok=True)
    nexus_room = profile_dir / "nexus-relay-room"
    intercom_mail = profile_dir / "agent-intercom-mail"
    token = secrets.token_hex(24)

    nexus_cfg = {
        "note": "Isolated NexusRelay v1.18.0 test configuration. Do NOT overwrite personal ~/.nexus or ~/.codex.",
        "pinnedVersion": PINNED_NEXUS_VERSION,
        "pinnedCommit": PINNED_NEXUS_COMMIT,
        "env": {
            "NEXUS_RELAY_HOME": str(nexus_room),
            "NEXUS_JOURNAL_HOME": str(profile_dir / "nexus-journal"),
            "NEXUS_MCP_TOKEN": token,
            "NEXUS_RELAY_HOST": "all",
            "NEXUS_RELAY_UPDATE_CHECK": "0",
            "NEXUS_RELAY_LANG": "en",
        },
        "httpPort": 16281,
        "mcpEndpoints": {
            "codex": "http://127.0.0.1:16281/mcp?agent=codex",
            "antigravity": "http://127.0.0.1:16281/mcp?agent=antigravity",
        },
    }
    intercom_cfg = {
        "note": "Isolated iambashar/agent-intercom v0.2.6 test configuration. CLI push reference only.",
        "pinnedVersion": PINNED_INTERCOM_VERSION,
        "pinnedCommit": PINNED_INTERCOM_COMMIT,
        "env": {
            "AGENT_MAIL_DIR": str(intercom_mail),
            "codexAgentName": "codex",
            "agyAgentName": "gemini",
        },
    }
    tasks = []
    for direction in DIRECTIONS:
        for idx in range(1, rounds + 1):
            nonce = f"bench-{direction}-{idx:02d}-{secrets.token_hex(6)}"
            rel = f"{nonce}.txt"
            tasks.append({
                "direction": direction,
                "index": idx,
                "temperature": "cold" if idx == 1 else "hot",
                "nonce": nonce,
                "relativeArtifact": rel,
                "prompt": build_short_prompt(direction, nonce, rel),
                "promptLength": len(build_short_prompt(direction, nonce, rel)),
            })

    (profile_dir / "nexus-relay.isolated.json").write_text(json.dumps(nexus_cfg, indent=2) + "\n", encoding="utf-8")
    (profile_dir / "agent-intercom.isolated.json").write_text(json.dumps(intercom_cfg, indent=2) + "\n", encoding="utf-8")
    manifest = {
        "profileDir": str(profile_dir),
        "workspace": str(ws_dir),
        "roundsPerDirection": rounds,
        "tasks": tasks,
    }
    (profile_dir / "smoke-tasks.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return manifest


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--trace-script", type=Path, default=None, help="Path to tests/Checks/perf_trace.py")
    sub = parser.add_subparsers(dest="command", required=True)

    p_probe = sub.add_parser("probe", help="Probe local Windows peer route availability without mutating personal apps")
    p_probe.add_argument("--intercom-dir", type=Path, default=None)
    p_probe.add_argument("--nexus-exe", type=Path, default=None)
    p_probe.add_argument("--out", type=Path, default=None)

    p_init = sub.add_parser("init-profile", help="Create isolated test profile configs and randomized nonce tasks")
    p_init.add_argument("profile_dir", type=Path)
    p_init.add_argument("--rounds", type=int, default=5)

    p_ic = sub.add_parser("smoke-intercom-cli", help="Run real pinned agent-intercom MCP stdio mailbox smoke rounds")
    p_ic.add_argument("--intercom-dir", type=Path, required=True)
    p_ic.add_argument("--out", type=Path, required=True)
    p_ic.add_argument("--rounds", type=int, default=5)
    p_ic.add_argument("--batch", default="smoke-cli-mailbox")

    p_un = sub.add_parser("record-unavailable", help="Record explicit perf_trace.py failures for unavailable peer routes")
    p_un.add_argument("--out", type=Path, required=True)
    p_un.add_argument("--rounds", type=int, default=5)

    args = parser.parse_args(argv)
    if args.command == "probe":
        report = probe_environment(args.intercom_dir, args.nexus_exe)
        text = json.dumps(report, indent=2, ensure_ascii=False) + "\n"
        if args.out:
            args.out.parent.mkdir(parents=True, exist_ok=True)
            args.out.write_text(text, encoding="utf-8")
        print(text, end="")
        return 0

    if args.command == "init-profile":
        manifest = init_isolated_profile(args.profile_dir, args.rounds)
        print(json.dumps({"profileDir": manifest["profileDir"], "taskCount": len(manifest["tasks"])}))
        return 0

    if args.command == "record-unavailable":
        res = record_unavailable_routes(args.out, args.rounds)
        print(json.dumps(res, indent=2, ensure_ascii=False))
        return 0

    trace_mod = load_perf_trace(args.trace_script)
    if args.command == "smoke-intercom-cli":
        res = run_intercom_cli_mailbox_smoke(trace_mod, args.intercom_dir, args.out, args.rounds, args.batch)
        print(json.dumps(res, indent=2, ensure_ascii=False))
        return 0

    return 2


if __name__ == "__main__":
    sys.exit(main())
