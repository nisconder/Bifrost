using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HarnessBridge;

internal static class CodexDispatch
{
    internal static Uri WorkspaceLink(string folder) => new("codex://threads/new?path="+Uri.EscapeDataString(folder));

    internal static async Task RunAsync(string root,CancellationToken stop,Action<Uri>? openDesktop=null,PiConnection? pi=null)
    {
        using var standby=new CodexClientStandby();
        await DispatchPump.RunAsync(root,"antigravity",(catalog,job,ct)=>DeliverAsync(catalog,job,ct,openDesktop,standby),stop,pi);
    }

    private static async Task DeliverAsync(DispatchCatalog catalog,WakeJob job,CancellationToken stop,Action<Uri>? openDesktop,
        CodexClientStandby standby)
    {
        bool issued=false;
        bool accepted=false;
        try
        {
            var draft=catalog.ReadDraft(job.DraftId);
            string folder=draft.Content.Workspace ?? throw new InvalidOperationException("缺少已确认的工程目录。");
            var prompt=AntigravitySidecar.Prompt(job,draft.RunProject);
            using var launch=CancellationTokenSource.CreateLinkedTokenSource(stop);
            launch.CancelAfter(TimeSpan.FromSeconds(55));
            var ct=launch.Token;
            bool writable=catalog.MayWrite(job.DraftId,folder);
            void RegisterWorkspace()
            {
                if (openDesktop is null || catalog.DesktopLinkRequested(job.Ticket,"workspace")) return;
                string? issue=null;
                try { openDesktop(WorkspaceLink(folder)); }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException)
                {
                    issue="Codex 桌面未接受工程链接"+
                        (e is Win32Exception win?$"（系统错误 {win.NativeErrorCode}）。":"。");
                }
                catalog.RecordDesktopLink(job.Ticket,"workspace",issue);
            }
            using var client=await standby.RentAsync(folder,ct);
            string chat;
            string? title=null;
            string? requested=draft.Content.ReasoningEffort;
            string? requestedModel=draft.Content.Model;
            JsonElement settings;
            if (DispatchCatalog.IsDedicated(job.Chat))
            {
                // The desktop registers a new project through its workspace link. All input goes through the native API.
                if (openDesktop is not null && (await client.WorkspaceAsync(folder,ct)).Count==0) RegisterWorkspace();
                issued=true; // A lost creation acknowledgement must never create a second chat automatically.
                object start=writable?new {cwd=folder,ephemeral=false,sandbox="workspace-write"}:(object)new {cwd=folder,ephemeral=false};
                var created=await client.RequestAsync("thread/start",start,ct);
                settings=created;
                var thread=created.GetProperty("thread");
                chat=VerifyThread(thread,folder);
                catalog.LearnCreated(job,chat);
                catalog.SandboxReceipt(job.DraftId,chat,created);
                title=DispatchCatalog.TargetTitle(job.Chat,folder,job.Agent,"codex",draft.Content.Targets.Single(t=>t.Agent==job.Agent).Slot);
            }
            else
            {
                chat=job.Chat;
                var candidates=await client.WorkspaceAsync(folder,ct);
                if (!candidates.Any(c=>c.ConversationId==chat))
                    throw new InvalidOperationException("批准的 Codex 聊天已归档、已移动或不属于此工程，请重新核对目标。");
                var recent=await client.RequestAsync("thread/turns/list",new {threadId=chat,limit=1,sortDirection="desc",itemsView="notLoaded"},ct);
                if (recent.GetProperty("data").EnumerateArray().Any(t=>t.GetProperty("status").GetString()=="inProgress"))
                {
                    catalog.MarkSend(job,"queued","目标 Codex 聊天正忙，等待原回合完成。");
                    return;
                }
                JsonElement resumed;
                object resume=writable?new {threadId=chat,excludeTurns=true,cwd=folder,sandbox="workspace-write"}:
                    (object)new {threadId=chat,excludeTurns=true};
                try { resumed=await client.RequestAsync("thread/resume",resume,ct); }
                catch (IOException error) when (error.Message.Contains("already has an active writer",StringComparison.OrdinalIgnoreCase))
                {
                    // The desktop can keep its writer even for an idle chat. Route input to that owner.
                    var candidate=candidates.Single(c=>c.ConversationId==chat);
                    string? ownerEffort=candidate.ReasoningEffort,ownerModel=candidate.Model;
                    if (requested is not null || requestedModel is not null)
                    {
                        var read=await client.RequestAsync("thread/read",new {threadId=chat,includeTurns=false},ct);
                        var owner=read.GetProperty("thread");
                        if (VerifyThread(owner,folder)!=chat) throw new InvalidOperationException("工作聊天回执不匹配。");
                        ownerEffort=CodexAppServer.StringField(owner,"reasoningEffort");
                        ownerModel=CodexAppServer.StringField(owner,"model");
                    }
                    catalog.ReportSettings(job.Ticket,ownerModel,ownerEffort);
                    if ((requested is not null && ownerEffort!=requested) || (requestedModel is not null && ownerModel!=requestedModel))
                    {
                        catalog.MarkSend(job,"settings_blocked",$"桌面持有原聊天。计划模型 {requestedModel??"沿用"}、深度 {requested??"沿用"}；宿主报告 {ownerModel??"未知"}、{ownerEffort??"未知"}。在原聊天调整后可重试原票。");
                        return;
                    }
                    issued=true;
                    string detail=catalog.ReserveOwnerNotice(job)
                        ? await CodexAppServer.QueueOnOwnerAsync(chat,folder,prompt,ct)
                        : "原 Codex 队列已有这张票据的提醒，本次变更合并到同一收件箱。";
                    catalog.MarkSend(job,"sent",detail);
                    return;
                }
                if (VerifyThread(resumed.GetProperty("thread"),folder)!=chat)
                    throw new InvalidOperationException("Codex 返回了不同的聊天。");
                catalog.SandboxReceipt(job.DraftId,chat,resumed);
                settings=resumed;
            }
            var previousThread=settings.GetProperty("thread");
            string? previous=CodexAppServer.StringField(settings,"reasoningEffort")??CodexAppServer.StringField(previousThread,"reasoningEffort");
            string? previousModel=CodexAppServer.StringField(settings,"model")??CodexAppServer.StringField(previousThread,"model");
            catalog.ReportSettings(job.Ticket,previousModel,previous);
            if (requested is not null || requestedModel is not null)
            {
                string? model=requestedModel??previousModel;
                var models=await client.ModelsAsync(CodexAppServer.StringField(settings,"modelProvider"),true,ct);
                var choice=models.FirstOrDefault(m=>m.Matches(model));
                if (choice is null)
                {
                    catalog.MarkSend(job,"settings_blocked",$"当前 Codex 宿主未提供模型 {model??"未知"}。");
                    return;
                }
                if (requested is not null && !choice.Efforts.Contains(requested,StringComparer.Ordinal))
                {
                    catalog.MarkSend(job,"settings_blocked",$"模型 {model} 没有公布 {requested} 档位。可用档位为 {string.Join("、",choice.Efforts)}。");
                    return;
                }
                if (requestedModel is not null) requestedModel=choice.Model;
            }
            issued=true;
            var turnParams=new Dictionary<string,object>{{"threadId",chat},{"clientUserMessageId",MessageId(job)},{"input",new[]{new {type="text",text=prompt}}}};
            if (requested is not null) turnParams["effort"]=requested;
            if (requestedModel is not null) turnParams["model"]=requestedModel;
            var result=await client.RequestAsync("turn/start",turnParams,ct);
            string turn=result.GetProperty("turn").GetProperty("id").GetString()!;
            catalog.MarkSend(job,"sent",null);
            accepted=true;
            if (requested is not null || requestedModel is not null)
            {
                catalog.ReportSettings(job.Ticket,null,null);
                try
                {
                    var read=await client.RequestAsync("thread/read",new {threadId=chat,includeTurns=false},ct);
                    var owned=read.GetProperty("thread");
                    if (VerifyThread(owned,folder)==chat) catalog.ReportSettings(job.Ticket,CodexAppServer.StringField(owned,"model"),CodexAppServer.StringField(owned,"reasoningEffort"));
                }
                catch (IOException) { /* The accepted turn has a durable receipt even if its settings cannot be read. */ }
            }
            // New Codex threads acquire a persisted rollout on the first turn.
            if (title is not null)
            {
                try { await client.RequestAsync("thread/name/set",new {threadId=chat,name=title},ct); }
                catch (IOException) { /* The durable thread ID still addresses the accepted turn. */ }
            }
            await client.WaitTurnAsync(chat,turn,stop,catalog.NativeReporter(draft,job.Agent));
            // The writer exits with this delivery. Only a fresh, unattached transport may serve the next ticket.
            if (!stop.IsCancellationRequested) standby.Prime(folder);
            var progress=catalog.Status(job.DraftId,readOnly:true);
            if (progress.State=="running" && progress.Tasks?.Any(t=>t.Task.Assignee==job.Agent && t.State=="running")==true)
                catalog.RecordTurnError(job,"Codex 回合已经结束，仍有已领取任务尚未交付。请查看原聊天或续接原票据。");
        }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException or JsonException or
            KeyNotFoundException or ArgumentException or OperationCanceledException)
        {
            string detail=e is OperationCanceledException?"Codex 投递或回合中断，请核对原聊天回执。":e.Message;
            if (detail.Length>420) detail=detail[..420];
            if (accepted) catalog.RecordTurnError(job,detail);
            else catalog.MarkSend(job,issued || e is InvalidOperationException ? "uncertain":"queued",detail);
        }
    }

    internal static Guid MessageId(WakeJob job)
    {
        if (job.Signal is not long signal) return Guid.ParseExact(job.Ticket,"N");
        byte[] hash=SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{job.Ticket}/{signal}")));
        return new Guid(hash.AsSpan(0,16));
    }

    private static string VerifyThread(JsonElement thread,string folder)
    {
        if (!CodexAppServer.SameFolder(thread.GetProperty("cwd").GetString(),folder))
            throw new InvalidOperationException("Codex 聊天实际工作目录与批准的工程不一致。");
        return DispatchCatalog.Conversation(thread.GetProperty("id").GetString()!);
    }
}
