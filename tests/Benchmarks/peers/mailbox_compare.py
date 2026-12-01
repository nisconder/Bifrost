"""Paired, model-free MCP mailbox round trips on Windows. Uses no desktop hosts."""
import argparse
from contextlib import ExitStack
import hashlib
import http.client
import json
import math
import os
from pathlib import Path
import platform
import re
import secrets
import shutil
import socket
import subprocess
import time

from peer_bench import DIRECTIONS, PINNED_INTERCOM_COMMIT, PINNED_NEXUS_COMMIT, StdioMcpClient

NEXUS_BINARY_SHA256 = "cbf6ae3d91921860be833cdc5a6a3802b1a36f0f8027d71bbb1e2667079b58c2"
INTERCOM_SERVER_BLOB = "5fcac42e824b410631938fc465a99f047d4af9b4"
ROUTES = ("baseline", "candidate", "nexus", "intercom")
ACTORS = ("codex", "antigravity")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def compact(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"))


class Bifrost:
    def __init__(self, rpc):
        self.rpc = rpc

    def send(self, peer, body):
        receipt = json.loads(self.rpc.tool("send", {"text": body}))
        require(receipt["state"] == "delivered" and receipt["taskId"], "Bifrost has no durable delivery")
        return receipt["taskId"]

    def receive(self, peer, key, reply):
        box = json.loads(self.rpc.tool("inbox"))
        require(not box.get("peerNotice"), "Bifrost reported a peer failure")
        rows = box["replies" if reply else "requests"]
        require(len(rows) == 1 and rows[0]["taskId"] == key, "Bifrost task or inbox count differs")
        return rows[0]["reply" if reply else "body"]

    def reply(self, peer, key, body):
        row = json.loads(self.rpc.tool("reply", {"taskId": key, "text": body}))
        require(row["taskId"] == key and row["reply"] == body, "Bifrost reply receipt differs")


class Nexus:
    def __init__(self, rpc):
        self.rpc = rpc

    def send(self, peer, body):
        receipt = json.loads(self.rpc.tool("send", {"to": peer, "topic": "bifrost-perf", "text": body}))
        require(receipt["status"] == "success", "NexusRelay rejected the request")
        return receipt["id"]

    def receive(self, peer, key, reply):
        rows = json.loads(self.rpc.tool("inbox"))["unread"]
        require(len(rows) == 1, "NexusRelay inbox count differs")
        row = rows[0]
        link = row.get("reply_to") if reply else row["id"]
        require(link == key and row["from"] == peer, "NexusRelay message correlation differs")
        lines = row["text"].splitlines()
        require(len(lines) == 3 and lines[0].startswith("⟦relay:") and lines[2].startswith("⟦/relay:"),
                "NexusRelay did not return the complete one-line reference")
        return lines[1]

    def reply(self, peer, key, body):
        receipt = json.loads(self.rpc.tool("reply", {"id": key, "text": body, "state": "done"}))
        require(receipt["status"] == "success", "NexusRelay rejected the reply")


class Intercom:
    def __init__(self, rpc):
        self.rpc = rpc

    def send(self, peer, body):
        text = self.rpc.tool("mail_send", {"to": peer, "body": body})
        match = re.fullmatch(r"sent ([\w-]+) to " + re.escape(peer), text)
        require(match, "agent-intercom send receipt differs")
        return match[1]

    def receive(self, peer, key, reply):
        text = self.rpc.tool("mail_check", {"wait_seconds": 0})
        match = re.fullmatch(r"\[([\w-]+)\] from ([\w.-]+)(?: \(re ([\w-]+)\))? at [^\n]+:\n([^\n]+)", text)
        require(match and match[2] == peer, "agent-intercom inbox envelope differs")
        require((match[3] if reply else match[1]) == key, "agent-intercom message correlation differs")
        return match[4]

    def reply(self, peer, key, body):
        text = self.rpc.tool("mail_send", {"to": peer, "reply_to": key, "body": body})
        require(re.fullmatch(r"sent [\w-]+ to " + re.escape(peer), text), "agent-intercom reply receipt differs")


def free_port_pair():
    for _ in range(50):
        with socket.socket() as first, socket.socket() as second:
            # Avoid racing outgoing connections for a port in Windows' ephemeral range.
            port = 20000 + secrets.randbelow(19000)
            try:
                first.bind(("127.0.0.1", port))
                second.bind(("127.0.0.1", port + 1))
                return port
            except OSError:
                continue
    raise RuntimeError("Could not reserve two consecutive loopback ports")


class LocalHttpMcp:
    """Direct MCP client for the Codex HTTP endpoint in NexusRelay's shipped plugin config."""
    def __init__(self, port, token):
        self.http = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
        self.headers = {"Authorization": "Bearer " + token, "Content-Type": "application/json",
                        "Accept": "application/json, text/event-stream", "MCP-Protocol-Version": "2025-06-18"}
        self.request_id = 0

    def post(self, request):
        self.http.request("POST", "/mcp?agent=codex", compact(request).encode(), self.headers)
        response = self.http.getresponse()
        body = response.read().decode("utf-8")
        require(200 <= response.status < 300, f"NexusRelay HTTP returned {response.status}")
        if session := response.getheader("Mcp-Session-Id"):
            self.headers["Mcp-Session-Id"] = session
        if "id" not in request:
            return None
        if response.getheader("Content-Type", "").startswith("text/event-stream"):
            messages = [json.loads(line[5:]) for line in body.splitlines() if line.startswith("data:")]
            result = next((msg for msg in messages if msg.get("id") == request["id"]), {})
        else:
            result = json.loads(body)
        require(result.get("id") == request["id"] and "result" in result, "NexusRelay HTTP RPC failed")
        return result["result"]

    def call(self, method, params):
        self.request_id += 1
        return self.post({"jsonrpc": "2.0", "id": self.request_id, "method": method, "params": params})

    def notify(self, method):
        self.post({"jsonrpc": "2.0", "method": method})

    def tool(self, name, args=None):
        result = self.call("tools/call", {"name": name, "arguments": args or {}})
        require(not result.get("isError"), f"NexusRelay HTTP tool failed: {name}")
        return "".join(p["text"] for p in result["content"] if p["type"] == "text")

    def close(self):
        self.http.close()


def start_shared_service(build, root, env, stack):
    port = free_port_pair()
    log = stack.enter_context((root / "service.log").open("wb"))
    child = subprocess.Popen([str(build), "--http", str(port), "--protocol-fixture"],
                             cwd=root, env=env, stdin=subprocess.DEVNULL, stdout=log, stderr=log)

    def stop():
        if child.poll() is None:
            child.terminate()
        child.wait(timeout=5)

    stack.callback(stop)
    deadline = time.monotonic() + 8
    while time.monotonic() < deadline and child.poll() is None:
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=.2):
                return port
        except OSError:
            time.sleep(.03)
    raise RuntimeError("Isolated NexusRelay HTTP service could not bind its port")


