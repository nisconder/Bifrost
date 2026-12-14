using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace HarnessBridge;

internal sealed partial class ProjectStore
{
    // Follow Next's ordering, including a previous claim. A claim alone is not another dispatch.
    internal ReadySignal? PiReady(string agent) => InTransaction(tx => Select(tx, """
        WITH ready AS (
            SELECT t.id FROM tasks t
            WHERE t.assignee=$p0 AND (t.state='running' OR (t.state='queued' AND NOT EXISTS (
              SELECT 1 FROM deps d JOIN tasks p ON p.id=d.needs WHERE d.task=t.id AND p.state!='done')))
            ORDER BY (t.state='running') DESC,t.rowid LIMIT 1
        ), signals(task,seq,priority) AS (
            SELECT t.id,MAX(e.seq),1 FROM ready t JOIN events e ON
              (e.task=t.id AND (e.kind='assigned' OR (e.kind IN ('message','answer') AND e.recipient=$p0)))
              OR (e.kind='completed' AND EXISTS(SELECT 1 FROM deps d WHERE d.task=t.id AND d.needs=e.task))
            GROUP BY t.id
            UNION ALL
            SELECT COALESCE(e.task,''),e.seq,0 FROM events e JOIN questions q ON q.id=e.reference
            WHERE e.kind='question' AND e.recipient=$p0 AND q.answer IS NULL
        )
        SELECT task,seq FROM signals ORDER BY priority,seq DESC LIMIT 1
        """, r=>new ReadySignal(r.GetString(0),r.GetInt64(1)),agent).SingleOrDefault(),true);
}

internal sealed partial class DispatchCatalog
{
    internal static bool MatchesPi(PlanProposal draft,string agent,PiConnection? link)
    {
        if (draft.Content.Coordinator==agent && draft.Content.CoordinatorHost=="pi")
            return link is not null && draft.Content.PiCoordinatorSession==link.Chat &&
                CodexAppServer.SameFolder(draft.Content.Workspace,link.Workspace);
        var target=draft.Content.Targets.FirstOrDefault(t=>t.Host=="pi" && t.Agent==agent);
        if (target is null) return false;
        if (target.ConversationId is null) return true; // old, manual MCP plans
        return link is not null && link.Chat==target.ConversationId && CodexAppServer.SameFolder(draft.Content.Workspace,link.Workspace);
    }

    internal PiNotice? PiWork(PlanProposal draft,string agent)
    {
        if (draft.State!="running" || Board(draft,true).PiReady(agent) is not {} signal) return null;
        bool piOnly=draft.Content.Targets.All(t=>t.Host=="pi");
        return new(Origin,draft.DraftId,draft.RunProject,agent,signal.Task,signal.Sequence,
            Model:piOnly?draft.Content.Model:null,Effort:piOnly?draft.Content.ReasoningEffort:null,Workspace:draft.Content.Workspace);
    }

    internal IEnumerable<PiNotice> PiOffers(PiConnection link)
    {
        foreach (var offer in Offers(link.Workspace,"pi",null))
        {
            var draft=ReadDraft(offer.Draft);
            if (MatchesPi(draft,offer.Agent,link) &&
                draft.Content.Targets.Any(t=>t.Agent==offer.Agent && t.ConversationId==link.Chat) &&
                PiWork(draft,offer.Agent) is {} notice) yield return notice;
        }
        var plans=InTransaction(tx=>Select(tx,"""
            SELECT id FROM drafts WHERE state IN ('running','complete') AND workspace=$p0
            AND json_extract(spec,'$.PiCoordinatorSession')=$p1 ORDER BY created
            """,r=>r.GetString(0),FolderKey(link.Workspace),link.Chat),true);
        foreach (var id in plans)
        {
            var draft=ReadDraft(id);
            var lead=draft.Content.Coordinator;
            var board=Board(draft,true);
            if (PiWork(draft,lead) is {} task) { yield return task; continue; }
            long sequence=board.ReturnSignal(lead);
            if (sequence>0 && !new PiSessions(root,true).ReturnSeen(draft.RunProject,sequence))
                yield return new PiNotice(Origin,id,draft.RunProject,lead,"",sequence,true,Workspace:draft.Content.Workspace);
        }
    }

