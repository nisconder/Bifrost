# Peer Benchmarks (`tests/Benchmarks/peers`)

These drivers measure Bifrost and three fixed upstream implementations.

1. **`pironjulien/NexusRelay` `v1.18.0`** (`2ca2a8d3a5b18aeaa728089673068957f4e76692`) — Windows desktop round-trip peer.
2. **`iambashar/agent-intercom` `v0.2.6`** (`80979b28d6c76643212c5101653000b23c2c18fa`) provides a file mailbox and separate CLI push tooling.
3. **`kingrichsound/agy-whip-codex` `v1.5.2`** dispatches and follows up on native Codex jobs.

Original-chat traces and the initial CLI smoke test use the `tests/Checks/perf_trace.py` event schema. The paired mailbox benchmark records six monotonic ticks and each product's request ID in a `surface=protocol` sample. Routes that never started have zero attempts and undefined success rate and P95.

## Native Codex dispatch on Windows

Verify the 208 published receipts and recompute the pooled percentiles with Python's standard library.

```powershell
python tests/Benchmarks/peers/verify_codex_dispatch.py tests/Benchmarks/results/windows-codex-dispatch-2026-12-05.zip
```

For a fresh run, build the Release checks with the .NET 10 SDK. Set `$peer` to the extracted agy-whip-codex release directory containing `src/server.mjs` and its bundled dependencies, and `$baseline` to the extracted Bifrost v0.1.2 MCP executable. The upstream v1.5.2 ZIP SHA-256 is `319736ba8c0135f585b2d7018effbee5cda5efe827b6e5c0db9760b30f48f1f5`. Git and Node must be on PATH. Each batch gets a fresh Git workspace and data directory. Both products use the same local RPC fixture. The four calls below illustrate batch 1. For batch 2 repeat them in reverse order with new `report2-*` output directories.

```powershell
dotnet build tests/Checks/Checks.csproj -c Release
$driver = 'tests/Benchmarks/peers/codex_dispatch_compare.py'
$fixture = 'tests/Checks/bin/Release/net10.0-windows/HarnessBridge.Checks.exe'
$candidate = 'src/Mcp/bin/Release/net10.0/HarnessBridge.Mcp.exe'
$out = 'artifacts/bench/native-dispatch'
python $driver --fixture $fixture --peer $peer --output "$out/report1-new-job"
python $driver --fixture $fixture --peer $peer --followup --output "$out/report1-same-job"
python $driver --fixture $fixture --bifrost $baseline --output "$out/report1-baseline"
python $driver --fixture $fixture --bifrost $candidate --output "$out/report1-candidate"
```

After both batches run the two idle probes, then package and check the samples.

```powershell
python $driver --fixture $fixture --bifrost $candidate --count 2 --idle-seconds 36 --output "$out/report-idle-candidate"
python $driver --fixture $fixture --peer $peer --count 2 --idle-seconds 36 --output "$out/report-idle-peer"
python tests/Benchmarks/peers/verify_codex_dispatch.py "$out/result.zip" --pack $out
```

## Paired mailbox and closed-board benchmarks

The default run uses two Bifrost Release builds, the official NexusRelay Windows x64 executable, and the pinned agent-intercom checkout. The NexusRelay release archive has SHA-256 `99864e87465c84966e9dee5b3a17dc8d8c34fb815d55d5143471f6e1a13743bf`. The driver verifies the extracted executable and upstream Node server, creates isolated data directories and opens temporary loopback ports. Both NexusRelay topologies use its upstream `--protocol-fixture` mode. The clients send file references, correlate requests and replies, and check the actual 1 KiB files. Desktop apps, personal profiles and model turns are outside this benchmark.

From the repository root, substitute your four build paths and choose a fresh output directory for each run.

```powershell
$builds = @('--baseline','PATH/old/HarnessBridge.Mcp.exe','--candidate','PATH/new/HarnessBridge.Mcp.exe','--nexus','PATH/NexusRelay.exe','--intercom','PATH/agent-intercom')
python tests/Benchmarks/peers/mailbox_compare.py @builds --out artifacts/bench/mailbox-shared
python tests/Benchmarks/peers/mailbox_compare.py @builds --nexus-mode stdio --out artifacts/bench/mailbox-stdio
python tests/Benchmarks/peers/verify_mailbox.py artifacts/bench/mailbox-shared --files
python tests/Benchmarks/peers/reopen_check.py --build PATH/new/HarnessBridge.Mcp.exe --cycles 20 --out artifacts/bench/closed-board
```