def start_pair(route, build, root, stack, nexus_mode="stdio"):
    # The upstream fixture replaces the host wake callback. Keep its state and updater isolated too.
    profile = root / "profile"
    local = profile / "AppData" / "Local"
    roaming = profile / "AppData" / "Roaming"
    for directory in (local, roaming, root / "tmp"):
        directory.mkdir(parents=True, exist_ok=True)
    keep = ("SystemRoot", "WINDIR", "PATH", "PATHEXT", "COMSPEC", "ProgramFiles",
            "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "DOTNET_ROOT", "DOTNET_ROOT_X64")
    base = {k: os.environ[k] for k in keep if k in os.environ}
    base.update(USERPROFILE=str(profile), LOCALAPPDATA=str(local), APPDATA=str(roaming),
                TEMP=str(root / "tmp"), TMP=str(root / "tmp"), DOTNET_NOLOGO="1")
    bifrost = route in ("baseline", "candidate")
    port = free_port_pair() if bifrost else None
    shared = route == "nexus" and nexus_mode == "shared"
    if route == "nexus":
        base.update(NEXUS_RELAY_HOME=str(root / "relay"), NEXUS_JOURNAL_HOME=str(root / "journal"),
                    NEXUS_RELAY_GEMINI_HOME=str(profile / ".gemini"), NEXUS_RELAY_UPDATE_CHECK="0",
                    NEXUS_RELAY_LANG="en")
        if shared:
            base.update(NEXUS_MCP_TOKEN=secrets.token_hex(32), NEXUS_RELAY_HOST="all")
            port = start_shared_service(build, root, base, stack)
    actors = {}
    for name in ACTORS:
        env = base.copy()
        if bifrost:
            cmd = [str(build), "--side", name, "--base-port", str(port), "--data", str(root / "bridge")]
            adapter = Bifrost
        elif route == "nexus":
            if shared:
                cmd = [str(build), "--bridge", f"http://127.0.0.1:{port}/mcp?agent={name}"]
            else:
                cmd = [str(build), "--mcp", "--protocol-fixture", "--agent", name]
                env["NEXUS_RELAY_HOST"] = name
            adapter = Nexus
        else:
            cmd = [shutil.which("node"), str(build / "server.js")]
            env.update(AGENT_MAIL_DIR=str(root / "mail"), AGENT_NAME=name)
            adapter = Intercom
        if shared and name == "codex":
            rpc = LocalHttpMcp(port, env["NEXUS_MCP_TOKEN"])
        else:
            rpc = StdioMcpClient(cmd, env, root)
        stack.callback(rpc.close)
        rpc.call("initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                "clientInfo": {"name": "bifrost-mailbox-bench", "version": "1"}})
        rpc.notify("notifications/initialized")
        actors[name] = adapter(rpc)
    if bifrost:
        for attempt, name in enumerate((*ACTORS, ACTORS[0])):
            response = json.loads(actors[name].rpc.tool("connect", {"session": "mailbox-bench"}))
            if attempt > 0:
                require(response["peerReady"], "Bifrost peer discovery failed: " + response.get("detail", ""))
    return actors


def round_trip(actors, direction, files, token, sample):
    source, target = ACTORS if direction == DIRECTIONS[0] else ACTORS[::-1]
    prefix = token.encode() + b"\n"
    line = "协作回传\n".encode()
    copies, tail = divmod(1024 - len(prefix), len(line))
    data = prefix + line * copies + b"." * tail
    infile, outfile = files / (token + ".in"), files / (token + ".out")
    infile.write_bytes(data)
    request = compact({"file": infile.name, "sha256": digest(data)})
    expected = data.replace(b"\n", b"|")
    stage = sample["ticksNs"]
    stage["sendStart"] = time.perf_counter_ns()
    task = actors[source].send(target, request)
    stage["sent"] = time.perf_counter_ns()
    sample["requestId"] = task
    offered = actors[target].receive(source, task, False)
    require(offered == request, "Target received different file reference or SHA-256")
    stage["inbox"] = time.perf_counter_ns()
    target_input = infile.read_bytes()
    require(digest(target_input) == json.loads(offered)["sha256"], "Target input digest differs")
    result = target_input.replace(b"\n", b"|")
    outfile.write_bytes(result)
    answer = compact({"file": outfile.name, "sha256": digest(result)})
    stage["fileReady"] = time.perf_counter_ns()
    actors[target].reply(source, task, answer)
    stage["replied"] = time.perf_counter_ns()
    returned = actors[source].receive(target, task, True)
    require(returned == answer, "Origin received different reply or file reference")
    actual = outfile.read_bytes()
    checksum = digest(actual)
    require(actual == expected and checksum == json.loads(returned)["sha256"], "Origin file verification failed")
    stage["verified"] = time.perf_counter_ns()
    sample.update(outputSha256=checksum, inputSha256=digest(data), requestBytes=len(request.encode()),
                  replyBytes=len(answer.encode()), roundTripMs=(stage["verified"] - stage["sendStart"]) / 1e6)


def rank(values, fraction):
    return sorted(values)[math.ceil(len(values) * fraction) - 1] if values else None


def stats(rows, planned):
    ok = [row["roundTripMs"] for row in rows if row["outcome"] == "ok"]
    return {"planned": planned, "attempted": len(rows), "verified": len(ok), "failed": len(rows) - len(ok),
            "notRun": planned - len(rows), "verifiedP50Ms": rank(ok, .5), "verifiedP95Ms": rank(ok, .95),
            "maxVerifiedMs": max(ok, default=None)}


def inspect_builds(builds):
    nexus_hash = digest(builds["nexus"].read_bytes())
    require(nexus_hash == NEXUS_BINARY_SHA256, "Expected official NexusRelay v1.18.0 Windows x64 executable")
    intercom = builds["intercom"]
    server = (intercom / "server.js").read_bytes().replace(b"\r\n", b"\n")
    blob = hashlib.sha1(b"blob " + str(len(server)).encode() + b"\0" + server).hexdigest()
    require(blob == INTERCOM_SERVER_BLOB and json.loads((intercom / "package.json").read_bytes())["version"] == "0.2.6",
            "Expected pinned agent-intercom v0.2.6 server")
    ids = {"nexus": {"commit": PINNED_NEXUS_COMMIT, "exeSha256": nexus_hash},
           "intercom": {"commit": PINNED_INTERCOM_COMMIT, "serverGitBlob": blob}}
    for key in ("baseline", "candidate"):
        exe = builds[key]
        ids[key] = {"coreSha256": digest(exe.with_name("HarnessBridge.Core.dll").read_bytes()),
                    "mcpSha256": digest(exe.with_suffix(".dll").read_bytes()), "exeSha256": digest(exe.read_bytes())}
    return ids


def run(args):
    root = args.out.absolute()
    builds = {name: getattr(args, name).absolute() for name in ROUTES}
    versions = inspect_builds(builds)
    root.mkdir(parents=True, exist_ok=False)
    seed = secrets.token_hex(8)
    orders = {"A": ROUTES, "B": ROUTES[::-1]}
    manifest = {"surface": "protocol", "scenario": "two_mailbox_clients_shared_file", "modelCalls": 0,
                "nexusMode": args.nexus_mode,
                "seed": seed, "bytesPerFile": 1024, "clock": "time.perf_counter_ns",
                "os": platform.platform(), "python": platform.python_version(),
                "node": subprocess.check_output(["node", "--version"], text=True).strip(), "builds": versions,
                "orders": orders, "warmupPerDirectionPerBatch": args.warmup,
                "measuredPerDirectionPerBatch": args.rounds, "directions": DIRECTIONS}
    (root / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    rows, errors = [], {}
    with (root / "samples.jsonl").open("x", encoding="utf-8", buffering=1) as output:
        for batch, order in orders.items():
            for route in order:
                local = root / batch / route
                files = local / "artifacts"
                files.mkdir(parents=True)
                try:
                    with ExitStack() as stack:
                        actors = start_pair(route, builds[route], local, stack, args.nexus_mode)
                        for i in range(args.warmup + args.rounds):
                            directions = DIRECTIONS if (i + (batch == "B")) % 2 == 0 else DIRECTIONS[::-1]
                            for direction in directions:
                                pair = f"{seed}/{batch}/{i}/{direction}"
                                token = hashlib.sha256(pair.encode()).hexdigest()[:20]
                                sample = {"surface": "protocol", "pair": pair, "route": route, "batch": batch,
                                          "direction": direction, "warmup": i < args.warmup, "ticksNs": {}}
                                try:
                                    round_trip(actors, direction, files, token, sample)
                                    sample["outcome"] = "ok"
                                except Exception as error:
                                    sample.update(outcome="failed", error=str(error)[:900])
                                    raise
                                finally:
                                    output.write(compact(sample) + "\n")
                                    rows.append(sample)
                except Exception as error:
                    errors[f"{batch}/{route}"] = str(error)[:900]
                verified = sum(row["outcome"] == "ok" for row in rows if row["batch"] == batch and row["route"] == route)
                print(f"{batch}/{route}: {verified} verified including warmups", flush=True)
    groups, batches = {}, {}
    for route in ROUTES:
        groups[route], batches[route] = {}, {}
        for direction in DIRECTIONS:
            measured = [r for r in rows if r["route"] == route and r["direction"] == direction and not r["warmup"]]
            groups[route][direction] = stats(measured, args.rounds * len(orders))
            batches[route][direction] = {b: stats([r for r in measured if r["batch"] == b], args.rounds) for b in orders}
    summary = {"surface": "protocol", "modelCalls": 0, "groups": groups, "batches": batches, "errors": errors}
    (root / "summary.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    return 1 if errors else 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for binary in ROUTES:
        parser.add_argument("--" + binary, type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--nexus-mode", choices=("shared", "stdio"), default="shared",
                        help="Shared loopback service with direct Codex HTTP and the official Antigravity stdio bridge, or two stdio fixture runtimes")
    parser.add_argument("--rounds", type=int, default=50, help="Measured round trips per direction in each of two batches")
    parser.add_argument("--warmup", type=int, default=10)
    options = parser.parse_args()
    if options.rounds < 1 or options.warmup < 0:
        parser.error("rounds must be positive and warmup nonnegative")
    raise SystemExit(run(options))
