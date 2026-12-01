using System.Text.Json;

namespace HarnessBridge;

internal sealed record PendingStart(string Ticket,string Draft,string Agent,string Chat,int Attempt,long QueuedAt,int? LastDenialStep);

internal sealed partial class DispatchCatalog
{
    internal List<PendingStart> PendingAntigravityStarts(string? draft=null) => InTransaction(tx=>Select(tx,"""
        SELECT w.ticket,w.draft,w.agent,w.chat,w.attempts,
            COALESCE((SELECT e.at FROM progress_events e WHERE e.draft=w.draft AND e.agent=w.agent AND e.state='queued'
                      ORDER BY e.id DESC LIMIT 1),w.touched),
            (SELECT s.host_step FROM start_denials s WHERE s.ticket=w.ticket AND s.attempt<=w.attempts)
        FROM wakes w JOIN drafts d ON d.id=w.draft
        WHERE d.state='running' AND w.state IN ('sent','uncertain') AND w.attempts>0 AND length(w.chat)=36
          AND ($p0 IS NULL OR w.draft=$p0)
          AND EXISTS(SELECT 1 FROM json_each(d.spec,'$.Targets') t WHERE json_extract(t.value,'$.Agent')=w.agent
                     AND COALESCE(json_extract(t.value,'$.Host'),'antigravity')='antigravity')
          AND NOT EXISTS(SELECT 1 FROM continuations c WHERE c.ticket=w.ticket)
        """,r=>new PendingStart(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt32(4),r.GetInt64(5),
            r.IsDBNull(6)?null:r.GetInt32(6)),draft),true);

    internal bool RecordStartDenial(PendingStart start,StartPermissionDenial receipt) => InTransaction(tx=>
    {
        // A real claim, a retry or another observer may have won the race while the transcript was read.
        int changed=Execute(tx,"""
            INSERT INTO start_denials(ticket,attempt,server,at,host_step)
            SELECT w.ticket,w.attempts,$p4,$p5,$p6 FROM wakes w JOIN drafts d ON d.id=w.draft
            WHERE w.ticket=$p0 AND w.draft=$p1 AND w.chat=$p2 AND w.attempts=$p3 AND w.agent=$p7 AND d.state='running'
              AND w.state IN ('sent','uncertain') AND NOT EXISTS(SELECT 1 FROM continuations c WHERE c.ticket=w.ticket)
            ON CONFLICT(ticket) DO UPDATE SET attempt=excluded.attempt,server=excluded.server,at=excluded.at,host_step=excluded.host_step
            WHERE start_denials.attempt<excluded.attempt
               OR (start_denials.attempt=excluded.attempt AND start_denials.host_step<excluded.host_step)
            """,start.Ticket,start.Draft,start.Chat,start.Attempt,receipt.Server,receipt.At.ToUnixTimeMilliseconds(),receipt.HostStep,start.Agent);
        if (changed==0) return false;
        Execute(tx,"INSERT INTO progress_events(draft,agent,state,detail,at) VALUES($p0,$p1,'start_denied',$p2,$p3)",
            start.Draft,start.Agent,$"原聊天在宿主记录第 {receipt.HostStep} 步被拒绝调用 mcp({receipt.Server}/work_start)。",receipt.At.ToUnixTimeMilliseconds());
        return true;
    });
}

// A permission failure before work_start never reaches the MCP server. The Antigravity App records
// the requested calls and their host errors as separate steps within the same native tool batch.
internal sealed class AntigravityStartReceipts(string profile,string server)
{
    private readonly Dictionary<string,(int Attempt,long Length,DateTime Modified)> inspected=[];
    private long nextCheck;

    internal void Poll(DispatchCatalog catalog)
    {
        if (Environment.TickCount64<nextCheck) return;
        nextCheck=Environment.TickCount64+5000;
        Recover(catalog);
    }

