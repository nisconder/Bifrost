# Dispatch benchmarks

Run the Windows Release build on a single machine. Give each tool a separate test profile, workspace and pair of bound chats. Record the host builds, model, effort, permissions, offered directions and power mode for every batch. Use synthetic aliases for chat IDs in shared logs. The trace database and files stay outside the application data directory.

## Queue fixture

Publish the Checks project and the MCP project to separate directories. Pass the MCP executable from the revision under test. Use the Checks driver built against that revision so the producer and sidecar implement the same notification behavior. For badd75d the new Checks sources can run against the original Core and unmodified MCP binaries.

```powershell
dotnet publish tests/Checks/Checks.csproj -c Release -o artifacts/bench/checks
dotnet publish src/Mcp/Mcp.csproj -c Release -o artifacts/bench/mcp
$probe = './artifacts/bench/checks/HarnessBridge.Checks.exe'
$mcp = './artifacts/bench/mcp/HarnessBridge.Mcp.exe'
& $probe queue-perf ./artifacts/bench/runs $mcp codex 300
& $probe queue-perf ./artifacts/bench/runs $mcp antigravity 300
```

Each invocation creates a private data root. A real sidecar consumes durable approvals. Both native endpoints are local deterministic fixtures. The producer is a separate process. Its monotonic clock brackets the commit. `readyTick` immediately precedes approval, `publishReturnedTick` follows publication, and `dispatchObservedTick` is the first read of the durable queue claim. Reported dispatch latency therefore includes publication work and observer delay and gives an upper bound on commit-to-claim latency. The raw timestamps also allow comparison with older runs measured after publication returned. The first sample is marked `first` and excluded from warm percentiles. Results go to `queue-samples.jsonl` and `queue-summary.json` in the reported directory.

For the three-build comparison, run the release, previous candidate and fixed candidate in that order for each origin, then reverse the entire order in batch B. Use one warmup per cell. The project-routing run measured 25 approvals per cell, the receipt recovery run measured 50, and the SQLite wait comparison measured 150. Check that each producer's Core DLL matches its sidecar's Core SHA-256 and each driver writes `publishReturnedTick`. Recalculate all timestamps and percentiles with `python tests/Benchmarks/verify_queue.py PATH_TO_QUEUE_ZIP`.

To isolate SQLite write contention, run the following command for the old, new, new and old builds in order, each time with a fresh output directory.

```powershell
python tests/Benchmarks/peers/sqlite_contention.py --adapter PATH_TO_MCP_EXE --out FRESH_DIRECTORY
```

An independent SQLite connection acquires a writer lock before the ordinary stdio client sends a project note. The lock durations cycle through 0, 25 and 75 ms. Each run compares the returned sequence and committed note with the expected text, and records the actual release time relative to the start of the call. The first three samples warm the three conditions. The remaining 33 contribute to the percentiles.

## Original-chat round trip

`perf_trace.py` requires Python 3.10+ and uses the standard library. Each call uses the same machine and boot. `begin` is the test stimulus. The target's first observed action records `target_mark`. The target writes a small file containing the task nonce followed by a single UTF-8 LF, records `artifact_ready`, and sends its path and SHA-256 via the product under test. Only the originating chat, after reading the reply and verifying the actual file, records `source_received`. Check the claimed aliases against native host receipts separately. The recorder checks marker order and bytes. It does not establish the identity of a shell process.

