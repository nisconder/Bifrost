namespace HarnessBridge;

// Grok invokes these hooks in a real desktop conversation. The hook can offer an approved ticket;
// the chat still has to join, claim and submit through its own project-scoped MCP server.
public static class GrokDesktopHook
{
    private const string FileName="grok-listeners.sqlite";
    private sealed class Registrations(string root) : SqliteStore(root,FileName,readOnly:true)
    {
        internal List<(string Agent,string Chat)> ListActive(string folder)=>Read(tx=>
            !HasSchema(tx,"standby")?[]:Select(tx,
                "SELECT s.agent,s.chat FROM standby s JOIN listener l USING(folder,server,agent,chat) WHERE s.folder=$p0 AND s.seen>=$p1",
                r=>(r.GetString(0),r.GetString(1)),folder,Now-15_000));
        internal List<(string Agent,string Signal,GrokDesktopObservation Seen)> Offers(string folder,string prefix)=>Read(tx=>
            !HasColumn(tx,"offered","at")?[]:Select(tx,
                "SELECT agent,signal,chat,at FROM offered WHERE folder=$p0 AND signal LIKE $p1 AND at IS NOT NULL ORDER BY at DESC",
                r=>(r.GetString(0),r.GetString(1),new GrokDesktopObservation("offered",r.GetString(2),Timestamp(r,3))),folder,prefix+"%"));
    }

    // Scope every write to the listening chat, and every standby operation to one stop event.
    private sealed class Listener(string root,string folder,string server,string agent,string chat,string? generation=null)
        : SqliteStore(root,FileName)
    {
        private const string Scope="folder=$p0 AND server=$p1 AND agent=$p2";
        private const string Turn=Scope+" AND chat=$p3 AND generation=$p4";
        private bool Current(SqliteTransaction tx) =>
            (string?)Scalar(tx,"SELECT chat FROM listener WHERE "+Scope,folder,server,agent)==chat;

        internal void Register() => Write(tx=>{
            Execute(tx,"CREATE TABLE IF NOT EXISTS listener(folder TEXT,server TEXT,agent TEXT,chat TEXT,PRIMARY KEY(folder,server,agent))");
            Execute(tx,"CREATE TABLE IF NOT EXISTS offered(folder TEXT,server TEXT,agent TEXT,chat TEXT,generation TEXT,signal TEXT,prompt TEXT,at INTEGER,PRIMARY KEY(folder,server,agent,signal),UNIQUE(chat,generation,folder,server,agent))");
            return Execute(tx,"INSERT OR REPLACE INTO listener VALUES($p0,$p1,$p2,$p3)",folder,server,agent,chat);
        });

        internal bool Enter() => Write(tx=>{
            if (!Current(tx)) return false;
            Execute(tx,"CREATE TABLE IF NOT EXISTS standby(folder TEXT,server TEXT,agent TEXT,chat TEXT,generation TEXT,seen INTEGER,PRIMARY KEY(folder,server,agent))");
            return Execute(tx,"INSERT OR REPLACE INTO standby VALUES($p0,$p1,$p2,$p3,$p4,$p5)",folder,server,agent,chat,generation,Now)==1;
        });
        internal bool Pulse() => Write(tx=>Execute(tx,"UPDATE standby SET seen=$p5 WHERE "+Turn+
            " AND EXISTS(SELECT 1 FROM listener WHERE "+Scope+" AND chat=$p3)",folder,server,agent,chat,generation,Now)==1);
        internal void Leave() => Write(tx=>Execute(tx,"DELETE FROM standby WHERE "+Turn,folder,server,agent,chat,generation));

        internal string? Offer(string signal,string prompt) => Write(tx=>{
            if (!Current(tx)) return null;
            if (Scalar(tx,"SELECT prompt FROM offered WHERE "+Turn,folder,server,agent,chat,generation) is string prior) return prior;
            if (!HasColumn(tx,"offered","at")) Execute(tx,"ALTER TABLE offered ADD COLUMN at INTEGER");
            return Execute(tx,"INSERT OR IGNORE INTO offered(folder,server,agent,chat,generation,signal,prompt,at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)",
                folder,server,agent,chat,generation,signal,prompt,Now)==1 ? prompt : null;
        });
    }

    internal static Dictionary<string,string> Active(string root,string? folder)=>
        folder is not null && File.Exists(Path.Combine(root,FileName))?
        new Registrations(root).ListActive(DispatchCatalog.FolderKey(DispatchCatalog.Folder(folder)))
            .GroupBy(p=>p.Agent).Where(g=>g.Select(p=>p.Chat).Distinct().Count()==1).ToDictionary(g=>g.Key,g=>g.First().Chat):[];