    internal int Recover(DispatchCatalog catalog,string? draft=null)
    {
        var pending=catalog.PendingAntigravityStarts(draft);
        var current=pending.Select(p=>p.Ticket).ToHashSet(StringComparer.Ordinal);
        foreach (string key in inspected.Keys.Where(key=>!current.Contains(key)).ToArray()) inspected.Remove(key);
        int recorded=0;
        foreach (var start in pending)
        {
            if (!Guid.TryParseExact(start.Chat,"D",out var chat) || chat==Guid.Empty) continue;
            var file=new FileInfo(Path.Combine(profile,".gemini","antigravity","brain",chat.ToString("D"),
                ".system_generated","logs","transcript.jsonl"));
            try
            {
                if (!file.Exists) continue;
                var stamp=(start.Attempt,file.Length,file.LastWriteTimeUtc);
                if (inspected.TryGetValue(start.Ticket,out var last) && last==stamp) continue;
                using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var reader=new StreamReader(stream);
                foreach (var denial in ReadDenials(reader,start))
                    if (catalog.RecordStartDenial(start,denial)) recorded++;
                inspected[start.Ticket]=stamp;
            }
            catch (IOException) { } // The App can replace the compact transcript while writing a turn.
            catch (UnauthorizedAccessException) { } // Missing evidence leaves the dispatch awaiting a real claim.
        }
        return recorded;
    }

    private List<StartPermissionDenial> ReadDenials(TextReader reader,PendingStart start)
    {
        var denials=new List<StartPermissionDenial>();
        int lastDenialStep=start.LastDenialStep??-1;
        string permission=server+"/work_start";
        string expected=$"permission check failed for mcp \"{permission}\": user denied permission for mcp({permission})";
        // Host timestamps have second precision. The first ticket is unique. On retry, a same-second
        // ambiguous old result must not be attributed to the newer attempt.
        long since=start.Attempt==1 ? start.QueuedAt-start.QueuedAt%1000 : start.QueuedAt;
        int? lastStep=null;
        int remainingResults=0;
        DateTimeOffset callTime=default;
        while (reader.ReadLine() is {} line)
        {
            if (lastStep is null && !line.Contains("work_start",StringComparison.Ordinal)) continue;
            try
            {
                using var doc=JsonDocument.Parse(line);
                var row=doc.RootElement;
                if (row.ValueKind!=JsonValueKind.Object || !row.TryGetProperty("step_index",out var index) ||
                    index.ValueKind!=JsonValueKind.Number || !index.TryGetInt32(out int step) || step<0 ||
                    Text(row,"source")!="MODEL" || !row.TryGetProperty("created_at",out var time) ||
                    time.ValueKind!=JsonValueKind.String || !time.TryGetDateTimeOffset(out var at))
                { lastStep=null; continue; }
                string? type=Text(row,"type");
                if (type=="PLANNER_RESPONSE")
                {
                    lastStep=null;
                    if (Text(row,"status")=="DONE" && step>lastDenialStep &&
                        at.ToUnixTimeMilliseconds()>=since && MatchesBatch(row,start.Ticket,out remainingResults))
                    { lastStep=step; callTime=at; }
                    continue;
                }
                if (lastStep is null || step!=lastStep+1 || type!="GENERIC" || at<callTime || remainingResults<=0)
                { lastStep=null; continue; }
                lastStep=step;
                remainingResults--;
                if (Text(row,"status")=="ERROR" && Text(row,"error") is {} error &&
                    (error==expected || error.StartsWith(expected+"\n",StringComparison.Ordinal) ||
                     error.StartsWith(expected+"\r\n",StringComparison.Ordinal)))
                {
                    denials.Add(new(server,at,step));
                    lastDenialStep=step;
                    lastStep=null;
                }
            }
            catch (JsonException) { lastStep=null; }
        }
        return denials;
    }

    private bool MatchesBatch(JsonElement row,string ticket,out int resultCount)
    {
        resultCount=0;
        if (!row.TryGetProperty("tool_calls",out var calls) || calls.ValueKind!=JsonValueKind.Array) return false;
        resultCount=calls.GetArrayLength();
        int starts=0;
        bool matches=false;
        foreach (var call in calls.EnumerateArray())
        {
            bool parsed=DispatchCatalog.ReadMcpCall(call,server,out var name,out var args);
            if (name!="work_start") continue;
            starts++;
            matches=parsed && Text(args,"ticket")==ticket;
        }
        return starts==1 && matches;
    }

    private static string? Text(JsonElement row,string key) =>
        row.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString() : null;
}
