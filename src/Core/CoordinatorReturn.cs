using System.Text.Json;

namespace HarnessBridge;

internal sealed record CoordinatorNotice(string Draft,string Chat,long Signal);

internal sealed partial class DispatchCatalog
{
    // The tool identity and arguments come from Antigravity's native hook, never from a user message or chat title.
    internal static bool ReadBridgeCall(JsonElement call,out string? name,out JsonElement args) =>
        ReadMcpCall(call,AntigravitySidecar.ConfiguredServerName,out name,out args) &&
        name is "plan_execute" or "project_plan" or "project_join";

    internal static bool ReadMcpCall(JsonElement call,string server,out string? name,out JsonElement args)
    {
        name=null; args=default;
        if (Field(call,"name")!="call_mcp_tool" || !call.TryGetProperty("args",out var tool) || Field(tool,"ServerName")!=server) return false;
        name=Field(tool,"ToolName");
        if (name is null || !tool.TryGetProperty("Arguments",out args)) return false;
        try { if (args.ValueKind==JsonValueKind.String) args=JsonSerializer.Deserialize<JsonElement>(args.GetString()!); }
        catch (JsonException) { return false; } // The host's compact transcript can truncate long call arguments.
        return args.ValueKind==JsonValueKind.Object;
    }

    private static string? Field(JsonElement obj,string key)
    {
        if (obj.ValueKind!=JsonValueKind.Object || !obj.TryGetProperty(key,out var val) || val.ValueKind!=JsonValueKind.String) return null;
        string? raw=val.GetString();
        if (raw?.StartsWith('"')!=true || !raw.EndsWith('"')) return raw;
        try { return JsonSerializer.Deserialize<string>(raw); } catch (JsonException) { return raw; }
    }

    internal bool ObserveExecution(JsonElement call,string chat)
    {
        if (!ReadBridgeCall(call,out string? name,out var args)) return false;
        string? requested=Field(args,"draftId"),project=Field(args,"project"),workspace=Field(args,"workspace");
        string? role=Field(args,"agent"),scope=Field(args,"member")?.Split('.',2)[0];
        return InTransaction(tx=>
        {
            var plans=Select(tx,"SELECT id FROM drafts WHERE state IN ('running','complete')",r=>r.GetString(0));
            foreach (var id in plans)
            {
                var d=ReadDraft(tx,id);
                if (d.Content.CoordinatorHost!="antigravity") continue;
                bool match=name switch
                {
                    "plan_execute" when requested is not null => id==requested && args.TryGetProperty("revision",out var rev) && rev.TryGetInt32(out var n) && n==d.Revision,
                    "plan_execute" => d.Content.PublishedBoard && project==d.RunProject && workspace is not null && CodexAppServer.SameFolder(d.Content.Workspace,workspace),
                    "project_plan" => d.Content.PublishedBoard && scope==ProjectCoordinator.ProjectScope(d.RunProject) && Field(args,"plan")==d.Content.Plan,
                    _ => project==d.RunProject && role==d.Content.Coordinator
                };
                if (!match) continue;
                Execute(tx,"INSERT INTO coordinator_returns(draft,chat) VALUES($p0,$p1) ON CONFLICT(draft) DO NOTHING",id,chat);
                bool matches=Scalar(tx,"SELECT 1 FROM coordinator_returns WHERE draft=$p0 AND chat=$p1",id,chat) is not null;
                if (matches && d.State=="complete")
                {
                    ScheduleFinalReturn(tx,id);
                    Execute(tx,"UPDATE progress_pages SET final=0 WHERE draft=$p0",id);
                }
                return matches;
            }
            return false;
        });
    }

    internal void IdleCoordinator(string chat,bool idle,bool runningOnly=false)
    {
        int changed=InTransaction(tx=>Execute(tx,"UPDATE coordinator_returns SET idle=$p1 WHERE chat=$p0 AND idle!=$p1 AND ($p2=0 OR draft IN (SELECT id FROM drafts WHERE state='running'))",
            chat,idle?1:0,runningOnly?1:0));
        if (idle && changed>0) DispatchSignal.Notify(root,DispatchChannel.Returns);
    }

    private static void ScheduleFinalReturn(Microsoft.Data.Sqlite.SqliteTransaction tx,string id) =>
        Execute(tx,"INSERT OR IGNORE INTO final_return_due(draft,due) SELECT draft,$p1 FROM coordinator_returns WHERE draft=$p0",id,Now+15_000);

    internal CoordinatorNotice? ClaimReturn(IReadOnlyCollection<string>? busyChats=null)
    {
        var waits=InTransaction(tx=>Select(tx,"""
            SELECT c.draft,c.chat,c.signal,f.due,c.idle FROM coordinator_returns c LEFT JOIN final_return_due f ON f.draft=c.draft
            WHERE c.due<=$p0 AND (c.idle=1 OR f.due<=$p0) ORDER BY c.due,c.draft
            """,r=>(Notice:new CoordinatorNotice(r.GetString(0),r.GetString(1),r.GetInt64(2)),FinalDue:r.IsDBNull(3)?(long?)null:r.GetInt64(3),Idle:r.GetBoolean(4)),Now),true);
        foreach (var (item,finalDue,idle) in waits)
        {
            if (busyChats?.Contains(item.Chat)==true) continue;
            var draft=ReadDraft(item.Draft);
            var board=Board(draft,true);
            long signal=board.ReturnSignal(draft.Content.Coordinator);
            if (signal<=item.Signal)
            {
                if (finalDue.HasValue) InTransaction(tx=>Execute(tx,"DELETE FROM final_return_due WHERE draft=$p0 AND due=$p1",item.Draft,finalDue));
                continue;
            }
            if (!idle && finalDue.HasValue && board.HasLiveReader(draft.Content.Coordinator)) continue;
            if (InTransaction(tx=>
            {
                int claimed=Execute(tx,"""
                    UPDATE coordinator_returns SET signal=$p1,idle=0,state='sending' WHERE draft=$p0 AND signal<$p1 AND
                    (idle=1 OR EXISTS(SELECT 1 FROM final_return_due WHERE draft=$p0 AND due<=$p2))
                    """,item.Draft,signal,Now);
                if (claimed>0) Execute(tx,"DELETE FROM final_return_due WHERE draft=$p0",item.Draft);
                return claimed;
            })==1) return item with { Signal=signal };
        }
        return null;
    }

    internal void RecordReturn(CoordinatorNotice notice,string state) => InTransaction(tx=>
        Execute(tx,"UPDATE coordinator_returns SET state=$p2,signal=CASE WHEN $p2='queued' THEN $p1-1 ELSE signal END,idle=CASE WHEN $p2='queued' THEN 1 ELSE idle END,due=$p3 WHERE draft=$p0 AND signal=$p1",
            notice.Draft,notice.Signal,state,state=="queued"?Now+5000:0));
}