    internal bool PiCoordinating(PiConnection link) => InTransaction(tx=>Scalar(tx,"""
        SELECT 1 FROM drafts WHERE workspace=$p0 AND state IN ('approved','running')
        AND json_extract(spec,'$.PiCoordinatorSession')=$p1 LIMIT 1
        """,FolderKey(link.Workspace),link.Chat) is not null,true);
}

// This channel only signals approved work. Membership, claims and deliveries still go through MCP.
public static class PiInbox
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static IEnumerable<PiNotice> Pending(string root,PiConnection link)
    {
        foreach (string origin in new[]{"codex","antigravity"})
        {
            if (!File.Exists(Path.Combine(root,DispatchCatalog.FileName(origin)))) continue;
            var catalog=new DispatchCatalog(root,true,origin);
            foreach (var notice in catalog.PiOffers(link)) yield return notice;
        }
    }

    private sealed record Response(string Type,string? Key=null,string? Model=null,string? Effort=null,bool Busy=false,
        string? Tool=null,string? Reason=null,PiModel[]? Models=null,string? Workspace=null);
    private static string Label(string? raw,int size) =>
        string.Concat((raw??"").Where(c=>char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '/' or ':' or '+' or '@').Take(size));

    public static async Task RunAsync(string root,PiConnection link,CancellationToken ct)
    {
        PiSessions? sessions=null;
        PiNotice? current=null;
        bool accepted=false, connected=false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", "Bifrost-Pi-"+link.Pipe.ToString("N"),PipeDirection.InOut,PipeOptions.Asynchronous);
            await pipe.ConnectAsync(15000,ct);
            using var reader=new StreamReader(pipe,Encoding.UTF8,false,4096,true);
            await using var writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
            using var signal=new DispatchSignal(root,DispatchChannel.Pi);
            using var shutdown=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var read=reader.ReadLineAsync(ct).AsTask();
            var wake=signal.WaitAsync(TimeSpan.FromSeconds(2),shutdown.Token);
            bool busy=false;
            long lastResponse=Environment.TickCount64;
            long nextPage=0;
            bool actionPending=false;
            string model="",effort="";
            Action<string>? report=null;
            Task? codex=null;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.WhenAny(read,wake);
                    if (wake.IsCompleted)
                    {
                        await wake;
                        wake=signal.WaitAsync(TimeSpan.FromSeconds(2),shutdown.Token);
                    }
                    bool changed=false, received=false;
                    if (read.IsCompleted)
                    {
                        string? line=await read;
                        if (line is null || line.Length>1024*1024) break;
                        var reply=JsonSerializer.Deserialize<Response>(line,Json);
                        read=reader.ReadLineAsync(ct).AsTask();
                        if (reply is null) continue;
                        lastResponse=Environment.TickCount64;
                        received=true;
                        if (reply.Model is not null) model=PiModel.ReceiptId(reply.Model);
                        if (reply.Effort is not null) effort=Label(reply.Effort,30);
                        switch (reply.Type)
                        {
                            case "ready" when !connected:
                                sessions=new PiSessions(root);
                                busy=reply.Busy;
                                connected=sessions.Connect(link,model,effort,busy);
                                if (!connected)
                                {
                                    await writer.WriteLineAsync("""{"type":"conflict"}""");
                                    return;
                                }
                                await writer.WriteLineAsync("""{"type":"connected"}""");
                                changed=true;
                                break;
                            case "state":
                                changed=busy!=reply.Busy;
                                busy=reply.Busy;
                                break;
                            case "models" when connected && reply.Models is not null:
                                sessions!.RememberModels(link,reply.Models);
                                break;
                            case "refused" when current is not null && current.Key==reply.Key && !accepted:
                                sessions!.Refused(current,reply.Reason);
                                Refresh(root,current);
                                current=null;
                                changed=true;
                                busy=false;
                                break;
                            case "accepted" when current is not null && current.Key==reply.Key && !accepted:
                                if (reply.Workspace is {} reported && !CodexAppServer.SameFolder(reported,link.Workspace))
                                {
                                    sessions!.Refused(current,"workspace");
                                    Refresh(root,current);
                                    return;
                                }
                                sessions!.Accepted(current,link,model,effort,reply.Workspace);
                                accepted=busy=changed=true;
                                var catalog=new DispatchCatalog(root,true,current.Origin);
                                report=catalog.NativeReporter(catalog.ReadDraft(current.Draft),current.Agent);
                                Refresh(root,current);
                                break;
                            case "action" when accepted && current?.Key==reply.Key:
                                if (Label(reply.Tool,72) is {Length:>0} tool)
                                {
                                    report?.Invoke("Pi · "+tool);
                                    actionPending=true;
                                }
                                break;
                            case "settled" when current is not null && current.Key==reply.Key:
                                if (accepted && Pending(root,link).Any(n=>n.Key==current.Key))
                                    sessions!.Interrupted(current,"Pi 回合结束，尚未提交该任务。请核对原会话后续接。");
                                Refresh(root,current);
                                report=null;
                                actionPending=false;
                                current=null;
                                accepted=false;
                                busy=reply.Busy;
                                changed=true;
                                break;
                            case "deferred" when current is not null && current.Key==reply.Key && !accepted:
                                current=null;
                                busy=true;
                                changed=true;
                                break;
                        }
                    }
                    if (!connected || sessions is null) continue;
                    // A stalled extension cannot renew its lease merely because the adapter is alive.
                    if (Environment.TickCount64-lastResponse>14_000) break;
                    if (received && !sessions.Pulse(link,busy,model,effort)) break;
                    if (actionPending && current is not null && Environment.TickCount64>=nextPage)
                    {
                        Refresh(root,current);
                        actionPending=false;
                        nextPage=Environment.TickCount64+1000;
                    }
                    if (changed) DispatchSignal.Notify(root,DispatchChannel.Progress);
                    if (codex is null && File.Exists(Path.Combine(root,DispatchCatalog.FileName("antigravity"))) &&
                        new DispatchCatalog(root,true,"antigravity").PiCoordinating(link))
                        codex=CodexDispatch.RunAsync(root,shutdown.Token,pi:link);
                    if (busy || current is not null) continue;
                    current=Pending(root,link).FirstOrDefault(n=>!sessions.HasNotice(n));
                    if (current is not null)
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new {type="offer",notice=current},Json).AsMemory(),ct);
                }
            }
            finally
            {
                shutdown.Cancel();
                if (codex is not null) await codex;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) {}
        catch (Exception e) when (e is IOException or TimeoutException or JsonException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Pi 收件通道已断开："+e.GetType().Name);
        }
        finally
        {
            if (connected && sessions is not null)
            {
                if (accepted && current is not null && Pending(root,link).Any(n=>n.Key==current.Key))
                    sessions.Interrupted(current,"Pi 会话在回传前断开。请续接原会话。");
                sessions.Disconnect(link);
                if (current is not null) Refresh(root,current);
                DispatchSignal.Notify(root,DispatchChannel.Progress);
            }
        }
    }

    private static void Refresh(string root,PiNotice notice)
    {
        try
        {
            var writer=new DispatchCatalog(root,origin:notice.Origin);
            writer.SavePiPage(writer.Status(notice.Draft));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        { Console.Error.WriteLine("Pi 派工回执已记录，进度页更新待重试："+e.GetType().Name); }
    }
}