Each complete run contains 800 timed round trips and 160 warm-ups. The shared configuration uses the HTTP service, the Codex HTTP endpoint and NexusRelay's stdio bridge on the other side. The stdio configuration runs two separate upstream runtimes pointing at one message directory. The closed-board test reuses one project and two adapters across twenty T9 → T10 cycles. The evidence archive includes both complete runs and the earlier partial run with a baseline connection failure. Extract the archive and run `verify_mailbox.py` against `nexus-shared` or `nexus-stdio` to recalculate the percentiles and expected file hashes. The optional `--files` switch also checks a local run's original files. [Benchmarks and interpretation](../../../docs/benchmark-results.md) · [Raw samples](../results/windows-protocol-2026-11-30.zip)

The December 1 shared-service run compares the SQLite wait fix against the same release and upstream builds. Extract its three files into one directory and pass that directory to `verify_mailbox.py` to recalculate the results. [December 1 protocol samples](../results/windows-protocol-2026-12-01.zip)

## Applicability & Route Audit (Observed on This Windows Machine)

The initial desktop preflight on 2026-11-30 observed the following.

- Antigravity Desktop `2.36.0.0` and Codex Desktop `26.1120.6357.0` with primary runtime `26.1123.915.0`.
- The initial probe used Node.js `v24.22.1` and Python `3.14.7`. The paired mailbox runs used Node.js `v24.22.3` and Python `3.13.13`.
- Desktop/debug ports `9223`, `9227` and `16181` were closed at the time of preflight.

| Tool & Pinned Version | Intended Role | Codex Wake Mechanism | Antigravity Wake Mechanism | Multi-Project / Same-Name Routing | Windows Real-Machine Status |
| --- | --- | --- | --- | --- | --- |
| **Bifrost** (`badd75d` / candidate) | Windows desktop Codex ↔ Antigravity | Native Codex App Server (`thread/resume`, `turn/start`) / desktop `codex queue` | Native Antigravity sidecar (`agentapi send-message`) | Canonical workspace-path binding + per-chat ordered queue | Native host interfaces; no CDP/DOM input |
| **NexusRelay** `v1.18.0` (`2ca2a8d3`) | Windows desktop Codex ↔ Antigravity | Codex debugging port 9223 and composer input, implemented in `native/AppLifecycle.cs` and `native/AppAutomation.cs` | Native Antigravity sidecar in `native/NativeSidecar.cs` | One configured execution project and a chat per topic | Shared service and two-stdio protocol runs completed. Original desktop chats had zero attempts. |
| **agent-intercom** `v0.2.6` (`80979b28`) | File mailbox and CLI push | POSIX socket in `codex-ws.js` | POSIX registration script and push daemon | Flat mailbox name | The stdio mailbox completed both protocol runs. The live push tooling relies on POSIX facilities unavailable on this Windows setup. |

## Exact Failure Reasons Recorded

1. **NexusRelay `v1.18.0` Windows Desktop (`surface=desktop`, `scenario=roundtrip`)**:
   - The original-chat route uses Codex debugging and composer input. Those actions were outside the requested native-desktop workflow. The later protocol tests used the verified release executable with desktop wake disabled.
2. **agent-intercom `v0.2.6` Live Push (`surface=cli`, `scenario=cli_live_push`)**:
   - `agy-to-codex`: `win32_codex_ws_process_getuid_missing_and_unix_socket_absent` — verified directly on Node.js `v24.22.1`: `require('./codex-ws.js').daemonSocks()` throws `TypeError: process.getuid is not a function`.
   - The Codex-to-Antigravity live push relies on a POSIX shell hook, process utilities and an unsupported Windows service manager. The protocol benchmark starts only `node server.js`.
   - Upstream test suite on `win32`: `test/roundtrip.test.js` **5/5 PASS**; `test/codex-ws.test.js` and `test/pushd.test.js` **FAIL** (`ENOENT: no such file or directory, mkdtemp '/tmp/am-*'`).

## Observed Raw Samples (Collected Under `work/perf-c8dfe25d/peers/`)

1. **Environment & route probe**: `probe-report.json` (real Windows port scan + `agent-intercom` `win32` push probe).
2. **Preflight-blocked / platform-inapplicable routes (0 real attempts, NOT scored as 0% failure)**:
   - `unavailable-routes/unavailable-routes.json` (`syntheticTraceEventsGenerated: 0`).
   - `NexusRelay v1.18.0` (`surface=desktop`, `scenario=roundtrip`): `codex-to-agy` and `agy-to-codex` each report `plannedSlots=5`, `attemptedSamples=0`, `status="not_tested"`, `successRate=null (N/A)`, `p95Ms=null (N/A)`.
   - `agent-intercom v0.2.6` (`surface=cli`, `scenario=cli_live_push`): `codex-to-agy` and `agy-to-codex` each report `plannedSlots=5`, `attemptedSamples=0`, `status="not_applicable"`, `successRate=null (N/A)`, `p95Ms=null (N/A)`.
