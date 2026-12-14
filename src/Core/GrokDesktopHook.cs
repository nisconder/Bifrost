using System.Text.Json;

namespace HarnessBridge;

// Grok invokes these hooks in a real desktop conversation. The hook can offer an approved ticket;
// the chat still has to join, claim and submit through its own project-scoped MCP server.
public static class GrokDesktopHook
{
    private sealed class Registrations(string root,bool readOnly=false) : SqliteStore(root,"grok-listeners.sqlite",readOnly)
    {
        internal void Register(string folder,string server,string agent,string chat)
        {
            InTransaction(tx=>
            {
                Execute(tx,"CREATE TABLE IF NOT EXISTS listener(folder TEXT,server TEXT,agent TEXT,chat TEXT,PRIMARY KEY(folder,server,agent))");
                Execute(tx,"CREATE TABLE IF NOT EXISTS offered(folder TEXT,server TEXT,agent TEXT,chat TEXT,generation TEXT,signal TEXT,prompt TEXT,at INTEGER,PRIMARY KEY(folder,server,agent,signal),UNIQUE(chat,generation,folder,server,agent))");
                return Execute(tx,"INSERT OR REPLACE INTO listener VALUES($p0,$p1,$p2,$p3)",folder,server,agent,chat);
            });
        }

        internal bool Enter(string folder,string server,string agent,string chat,string generation) => InTransaction(tx=>
        {
            if ((string?)Scalar(tx,"SELECT chat FROM listener WHERE folder=$p0 AND server=$p1 AND agent=$p2",folder,server,agent)!=chat) return false;
            Execute(tx,"CREATE TABLE IF NOT EXISTS standby(folder TEXT,server TEXT,agent TEXT,chat TEXT,generation TEXT,seen INTEGER,PRIMARY KEY(folder,server,agent))");
            return Execute(tx,"INSERT OR REPLACE INTO standby VALUES($p0,$p1,$p2,$p3,$p4,$p5)",folder,server,agent,chat,generation,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())==1;
        });
        internal bool Pulse(string folder,string server,string agent,string chat,string generation)=>InTransaction(tx=>
            Execute(tx,"UPDATE standby SET seen=$p5 WHERE folder=$p0 AND server=$p1 AND agent=$p2 AND chat=$p3 AND generation=$p4 AND EXISTS(SELECT 1 FROM listener l WHERE l.folder=standby.folder AND l.server=standby.server AND l.agent=standby.agent AND l.chat=standby.chat)",
                folder,server,agent,chat,generation,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())==1);
        internal void Leave(string folder,string server,string agent,string chat,string generation)=>InTransaction(tx=>
            Execute(tx,"DELETE FROM standby WHERE folder=$p0 AND server=$p1 AND agent=$p2 AND chat=$p3 AND generation=$p4",folder,server,agent,chat,generation));
        internal List<(string Agent,string Chat)> ListActive(string folder)=>InTransaction(tx=>
            Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='standby'") is null?[]:Select(tx,
                "SELECT s.agent,s.chat FROM standby s JOIN listener l USING(folder,server,agent,chat) WHERE s.folder=$p0 AND s.seen>=$p1",
                r=>(r.GetString(0),r.GetString(1)),folder,DateTimeOffset.UtcNow.AddSeconds(-15).ToUnixTimeMilliseconds()),true);
        internal List<(string Agent,string Signal,GrokDesktopObservation Seen)> Offers(string folder,string prefix)=>InTransaction(tx=>
            Scalar(tx,"SELECT 1 FROM pragma_table_info('offered') WHERE name='at'") is null?[]:Select(tx,
                "SELECT agent,signal,chat,at FROM offered WHERE folder=$p0 AND signal LIKE $p1 AND at IS NOT NULL ORDER BY at DESC",
                r=>(r.GetString(0),r.GetString(1),new GrokDesktopObservation("offered",r.GetString(2),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)))),folder,prefix+"%"),true);

        internal string? Offer(string folder,string server,string agent,string chat,string generation,string signal,string prompt)
            =>InTransaction(tx=>
            {
                if ((string?)Scalar(tx,"SELECT chat FROM listener WHERE folder=$p0 AND server=$p1 AND agent=$p2",folder,server,agent)!=chat) return null;
                var earlier=(string?)Scalar(tx,"SELECT prompt FROM offered WHERE folder=$p0 AND server=$p1 AND agent=$p2 AND chat=$p3 AND generation=$p4",folder,server,agent,chat,generation);
                if (earlier is not null) return earlier;
                if(Scalar(tx,"SELECT 1 FROM pragma_table_info('offered') WHERE name='at'") is null)Execute(tx,"ALTER TABLE offered ADD COLUMN at INTEGER");
                return Execute(tx,"INSERT OR IGNORE INTO offered(folder,server,agent,chat,generation,signal,prompt,at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)",folder,server,agent,chat,generation,signal,prompt,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())==1?prompt:null;
            });
    }

    internal static Dictionary<string,string> Active(string root,string? folder)=>
        folder is not null && File.Exists(Path.Combine(root,"grok-listeners.sqlite"))?
        new Registrations(root,true).ListActive(OperatingSystem.IsWindows()?DispatchCatalog.Folder(folder).ToUpperInvariant():DispatchCatalog.Folder(folder))
            .GroupBy(p=>p.Agent).Where(g=>g.Select(p=>p.Chat).Distinct().Count()==1).ToDictionary(g=>g.Key,g=>g.First().Chat):[];

    internal static void IncludeOffers(string root,string origin,PlanProgress p,Dictionary<string,GrokDesktopObservation> observations)
    {
        if(p.Workspace is not {} folder || !File.Exists(Path.Combine(root,"grok-listeners.sqlite")))return;
        string prefix=origin+"/"+p.DraftId+"/";
        var signals=(p.Tasks??[]).Where(t=>t.State=="queued").Select(t=>prefix+t.Task.Id+"/"+t.Timing?.Ready?.Event).ToHashSet();
        if(signals.Count==0)return;
        foreach(var entry in new Registrations(root,true).Offers(OperatingSystem.IsWindows()?DispatchCatalog.Folder(folder).ToUpperInvariant():DispatchCatalog.Folder(folder),prefix))
            if(signals.Contains(entry.Signal) && (!observations.TryGetValue(entry.Agent,out var saved) || saved.At<entry.Seen.At))
                observations[entry.Agent]=entry.Seen;
    }

    private static string? Field(JsonElement obj,string name)=>CodexAppServer.StringField(obj,name);

    private static JsonElement Payload(JsonElement value)
    {
        for (int level=0;level<5;level++)
        {
            if (value.ValueKind==JsonValueKind.String) { using var json=JsonDocument.Parse(value.GetString()!);value=json.RootElement.Clone();continue; }
            if (value.ValueKind!=JsonValueKind.Object) return default;
            if (value.TryGetProperty("isError",out var error) && error.ValueKind==JsonValueKind.True) return default;
            if (value.TryGetProperty("structuredContent",out var body)) { value=body;continue; }
            if (value.TryGetProperty("content",out var parts) && parts.ValueKind==JsonValueKind.Array && parts.GetArrayLength()>0 &&
                parts[0].TryGetProperty("text",out var text)) {value=text;continue;}
            return value;
        }
        return default;
    }

    public static async Task<string?> HandleAsync(JsonElement input,string workspace,string root,string server,string agent,
        TimeSpan standby,CancellationToken ct)
    {
        string folder=DispatchCatalog.Folder(workspace);
        if (!input.TryGetProperty("workspace_roots",out var roots) || roots.ValueKind!=JsonValueKind.Array ||
            !roots.EnumerateArray().Any(item=>item.ValueKind==JsonValueKind.String && CodexAppServer.SameFolder(item.GetString(),folder))) return null;
        string kind=Field(input,"hook_event_name")??"";
        string? chat=Field(input,"conversation_id")??Field(input,"session_id");
        if (kind is "workspaceOpen" or "sessionStart" or "sessionEnd")
            return GrokDesktopIntake.Observe(root,folder,server,agent,input,kind,chat);
        if (string.IsNullOrWhiteSpace(chat) || chat.Length>200) return null;
        string key=OperatingSystem.IsWindows()?folder.ToUpperInvariant():folder;
        IEnumerable<(DispatchCatalog Catalog,PlanProposal Draft)> Candidates()
        {
            foreach (string origin in new[]{"codex","antigravity"})
            {
                if (!File.Exists(Path.Combine(root,DispatchCatalog.FileName(origin)))) continue;
                var catalog=new DispatchCatalog(root,true,origin);
                foreach (var offer in catalog.Offers(folder,"grok-build",agent))
                    yield return (catalog,catalog.ReadDraft(offer.Draft));
            }
        }
        if (kind=="afterMCPExecution")
        {
            if (Field(input,"mcp_server_name")!=server || Field(input,"tool_name") is not ("work_listen" or "project_join") ||
                !input.TryGetProperty("result_json",out var result)) return null;
            var body=Payload(result);
            if (body.ValueKind!=JsonValueKind.Object) return null;
            var member=body.TryGetProperty("participant",out var participant)?participant:body;
            if (Field(member,"agent")==agent && Field(member,"project") is {} project &&
                Candidates().Any(candidate=>candidate.Draft.RunProject==project))
            {
                new Registrations(root).Register(key,server,agent,chat);
                GrokDesktopIntake.Observe(root,folder,server,agent,input,kind,chat,project);
            }
            return null;
        }
        if (kind=="stop" && GrokDesktopIntake.Observe(root,folder,server,agent,input,kind,chat) is {} invite) return invite;
        if (kind!="stop" || Field(input,"status")!="completed" ||
            Field(input,"generation_id") is not {Length:>0 and <=200} generation ||
            !File.Exists(Path.Combine(root,"grok-listeners.sqlite"))) return null;
        var registrations=new Registrations(root);
        if (!registrations.Enter(key,server,agent,chat,generation)) return null;
        try
        {
        using var pulse=new DispatchSignal(root,DispatchChannel.Grok);
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        do
        {
            ct.ThrowIfCancellationRequested();
            if (!registrations.Pulse(key,server,agent,chat,generation)) return null;
            foreach (var (catalog,draft) in Candidates())
            {
                if (catalog.WorkspaceBoardFinished(draft.DraftId)) continue;
                var tasks=catalog.Status(draft.DraftId,true).Tasks??[];
                foreach (var work in tasks.Where(t=>t.Task.Assignee==agent && t.State=="queued" &&
                    (t.Task.DependsOn??[]).All(id=>tasks.Any(dep=>dep.Task.Id==id && dep.State=="done"))))
                {
                    string signal=$"{catalog.Origin}/{draft.DraftId}/{work.Task.Id}/{work.Timing?.Ready?.Event}";
                    string prompt=$"Bifrost 已收到本工程确认的派工。用 {server}.project_join 加入 {JsonSerializer.Serialize(draft.RunProject)}，agent 为 {JsonSerializer.Serialize(agent)}。用自己的 member 调用 work_next 领取任务，按原任务要求执行并通过 work_finish 交付。";
                    if (registrations.Offer(key,server,agent,chat,generation,signal,prompt) is {} followup) return followup;
                }
            }
            var remaining=standby-elapsed.Elapsed;
            if (remaining<=TimeSpan.Zero) return null;
            await pulse.WaitAsync(remaining<TimeSpan.FromSeconds(5)?remaining:TimeSpan.FromSeconds(5),ct);
        } while (true);
        }
        finally {registrations.Leave(key,server,agent,chat,generation);}
    }
}