`Prepare-DesktopPerf.ps1` writes a local copy of `perf_trace.py`, `.codex/config.toml` and `.agents/mcp_config.json` into the dedicated test workspace. Run the recorder from that directory. Ask each original chat to call `bridge_capabilities` on both versioned servers before starting the crossover. Check the actual chat receipts even when the configuration lists both servers as enabled. Keep mixed-build deliveries and missing timer stages visible in the qualification report. [Antigravity workspace discovery](https://antigravity.google/docs/customization-discovery/)

Each new profile derives its two MCP names from the absolute paths of its task databases. Codex, Antigravity and the dispatch sidecar all receive the same name for a given database. To rotate the candidate executable, pass the former path as `-PreviousCandidateExe` together with `-Workspace`, `-BaselineExe` and `-CandidateExe`. The names and project permissions survive binary rotation. Existing profiles with the old short names keep those names on ordinary reruns. To migrate one, remove its benchmark sidecar registrations, rerun preparation with `-MigrateServerNames`, and register the generated sidecars again. Apply the desired tool grants to the new names in that project. Preparation checks the previous generated contents before updating any file.

On Windows, check the registered Antigravity project if its chat reports a workspace starting with two backslashes before the drive letter. The local form of the URI is `file:///C:/...`. The following PowerShell example uses the IDs of the existing benchmark project and its two dedicated sidecars. Omit the service flags for sidecars that have not been registered.

```powershell
$scope = @($workspace, $projectId, '--service-project', $baselineServiceProjectId,
           '--service-project', $candidateServiceProjectId)
python tests/Checks/desktop_perf_sidecars.py check-workspace @scope
# Apply after confirming that the report identifies the intended project and folder.
python tests/Checks/desktop_perf_sidecars.py repair-workspace @scope
python tests/Checks/desktop_perf_sidecars.py check-workspace @scope
```

A second check should report `wouldChange: 0`. Existing chats can retain their creation-time workspace. Compare the original chat's active workspace with the project's registration before counting a sample. Check the tool names each actual chat exposes against the exact names in that workspace’s `.agents/mcp_config.json`. The current `bridge_capabilities` reports the loaded Core module ID and task data directory. Older builds require separate process and binary provenance. If the host explicitly denies a call, record the server and tool, keep the original ticket and wait for the project owner's authorization before retrying. A native delivery receipt, tool discovery and an owner's completion are separate observations. [Antigravity tool permissions](https://antigravity.google/docs/permissions)

Antigravity uses the registered sidecar's `projectId` to choose the project where it creates a chat. Multiple projects can mount the same directory and have different tool permissions. After registering the sidecars, run `python tests/Checks/desktop_perf_sidecars.py check-targets WORKSPACE PROJECT_ID`. Both registered targets must match the approved benchmark project. `--service-project` checks the auxiliary service registrations. The generated sidecars pin the selected chat project with `HARNESSBRIDGE_ANTIGRAVITY_PROJECT_ID`. Builds with the project check also verify the current host registration immediately before requesting a new conversation. [Antigravity sidecar project selection](https://antigravity.google/docs/sidecars)

Antigravity matches permissions to both the server and the tool. The original worker uses `work_start`, `work_next` and `work_finish` on the workspace's candidate server to accept and deliver a task. Read-only build qualification additionally calls `bridge_capabilities` on each measured server. A project owner can allow these exact `mcp(server/tool)` actions in the original chat’s project. [Project permission scope](https://antigravity.google/docs/projects#scoped-settings-and-permissions) · [MCP rule matching](https://antigravity.google/docs/permissions)

Bind each dispatch to the server named in its original prompt. Older prompts can be matched from the originating draft. Version discovery is a separate qualification step. If a build changes during an outstanding dispatch, record the delivery and claim builds separately and exclude that recovery from single-build timing.

When a native creation command has already succeeded but the chat ID is missing, the sidecar can recover the ID from its own host events on restart. With the service stopped, the same reconciliation is available for one original draft. Set `HARNESSBRIDGE_MCP_SERVER` to the exact server that issued the initial prompt and run `HarnessBridge.Mcp.exe --recover-created-chat DRAFT_ID SIDECAR_ID --data EXISTING_DATA_DIR`. This updates the route and progress page. Delivery attempts and task claims retain their recorded values.

The progress monitor checks the original Antigravity chat for a host refusal of its exact `work_start` call. With the service offline, set the same server name and run `HarnessBridge.Mcp.exe --recover-start-denial DRAFT_ID --data EXISTING_DATA_DIR`. This records the matching tool, native step and timestamp on the original progress page. Count owner claims and completed handoffs from the project board. A recorded refusal can be retried on the same ticket after authorization in that chat’s project.

For a reverse dispatch, the originating chat can return its `work_next` or `plan_status` completion event and the verified file digest through the existing bridge. This lets the observer verify both owners' receipts using the project workspace and the bridge. An optional timing operation declined by the host leaves a missing stage. The usual file handoff and independent hash check can still complete.

```powershell
$trace = './tests/Checks/perf_trace.py'
$db = './artifacts/bench/live.sqlite'
python $trace begin $db --run run01 --tool Bifrost --build candidate --workspace . --direction codex-to-agy --source-thread source-A --target-thread target-B --task nonce01 --batch A --surface desktop --temperature hot
python $trace mark $db --run run01 --phase target_mark --thread target-B
# After the target has written nonce01 + LF in nonce01.txt:
python $trace mark $db --run run01 --phase artifact_ready --thread target-B --artifact ./nonce01.txt
# After the source chat receives the reply and verifies the artifact:
python $trace mark $db --run run01 --phase source_received --thread source-A --artifact ./nonce01.txt
python $trace report $db --out ./artifacts/bench/report
```

Also record `dispatch`, `host_ack` and `page_visible` where observable. A missing stage stays missing. `mark --phase failed --outcome REASON` records an explicit failure. Replaying a phase with the same attempt and payload is idempotent. A distinct delivery attempt takes `--attempt N`. Optional observed model call and token counts belong to `source_received`; the report counts how many samples supplied usage. Keep transcripts and pairing credentials out of the shared report.

Reports contain per-attempt events, per-sample missing stages and outcomes, and grouped distributions. Read `observedMs` as measurements only where that phase exists. Use `deadlineScoredRoundTripMs` together with success rate for comparison. An unsuccessful sample is charged the full 120-second observation budget; pending samples prevent a scored percentile. Use separate batches for cold starts, permission gates, transport fixtures and real desktop traffic. Compare each direction with the same input and target topology, alternating tool order. Acknowledgement alone never completes a sample.