    internal static void IncludeOffers(string root,string origin,PlanProgress p,Dictionary<string,GrokDesktopObservation> observations)
    {
        if(p.Workspace is not {} folder || !File.Exists(Path.Combine(root,FileName)))return;
        string prefix=origin+"/"+p.DraftId+"/";
        var signals=(p.Tasks??[]).Where(t=>t.State=="queued").Select(t=>prefix+t.Task.Id+"/"+t.Timing?.Ready?.Event).ToHashSet();
        if(signals.Count==0)return;
        foreach(var entry in new Registrations(root).Offers(DispatchCatalog.FolderKey(DispatchCatalog.Folder(folder)),prefix))
            if(signals.Contains(entry.Signal) && (!observations.TryGetValue(entry.Agent,out var saved) || saved.At<entry.Seen.At))
                observations[entry.Agent]=entry.Seen;
    }

    internal static string? CompletedGeneration(JsonElement input) =>
        input.Text("status")=="completed" && input.Text("generation_id") is {Length:>0 and <=200} id ? id : null;

    internal static IEnumerable<WorkStatus> ReadyTasks(PlanProgress run,string agent) =>
        run.Tasks?.Where(t=>t.Task.Assignee==agent && t.State=="queued" &&
            (t.Task.DependsOn??[]).All(id=>run.Tasks.Any(dep=>dep.Task.Id==id && dep.State=="done"))) ?? [];

    private static JsonElement Payload(JsonElement value)
    {
        for (int level=0;level<5;level++)
        {
            if (value.ValueKind==JsonValueKind.String) { value=JsonElement.Parse(value.GetString()!);continue; }
            if (value.ValueKind!=JsonValueKind.Object) return default;
            if (value.Child("isError").ValueKind==JsonValueKind.True) return default;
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
        string kind=input.Text("hook_event_name")??"";
        string? chat=input.Text("conversation_id")??input.Text("session_id");
        if (kind is "workspaceOpen" or "sessionStart" or "sessionEnd")
            return GrokDesktopIntake.Observe(root,folder,server,agent,input,kind,chat);
        if (string.IsNullOrWhiteSpace(chat) || chat.Length>200) return null;
        string key=DispatchCatalog.FolderKey(folder);
        IEnumerable<(DispatchCatalog Catalog,PlanProposal Draft)> Candidates() =>
            from db in DispatchCatalog.Readers(root)
            from offer in db.Offers(folder,"grok-build",agent)
            select (db, db.ReadDraft(offer.Draft));
        if (kind=="afterMCPExecution")
        {
            if (input.Text("mcp_server_name")!=server || input.Text("tool_name") is not ("work_listen" or "project_join") ||
                !input.TryGetProperty("result_json",out var result)) return null;
            var body=Payload(result);
            if (body.ValueKind!=JsonValueKind.Object) return null;
            var member=body.TryGetProperty("participant",out var participant)?participant:body;
            if (member.Text("agent")==agent && member.Text("project") is {} project &&
                Candidates().Any(candidate=>candidate.Draft.RunProject==project))
            {
                new Listener(root,key,server,agent,chat).Register();
                GrokDesktopIntake.Observe(root,folder,server,agent,input,kind,chat,project);
            }
            return null;
        }
        if (kind!="stop") return null;
        if (GrokDesktopIntake.Observe(root,folder,server,agent,input,kind,chat) is {} invite) return invite;
        if (CompletedGeneration(input) is not {} generation || !File.Exists(Path.Combine(root,FileName))) return null;
        var listener=new Listener(root,key,server,agent,chat,generation);
        if (!listener.Enter()) return null;
        try
        {
            using var pulse=new DispatchSignal(root,DispatchChannel.Grok);
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            do
            {
                ct.ThrowIfCancellationRequested();
                if (!listener.Pulse()) return null;
                foreach (var (catalog,draft) in Candidates())
                {
                    if (catalog.WorkspaceBoardFinished(draft.DraftId)) continue;
                    foreach (var work in ReadyTasks(catalog.Status(draft.DraftId,true),agent))
                    {
                        string signal=$"{catalog.Origin}/{draft.DraftId}/{work.Task.Id}/{work.Timing?.Ready?.Event}";
                        string prompt=$"Bifrost 已收到本工程确认的派工。用 {server}.project_join 加入 {JsonSerializer.Serialize(draft.RunProject)}，agent 为 {JsonSerializer.Serialize(agent)}。用自己的 member 调用 work_next 领取任务，按原任务要求执行并通过 work_finish 交付。";
                        if (listener.Offer(signal,prompt) is {} followup) return followup;
                    }
                }
                var remaining=standby-elapsed.Elapsed;
                if (remaining<=TimeSpan.Zero) return null;
                await pulse.WaitAsync(remaining<TimeSpan.FromSeconds(5)?remaining:TimeSpan.FromSeconds(5),ct);
            } while (true);
        }
        finally {listener.Leave();}
    }
}