3. **`agent-intercom v0.2.6` isolated MCP stdio mailbox (`surface=cli`, `scenario=mcp_mailbox_polling_only_no_model`, `noModelTurn=true`, 5 rounds/direction, NO model turn and NO live push)**:
   - `intercom-cli-mailbox-v2/report/{events.jsonl, samples.jsonl, summary.json}`
   - 10/10 rounds verified by `<nonce>\n` SHA-256 across two independent Node.js stdio processes (4 MCP calls/round, no model turn). Excluded from Windows desktop ranking and kept separate from `cli_live_push`.

## Reproducible Commands

### 1. Run Driver Unit Tests
```powershell
python -m unittest discover -s tests/Benchmarks/peers -p "test_*.py" -v
```
To include the real `agent-intercom` MCP stdio integration test, set `HB_TEST_INTERCOM_DIR` to a pinned `80979b28d6c76643212c5101653000b23c2c18fa` checkout.

### 2. Probe Route Availability (Non-Destructive)
```powershell
python tests/Benchmarks/peers/peer_bench.py probe --intercom-dir <path-to-agent-intercom-v0.2.6> --out artifacts/bench/peers/probe-report.json
```

### 3. Generate Isolated Test Profile & Fixed-Length Nonce Tasks
```powershell
python tests/Benchmarks/peers/peer_bench.py init-profile artifacts/bench/peers/profile --rounds 5
```
This creates `nexus-relay.isolated.json` (`NEXUS_RELAY_HOME` outside `~/.nexus`, `NEXUS_RELAY_UPDATE_CHECK=0`, port `16281`), `agent-intercom.isolated.json` (`AGENT_MAIL_DIR` outside `~/.agent-mail`), and `smoke-tasks.json` (identical short prompt length per direction, random nonce, `<nonce>\n` file contract).

### 4. Run `agent-intercom v0.2.6` Isolated CLI Mailbox Smoke (5 Rounds/Direction)
```powershell
python tests/Benchmarks/peers/peer_bench.py smoke-intercom-cli --intercom-dir <path-to-agent-intercom-v0.2.6> --out artifacts/bench/peers/intercom-cli-mailbox --rounds 5
```

### 5. Reproducible Steps for Authorized Windows Desktop `NexusRelay v1.18.0` Runs (5-Round Smoke / 50-Round AB/BA Formal)
Only run when the user explicitly authorizes a dedicated test Windows profile with Codex debugging port & NexusRelay plugin:
1. Download `NexusRelay-win-x64.zip` and `SHA256SUMS.txt` from `v1.18.0` (`2ca2a8d3`), verify SHA-256 and `gh attestation verify NexusRelay-win-x64.zip --repo pironjulien/NexusRelay`.
2. Start `NexusRelay.exe --http 16281` with the isolated `NEXUS_RELAY_HOME` and `NEXUS_MCP_TOKEN` from `nexus-relay.isolated.json`.
3. In the dedicated test Codex & Antigravity profiles (identical host builds, model, effort, permissions as Bifrost), bind the `NexusRelay` project/Relay chat and verify `status()` reports both Codex port and Antigravity sidecar healthy.
4. For each task in `smoke-tasks.json` (alternating AB/BA batches for formal 50-round runs):
   - Call `python tests/Checks/perf_trace.py begin <db> --tool NexusRelay --build v1.18.0@2ca2a8d3 --surface desktop --temperature <cold|hot> ...`
   - Send the exact `prompt` from `smoke-tasks.json` via `send(to, text, topic)` and wait with `wait_reply(id)`.
   - Target chat records `target_mark`, writes `<nonce>\n` to `<workspace>/<nonce>.txt`, records `artifact_ready --artifact ...`, and replies with path + SHA-256 via `reply(id, text)`.
   - Originating chat verifies actual file SHA-256 on disk and records `source_received --artifact ... --calls <N> [--tokens <T>]`.
   - Generate `events.jsonl`, `samples.jsonl`, and `summary.json` via `python tests/Checks/perf_trace.py report <db> --out <out> --deadline 120`.
