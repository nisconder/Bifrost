using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HarnessBridge.Checks;

internal static class QueuePerformanceCheck
{
    // The sidecar executable can come from another revision. Only its vendor endpoints are fixtures.
    internal static async Task<int> RunAsync(string root, string executable, string origin, int count)
    {
        if (origin is not ("codex" or "antigravity") || count is < 1 or > 10000)
            throw new ArgumentException("queue-perf DATA MCP_EXE codex|antigravity COUNT");
        string folder = Directory.CreateDirectory(Path.Combine(root, "workspace")).FullName;
        string shims = Directory.CreateDirectory(Path.Combine(root, "shims")).FullName;
        string chat = Guid.NewGuid().ToString("D");
        File.WriteAllText(Path.Combine(root, "fixture.json"), JsonSerializer.Serialize(new
            { folder, chat, dedicated = Guid.NewGuid().ToString("D") }));
        File.WriteAllText(Path.Combine(shims, "agentapi.cmd"),
            "@echo off\r\nif not \"%~1\"==\"send-message\" exit /b 2\r\nif not \"%~2\"==\"%HB_PERF_CHAT%\" exit /b 3\r\nexit /b 0\r\n");

        var catalog = new DispatchCatalog(root, origin: origin);
        string peer = catalog.Peer;
        var target = new ChatTarget("worker", chat, Host: peer);
        var candidates = new List<WorkspaceChat> { new(chat, DateTimeOffset.UtcNow) };
        catalog.ObserveChat(chat, [folder], null);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        start.Environment["PATH"] = shims;
        start.Environment["HB_PERF_CHAT"] = chat;
        start.Environment["HARNESSBRIDGE_CODEX_CLI"] = Environment.ProcessPath!;
        start.Environment["HB_TEST_CODEX"] = root;
        start.Environment.Remove("CODEX_THREAD_ID");
        foreach (var arg in new[] { "--antigravity-sidecar", "--data", root }) start.ArgumentList.Add(arg);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(root, DispatchCatalog.FileName(origin)), DefaultTimeout = 5 }.ToString());
        db.Open();
        using (var install = db.CreateCommand())
        {
            // Persist the transition so that a fast host acknowledgement cannot hide it from the observer.
            install.CommandText = """
                CREATE TABLE perf_claims (draft TEXT NOT NULL, ticket TEXT NOT NULL, chat TEXT NOT NULL);
                CREATE TRIGGER perf_claimed AFTER UPDATE OF state ON wakes
                WHEN OLD.state='queued' AND NEW.state='sending' BEGIN
                    INSERT INTO perf_claims VALUES (NEW.draft,NEW.ticket,NEW.chat);
                END;
                CREATE INDEX perf_claim_draft ON perf_claims(draft);
                """;
            install.ExecuteNonQuery();
        }
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(25 + 9 * count));
        var ct = timer.Token;
        using var child = Process.Start(start) ?? throw new IOException("Isolated sidecar failed to launch");
        string log = Path.Combine(root, "queue-samples.jsonl");
        var dispatch = new List<double>();
        var accepted = new List<double>();
        try
        {
            using var ready = db.CreateCommand();
            ready.CommandText = "SELECT beat FROM sidecar WHERE id=1";
            while (ready.ExecuteScalar() is null)
            {
                if (child.HasExited) throw new IOException("Isolated sidecar exited before its first heartbeat");
                await Task.Delay(10, ct);
            }
            using var writer = new StreamWriter(log) { AutoFlush = true };
            for (int i = 0; i < count + 1; i++)
            {
                var draft = catalog.SaveDraft("queue-perf", "lead", "queue baseline", "isolated fixture",
                    [new WorkItem("probe","worker","observe","nonce")], [target], null, null, folder, codexChats: candidates);
                // Bracket the durable transition on one clock; the sidecar may claim it before publish returns.
                long readyAt = Stopwatch.GetTimestamp();
                catalog.PublishApproved(catalog.Approve(draft.DraftId, draft.Revision));
                long publishedAt = Stopwatch.GetTimestamp();
                using var query = db.CreateCommand();
                query.CommandText = "SELECT ticket,chat FROM perf_claims WHERE draft=$id";
                query.Parameters.AddWithValue("$id", draft.DraftId);
                string ticket;
                while (true)
                {
                    using (var reader = query.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            ticket = reader.GetString(0);
                            if (reader.GetString(1) != chat || reader.Read()) throw new IOException("Wrong chat or duplicate native dispatch");
                            break;
                        }
                    }
                    await Task.Delay(4, ct);
                }
                long taken = Stopwatch.GetTimestamp();
                using var sent = db.CreateCommand();
                sent.CommandText = "SELECT state FROM wakes WHERE ticket=$t";
                sent.Parameters.AddWithValue("$t", ticket);
                using var sampleTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                sampleTimeout.CancelAfter(TimeSpan.FromSeconds(12));
                while ((string?)sent.ExecuteScalar() != "sent")
                {
                    sampleTimeout.Token.ThrowIfCancellationRequested();
                    if (child.HasExited) throw new IOException("Isolated sidecar exited before the native receipt");
                    await Task.Delay(5, sampleTimeout.Token);
                }
                long ack = Stopwatch.GetTimestamp();
                double toDispatch = Stopwatch.GetElapsedTime(readyAt, taken).TotalMilliseconds;
                double toAck = Stopwatch.GetElapsedTime(readyAt, ack).TotalMilliseconds;
                writer.WriteLine(JsonSerializer.Serialize(new { surface = "fixture", origin, target = peer, index = i,
                    temperature = i == 0 ? "first" : "hot", runId = draft.DraftId, readyTick = readyAt,
                    publishReturnedTick = publishedAt,
                    dispatchObservedTick = taken, hostAckObservedTick = ack, frequency = Stopwatch.Frequency,
                    dispatchMs = toDispatch, hostAckMs = toAck, targetMark = (string?)null, sourceReceived = (string?)null }));
                if (i > 0) { dispatch.Add(toDispatch); accepted.Add(toAck); }
                var board = new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject)));
                board.Join("worker", peer, new ProjectRoute(1, "fixture", "private-fixture"), draft.RunProject);
                catalog.Started(new WakeJob(ticket, draft.DraftId, "worker", chat));
                if (board.Next("worker",null).Assignment?.Work.Task.Id != "probe") throw new IOException("Fixture lost assignment");
                board.Finish("worker","probe",draft.DraftId);
                catalog.Reconcile();
                // Avoid phase-locking stimuli to a fixed scheduler period.
                await Task.Delay(Random.Shared.Next(10, 95), ct);
            }
            using var verify = db.CreateCommand();
            verify.CommandText = "SELECT count(*)=count(DISTINCT draft) FROM perf_claims";
            if (Convert.ToInt64(verify.ExecuteScalar()) != 1) throw new IOException("Duplicate queue dispatch");
            double Percentile(List<double> series, double p) => Math.Round(series.Order().ElementAt((int)Math.Ceiling(series.Count*p)-1), 3);
            string json = JsonSerializer.Serialize(new { surface = "fixture", origin, target = peer, samples = count,
                warmup = 1, dispatchP50Ms = Percentile(dispatch,.50), dispatchP95Ms = Percentile(dispatch,.95),
                hostAckP50Ms = Percentile(accepted,.50), hostAckP95Ms = Percentile(accepted,.95),
                observer = "monotonic upper bound: immediately before approval to observed durable claim and native fixture acknowledgement" });
            File.WriteAllText(Path.Combine(root,"queue-summary.json"), json);
            Console.WriteLine(json);
            Console.WriteLine(log);
            return 0;
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree:true);
            await child.WaitForExitAsync();
        }
    }
}
