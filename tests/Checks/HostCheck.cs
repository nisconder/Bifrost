using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;
using static HarnessBridge.Checks.ProjectCheck;

namespace HarnessBridge.Checks;

internal static class HostCheck
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static void Check(bool condition,string why) { if (!condition) throw new InvalidOperationException(why); }

    private static void CheckIdentifiers()
    {
        static void Reject(Func<string?> parse)
        {
            try { parse(); throw new InvalidOperationException("accepted a malformed identifier"); }
            catch (ArgumentException) { }
        }
        var chat=Guid.NewGuid().ToString("D");
        foreach (string value in new[]{chat.ToUpperInvariant()," "+chat+" ","https://example.test/c/"+chat+"?t=1",
            "http://localhost/c/"+chat+"/","codex://threads/"+chat})
            Check(DispatchCatalog.Conversation(value)==chat,"chat link normalization");
        foreach (string value in new[]{Guid.Empty.ToString(),"https://example.test/c/"+chat+"/other",
            "codex://thread/"+chat,"https://example.test/C/"+chat,"ftp://example.test/c/"+chat})
            Reject(()=>DispatchCatalog.Conversation(value));
        Check(ProjectStore.Name("cafe\u0301")=="café" && ProjectStore.Name(new string('x',120)).Length==120 &&
            ProjectStore.Body(new string('x',100_000)).Length==100_000,"boundary name or body");
        foreach (var name in new string?[]{null,"","\u3000"," lead","owner\n","a\0b",new string('x',121)})
            Reject(()=>ProjectStore.Name(name));
        Reject(()=>ProjectStore.Body(" \t"));
        Reject(()=>ProjectStore.Body(new string('x',100_001)));
        Check(DispatchCatalog.NormalizeEffort(" Very_HIGH-2 ")=="very_high-2" &&
            DispatchCatalog.NormalizeEffort(" INHERIT ") is null && InferenceSettings.NormalizeModel(" INHERIT ")=="INHERIT" &&
            InferenceSettings.NormalizeModel(" inherit ") is null && InferenceSettings.NormalizeModel(" A/b-x ")=="A/b-x",
            "case, punctuation or inheritance changed");
        Reject(()=>DispatchCatalog.NormalizeEffort("high+"));
        Reject(()=>DispatchCatalog.NormalizeEffort(new string('a',65)));
        Reject(()=>InferenceSettings.NormalizeModel("org/a\tb"));
        Reject(()=>InferenceSettings.NormalizeModel(new string('b',201)));
        Console.WriteLine("PASS chat URLs, project text limits, Unicode normalization and model vs effort case rules.");
    }

    private static async Task CheckPlanSelection(string root)
    {
        var options=new LaunchOptions("codex","default",root,null);
        await using var projects=new ProjectCoordinator(options);
        var plans=new PlanDispatch(options,projects);
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        for (int fields=0;fields<16;fields++)
        {
            try
            {
                await plans.ExecuteSelectedAsync((fields&1)!=0?"draft":null,(fields&2)!=0?1:null,
                    (fields&4)!=0?"project":null,(fields&8)!=0?root:null,cancelled.Token);
                throw new InvalidOperationException($"unexpected plan execution for mask {fields}");
            }
            catch (OperationCanceledException) when (fields==3) { }
            catch (InvalidOperationException e) when (fields==12 && e.Message.Contains("antigravity")) { }
            catch (ArgumentException e) when (fields is not (3 or 12) && e.Message.Contains("draftId、revision")) { }
        }
        Check(new ProjectPanel(root).Runs().Count==0,"selecting an incomplete plan created a draft");
    }

    internal static async Task<int> Run(string root,string exe)
    {
        CheckIdentifiers();
        await CheckPlanSelection(Path.Combine(root,"selectors"));
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct=limit.Token;
        var workspace=Path.Combine(root,"同一工程");
        Directory.CreateDirectory(workspace);
        Task<McpClient> Host(string side)=>McpClient.CreateAsync(new StdioClientTransport(new()
            {Name=side,Command=exe,Arguments=["--side",side,"--data",root]}),cancellationToken:ct);
        await using var lead=await Host("codex");
        await using var author=await Host("claude-code");
        await using var reviewer=await Host("gemini-cli");
        string missing="HB-"+Guid.NewGuid().ToString("N");
        await Call(lead,"project_join",new {project=missing,agent="maker"},true,ct);
        Check(!Directory.Exists(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(missing))),"a foreign dispatch created a shadow project");
        var caps=(await Call(author,"bridge_capabilities",new {},ct:ct)).Deserialize<HarnessHost>(Json)!;
        Check(caps is {Id:"claude-code",ProjectTools:true,NativeChatWake:false,PlanCoordinator:false},"unavailable native abilities advertised");
        Check(caps.DataRoot==root,"the MCP process reported a different task directory");
        var tools=(await author.ListToolsAsync(cancellationToken:ct)).Select(t=>t.Name).ToHashSet();
        Check(tools.Contains("work_listen") && !tools.Contains("plan_execute") && !tools.Contains("connect"),"generic host tool surface is incorrect");
        ChatTarget[] targets=[new("maker",Host:"claude-code"),new("reviewer",Host:"gemini-cli")];
        PlannedTask[] tasks=[new("build","maker","生成中文文本","校验正文",[],"文本文件","produce"),
            new("inspect","reviewer","验证上传版本","实际 SHA-256 一致",["build"],"验证记录","verify"),
            new("release","lead","交付两项结果","文件与验证记录齐全",["build","inspect"],"发布记录","integrate")];
        var preview=await Call(lead,"plan_preview",new {tasks},ct:ct);
        var draft=await Call(lead,"plan_draft",new {project="跨宿主验收",workspace,plan="按原负责人交付",context="独立数据",
            tasks=preview.GetProperty("tasks"),targets,collaboration="joint"},ct:ct);
        string id=draft.GetProperty("draftId").GetString()!;
        var empty=await Call(author,"work_listen",new {workspace,waitSeconds=0},ct:ct);
        Check(empty.GetProperty("state").GetString()=="timeout","an unapproved draft yielded work");
        await Call(author,"project_join",new {project="HB-"+id,agent="maker"},true,ct);
        var listenA=Call(author,"work_listen",new {workspace,waitSeconds=25},ct:ct);
        var listenB=Call(reviewer,"work_listen",new {workspace,waitSeconds=25},ct:ct);
        var run=await Call(lead,"plan_execute",new {draftId=id,revision=1},ct:ct);
        var a=(await listenA).Deserialize<WorkOffer>(Json)!;
        var b=(await listenB).Deserialize<WorkOffer>(Json)!;
        string ak=a.Participant!.Member,bk=b.Participant!.Member,lk=run.GetProperty("member").GetString()!;
        var canonicalJoin=await Call(author,"project_join",new {project="HB-"+id.ToUpperInvariant(),agent="maker"},ct:ct);
        Check(canonicalJoin.GetProperty("member").GetString()==ak,"hex case created a second managed board");
        Check(a.DraftId==id && b.DraftId==id && a.Participant.Agent=="maker" && b.Participant.Agent=="reviewer","ID-free workspace matching failed");
        await Call(lead,"project_join",new {project="HB-"+id,agent="maker"},true,ct);
        await Call(author,"work_next",new {member=ak,waitSeconds=0},ct:ct);
        await Call(author,"work_block",new {member=ak,taskId="build",questionId="format",to="lead",question="使用哪种编码？"},ct:ct);
        async Task<PlanProgress> Status()=>(await Call(lead,"plan_status",new {draftId=id},ct:ct)).Deserialize<PlanProgress>(Json)!;
        var asked=await Status();
        Check(asked.Division?.Handoffs.Length==3 && asked.Activity!.Questions.Single() is {AnswerEvent:null,AnswerAcknowledged:false},"ownership or question lost");
        await Call(lead,"work_answer",new {member=lk,questionId="format",answer="UTF-8"},ct:ct);
        Check(!(await Status()).Activity!.Questions.Single().AnswerAcknowledged,"committed answer counted as consumption");
        await Call(author,"work_next",new {member=ak,waitSeconds=0},ct:ct);
        var path=Path.Combine(workspace,"成品.txt");
        await File.WriteAllTextAsync(path,"可核验的版本",ct);
        var hash=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path,ct))).ToLowerInvariant();
        ArtifactFile[] files=[new(path,hash)];
        var evidence=new TaskEvidence(files,true);
        var message=new {member=ak,key="v1",taskId="build",to="lead",text="已交付原稿，测试宿主报告结项被拒",evidence};
        var first=await Call(author,"project_send",message,ct:ct);
        Check(JsonElement.DeepEquals(first.GetProperty("sequence"),(await Call(author,"project_send",message,ct:ct)).GetProperty("sequence")),"duplicate handoff");
        await Call(author,"project_send",new {member=ak,key="v1",taskId="build",to="lead",message.text,evidence=new TaskEvidence([new(path,new string('0',64))],true)},true,ct);
        await Call(lead,"project_send",new {member=lk,key="substitute",taskId="build",text="冒名",evidence},true,ct);
        await Call(lead,"work_finish",new {member=lk,taskId="build",result="本地替代"},true,ct);
        var pending=await Status();
        Check(pending.Activity!.AwaitingFinishPermission.SequenceEqual(["build"]) && pending.Activity.Questions.Single().AnswerAcknowledged &&
            pending.Activity.Handoffs.Single().Evidence.Files![0].Sha256==hash && !pending.OriginalHandoff!.AllSubmittedByOwners &&
            pending.Tasks!.Single(t=>t.Task.Id=="inspect").State=="queued","delivery incorrectly released a dependency or hid the host blocker");
        var notification=(await Call(lead,"work_next",new {member=lk,waitSeconds=0},ct:ct)).Deserialize<WorkTurn>(Json)!;
        Check(notification.Events.Single(e=>e.Reference=="v1").Evidence!.Files![0].Path==path,"recipient could not read the artifact manifest");
        // The isolated host now allows its original worker to call finish.
        await Call(author,"work_finish",new {member=ak,taskId="build",result="原件已交",evidence=new TaskEvidence(files)},ct:ct);
        var inspect=(await Call(reviewer,"work_next",new {member=bk,waitSeconds=0},ct:ct)).Deserialize<WorkTurn>(Json)!;
        Check(inspect.Assignment!.Inputs.Single().Evidence!.Files![0]==files[0],"downstream dependency lost the exact version");
        await Call(reviewer,"work_finish",new {member=bk,taskId="inspect",result=hash},ct:ct);
        await Call(lead,"work_next",new {member=lk,waitSeconds=0},ct:ct);
        await Call(lead,"work_finish",new {member=lk,taskId="release",result=path,evidence=new TaskEvidence(files)},ct:ct);
        var done=await Status();
        Check(done is {State:"complete",OriginalHandoff.AllSubmittedByOwners:true} && done.Activity!.AwaitingFinishPermission.Length==0 &&
            done.Deliveries.All(d=>d.State=="complete" && d.Attempts==0),"final owner receipts or delivery states are incorrect");
        Check((await Call(author,"work_listen",new {workspace,waitSeconds=0},ct:ct)).GetProperty("state").GetString()=="timeout","completed run offered again");
        BusyRoutes(Path.Combine(root,"routes"),workspace);
        DirectedWake(Path.Combine(root,"receipt"));
        MixedReceipts(Path.Combine(root,"mixed"));
        MixedReceipts(Path.Combine(root,"interrupted"),interrupt:true);
        MixedJoins(Path.Combine(root,"joins"));
        InterruptedTurns(Path.Combine(root,"turn-errors"));
        LegacyRead(Path.Combine(root,"legacy"),workspace);
        LegacyColumns(Path.Combine(root,"columns"),workspace);
        Console.WriteLine("PASS three stdio adapters, ID-free confirmed workspace dispatch, host and owner pinning, versioned files, permission gate, downstream evidence, question and answer consumption, final release.");
        return 0;
    }

    private static void BusyRoutes(string data,string folder)
    {
        var catalog=new DispatchCatalog(data);
        string chat=Guid.NewGuid().ToString("D");
        WorkItem[] tasks=[new("task","worker","传递结果","检查产物")];
        PlanProposal Draft(string name,ChatTarget[]? targets)=>catalog.SaveDraft(name,"lead","派工","核验",tasks,targets,null,null,folder);
        var first=Draft("第一项",[new("worker",chat)]);
        catalog.PublishApproved(catalog.Approve(first.DraftId,1));
        var start=catalog.Claim()!;
        catalog.MarkSend(start,"sent",null);
        var hint=catalog.Choices(folder,"worker");
        Check(hint is {Reason:"busy_workspace_chat",Target.Slot:1} && hint.BusyDraft==first.DraftId,"busy route was suggested again");
        var auto=Draft("独立工程任务",null);
        var reserved=Draft("同时起草",null);
        Check(auto.Content.Targets.Single().Slot==1 && reserved.Content.Targets.Single().Slot==2,"concurrent drafts shared one dedicated route");
        var pinned=Draft("指定原聊天",[new("worker",chat)]);
        catalog.PublishApproved(catalog.Approve(pinned.DraftId,1));
        catalog.PublishApproved(catalog.Approve(auto.DraftId,1));
        var next=catalog.Claim()!;
        Check(next.DraftId==auto.DraftId && DispatchCatalog.DedicatedTitle(next.Chat)==hint.CreatedTitle &&
            catalog.Status(pinned.DraftId).Deliveries.Single() is {Attempts:0,WaitingForDraft:var blocking} && blocking==first.DraftId,
            "explicit pin was silently moved or automatic dispatch queued behind it");
        string other=Guid.NewGuid().ToString("D");
        catalog.ObserveChat(other,[folder],null);
        Check(catalog.Choices(folder,"fresh").Target.ConversationId==other,"a single observed conversation was ignored");
        var shared=catalog.SaveDraft("多成员","lead","派工","核验",
            [tasks[0],new("read","fresh","核验","完成"),new("write","editor","编写","完成")],null,null,null,folder);
        Check(shared.Content.Targets.Select(t=>t.Agent).SequenceEqual(["editor","fresh","worker"]) &&
            shared.Content.Targets.All(t=>t.Dedicated && t.ConversationId is null) &&
            shared.Content.Targets.Single(t=>t.Agent=="worker").Slot==3,"multiple members shared the sole workspace chat or a reserved slot");
        var after=catalog.Choices(folder,"worker");
        Check(after.Target.Slot==4 && after.BusyDraft==first.DraftId &&
            after.Candidates.Single().ConversationId==other,"preview ignored the original binding or another draft");
        Console.WriteLine("PASS busy chat uses an independent route, pending drafts reserve unique slots, user pin waits with blocker ID.");
    }

    private static void InterruptedTurns(string root)
    {
        var catalog=new DispatchCatalog(root);
        var draft=catalog.SaveDraft("回合中断","lead","派工","隔离数据",[new("run","peer","接收","核对")],
            [new("peer",Guid.NewGuid().ToString("D"))],null,null);
        catalog.PublishApproved(catalog.Approve(draft.DraftId,1));
        var job=catalog.Claim()!;
        PlanProgress Status()=>catalog.Status(draft.DraftId,true);
        ChatDelivery Receipt()=>Status().Deliveries.Single();
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"dispatch.sqlite")}.ToString());
        db.Open();
        using var query=db.CreateCommand();
        query.CommandText="SELECT detail FROM turn_interruptions WHERE ticket=$p0";
        query.Parameters.AddWithValue("$p0",job.Ticket);
        catalog.RecordTurnError(job,"too early");
        Check(query.ExecuteScalar() is null && Receipt().State=="sending","failure credited before send");
        catalog.MarkSend(job,"sent","owner busy");
        catalog.RecordTurnError(job,"owner busy");
        Check(query.ExecuteScalar() is null && Receipt() is {State:"sent",TurnInterrupted:false},"unchanged diagnostic created an error");
        catalog.RecordTurnError(job,"no finish");
        Check(query.ExecuteScalar() is "no finish" && Receipt() is {State:"uncertain",TurnInterrupted:true},"missing send interruption");
        catalog.Started(job);
        Check(Receipt() is {State:"started",Detail:null,TurnInterrupted:false},"stale error remained visible on claim");
        catalog.RecordTurnError(job,"stopped");
        long revision=Status().Display!.CatalogRevision;
        catalog.RecordTurnError(job,"stopped");
        Check(query.ExecuteScalar() is "stopped" && Receipt() is {State:"started",TurnInterrupted:true}
            && Status().Display!.CatalogRevision==revision,"duplicate interruption or stale receipt");
        catalog.Retry(draft.DraftId,"peer");
        catalog.RecordTurnError(job,"too late");
        Check(query.ExecuteScalar() is "stopped" && Receipt() is {State:"queued",TurnInterrupted:false},
            "late error overwrote a queued retry");
    }

    private static void DirectedWake(string root)
    {
        var catalog=new DispatchCatalog(root);
        var draft=catalog.SaveDraft("确认收取","lead","派工","隔离数据",[new("work","peer","接收","核对")],
            [new("peer",Guid.NewGuid().ToString("D"))],null,null);
        catalog.PublishApproved(catalog.Approve(draft.DraftId,1));
        var job=catalog.Claim()!;
        var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject)));
        board.Join("lead","codex",new(12341,"lead","test"));
        board.Join("peer","antigravity",new(12342,"peer","test"));
        catalog.Started(job);
        board.Next("peer",null);
        long seq=board.Send("lead","delivery","新版本","peer","work");
        catalog.Resume(draft.DraftId,"peer");
        var reminder=catalog.Claim()!;
        Check(reminder.Continuation && reminder.Ticket==job.Ticket,"directed message could not wake original chat");
        catalog.MarkSend(reminder,"sent",null);
        void ElapseRetryDelay()
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"dispatch.sqlite")}.ToString());
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="UPDATE continuations SET due=0";
            cmd.ExecuteNonQuery();
        }
        ElapseRetryDelay();
        catalog.Reconcile();
        var retry=catalog.Claim()!;
        Check(retry.Continuation && retry.Ticket==job.Ticket,"unconsumed reminder did not reuse ticket");
        catalog.MarkSend(retry,"sent",null);
        ElapseRetryDelay();
        catalog.Reconcile();
        Check(catalog.Claim() is null,"one unconsumed signal caused unbounded retries");
        var packet=board.Next("peer",null);
        Check(packet.Events.Any(e=>e.Seq==seq) && catalog.Status(draft.DraftId).Continuations!.Single().State=="sent","read counted as processed");
        board.Next("peer",packet.Cursor);
        catalog.Reconcile();
        Check(catalog.Status(draft.DraftId).Continuations!.Single() is {State:"received",Attempts:2},"missing event consumption receipt");
        board.Send("lead","new-event","任务有新消息","peer","work");
        catalog.Resume(draft.DraftId,"peer");
        var inFlight=catalog.Claim()!;
        board.Send("peer","permission","宿主要求授权","lead","work",new(FinishPermissionDenied:true));
        catalog.Reconcile();
        catalog.MarkSend(inFlight,"queued","模拟原生调用稍后才返回");
        Check(catalog.Claim() is null && catalog.Status(draft.DraftId).Activity!.AwaitingFinishPermission.SequenceEqual(["work"]) &&
            catalog.Status(draft.DraftId).Continuations!.Any(c=>c.State=="permission_blocked"),
            "a host-denied task received another automatic work prompt");
        Console.WriteLine("PASS lost native reminder retried once on the same ticket, bounded auto-resend, event cursor required for receipt.");
    }

    private static void MixedJoins(string root)
    {
        var catalog=new DispatchCatalog(root);
        ChatTarget[] targets=[new("reader",Host:"cli"),new("absent",Host:"cli"),
            new("matched",Guid.NewGuid().ToString("D")),new("other",Guid.NewGuid().ToString("D")),
            new("busy",Guid.NewGuid().ToString("D")),new("missing",Guid.NewGuid().ToString("D"))];
        var draft=catalog.SaveDraft("join","lead","p","c",targets.Select(t=>new WorkItem("task-"+t.Agent,t.Agent,"go","ok")).ToArray(),targets,null,null);
        catalog.PublishApproved(catalog.Approve(draft.DraftId,1));
        var path=Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject));
        var board=new ProjectStore(path);
        foreach(var t in targets.Where(t=>t.Agent is not ("absent" or "missing")))
            board.Join(t.Agent,t.Host,new(12341,t.Agent,"test"));
        while(catalog.Claim() is {} job) catalog.MarkSend(job,"sent","pending");
        static void Sql(string file,string statement)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file}.ToString());
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText=statement;
            cmd.ExecuteNonQuery();
        }
        // Old boards may include a member of the same name under a different host.
        Sql(Path.Combine(path,"project.sqlite"),"UPDATE members SET host='different' WHERE name='other'");
        Sql(Path.Combine(root,"dispatch.sqlite"),"""
            INSERT INTO continuations(ticket,task,signal,due,state)
            SELECT ticket,'task-busy',1,0,'sending' FROM wakes WHERE agent='busy'
            """);
        catalog.Reconcile();
        catalog.Reconcile();
        var jobs=catalog.Status(draft.DraftId,true).Deliveries.ToDictionary(job=>job.Agent);
        Check(jobs["matched"] is {State:"started",Detail:null} && jobs["reader"].State=="started" &&
            jobs["absent"].State=="awaiting_join" && new[]{"other","busy","missing"}.All(a=>jobs[a] is {State:"sent",Detail:"pending"}),
            "reconciliation crossed hosts, confirmed absent workers or consumed an active continuation");
        Console.WriteLine("PASS mixed native/MCP joins, mismatched identities, missing workers and in-flight continuations.");
    }

    private static void MixedReceipts(string root,bool interrupt=false)
    {
        const string worker="执行者 'α'", task="核验 1", peer="工人 β";
        var catalog=new DispatchCatalog(root);
        var draft=catalog.SaveDraft("回执","lead","派工","隔离数据",
            [new(task,worker,"接收","核对"),new("other",peer,"处理","确认")],
            [new(worker,Guid.NewGuid().ToString("D")),new(peer,Guid.NewGuid().ToString("D"))],null,null);
        string id=draft.DraftId;
        catalog.PublishApproved(catalog.Approve(id,1));
        var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject)));
        while (catalog.Claim() is {} ticket)
        {
            board.Join(ticket.Agent,"antigravity",new(12342,ticket.Agent,"test"));
            catalog.Started(ticket);
        }
        board.Join("lead","codex",new(12341,"lead","test"));
        var work=board.Next(worker,null).Assignment!.Work;
        board.Next(peer,null);
        long first=board.Send("lead","one","收到了",worker,task);
        long next=board.Send("lead","two","尚未确认",worker,null);
        board.Next(worker,first);
        board.Block(peer,"other","question",worker,"可以继续吗");
        long question=board.Snapshot(worker).Activity!.Questions.Single().QuestionEvent;
        board.Answer(worker,"question","继续");
        long waiting=board.Send("lead","waiting","没有新的领取记录",peer,"other");
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root,"dispatch.sqlite")}.ToString());
        db.Open();
        void Record(string agent,string name,long seq,string state)
        {
            using var cmd=db.CreateCommand();
            cmd.CommandText="""
                INSERT INTO continuations(ticket,task,signal,due,state,detail,attempts)
                SELECT ticket,$task,$seq,0,$state,'保留',1 FROM wakes WHERE agent=$agent
                """;
            cmd.Parameters.AddWithValue("$task",name);
            cmd.Parameters.AddWithValue("$seq",seq);
            cmd.Parameters.AddWithValue("$state",state);
            cmd.Parameters.AddWithValue("$agent",agent);
            Check(cmd.ExecuteNonQuery()==1,"missing wake");
        }
        Record(worker,task,work.Timing!.Ready!.Event,"closed");
        Record(worker,task,first,"sent");
        Record(peer,"other",first,"sent");
        Record(worker,"",next,"uncertain");
        Record(worker,"other",question,"sent");
        Record(peer,"other",waiting,"received");
        List<ContinuationReceipt> Read() => new DispatchCatalog(root,true).Status(id,true).Continuations!;
        var before=Read();
        Check(before is [{State:"received",Detail:null},{State:"sent",Detail:"保留"},{State:"received",Detail:null},
            {State:"uncertain",Detail:"保留"},{State:"received",Detail:null},{State:"received",Detail:"保留"}] &&
            before.All(r=>r.Attempts==1),"mixed continuation order, acknowledgement or detail changed");
        board.Next(worker,next);
        Check(Read()[3] is {State:"received",Detail:null},"new cursor did not consume pending notification");
        using var count=db.CreateCommand();
        count.CommandText="SELECT COUNT(*) FROM continuations WHERE state='received'";
        Check((long)count.ExecuteScalar()! == 1,"read-only inquiry persisted inferred receipts");

        // A newer denial blocks unanswered work only. A consumed signal takes priority, even for that same task.
        long denied=board.Send("lead","three","等待授权",worker,task);
        long other=board.Send("lead","four","其他负责人",peer,"other");
        Record(worker,task,denied,"uncertain");
        Record(peer,"other",other,"uncertain");
        board.Send(worker,"denied","宿主要求授权","lead",task,new(FinishPermissionDenied:true));
        Check(Read()[6] is {State:"uncertain",Detail:"保留"},"read-only view applied a permission transition");
        if (interrupt) RetryReceipts(db,catalog,id);
        else catalog.Reconcile();
        var reconciled=Read();
        Check(reconciled.Single(r=>r.Agent==worker && r.EventSequence==first).State=="received"
            && reconciled.Single(r=>r.EventSequence==denied) is {State:"permission_blocked",Detail:null}
            && reconciled.Single(r=>r.EventSequence==other) is {State:"uncertain",Detail:"保留"}
            && reconciled.Single(r=>r.State=="waiting").Agent==peer,
            "permission state leaked, overrode an ack, or skipped the peer's unanswered work");
        count.CommandText="SELECT COUNT(*) FROM continuations WHERE state='permission_blocked'";
        Check((long)count.ExecuteScalar()! == 1,"denial affected another task or replaced a durable acknowledgement");
    }

    private static void RetryReceipts(SqliteConnection db,DispatchCatalog catalog,string id)
    {
        using var count=db.CreateCommand();
        // Both members joined before their native send receipts arrived. Interrupt one
        // continuation update, then verify a retry records each join exactly once.
        count.CommandText="""
            UPDATE wakes SET state='sent' WHERE draft=$id;
            CREATE TRIGGER fail_once BEFORE UPDATE OF state ON continuations
            WHEN new.state='permission_blocked' BEGIN SELECT RAISE(ABORT,'interrupt receipt'); END;
            """;
        count.Parameters.AddWithValue("$id",id);
        count.ExecuteNonQuery();
        count.CommandText="SELECT COUNT(*) FROM progress_events WHERE draft=$id AND state='started'";
        long prior=(long)count.ExecuteScalar()!;
        try
        {
            catalog.Reconcile();
            throw new InvalidOperationException("receipt fault was not reached");
        }
        catch (SqliteException e) when (e.SqliteErrorCode==19 && e.Message.Contains("interrupt receipt")) { }
        using (var drop=db.CreateCommand())
        {
            drop.CommandText="DROP TRIGGER fail_once";
            drop.ExecuteNonQuery();
        }
        catalog.Reconcile();
        Check((long)count.ExecuteScalar()! == prior+2,"join acknowledgement lost or published twice after retry");
    }

    private static void LegacyColumns(string data,string folder)
    {
        var catalog=new DispatchCatalog(data);
        var draft=catalog.SaveDraft("columns","lead","plan","context",[new("a","worker","do","check")],
            [new("worker",Guid.NewGuid().ToString("D"))],null,null,folder);
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(data,"dispatch.sqlite")}.ToString());
        db.Open();
        object? Sql(string sql)
        {
            using var cmd=db.CreateCommand();
            cmd.Parameters.AddWithValue("$id",draft.DraftId);
            cmd.CommandText=sql;
            return cmd.ExecuteScalar();
        }
        Sql("""
            DROP INDEX drafts_workspace;
            ALTER TABLE drafts DROP COLUMN workspace;
            ALTER TABLE continuations DROP COLUMN attempts;
            INSERT INTO wakes(ticket,draft,agent,chat,state,touched) VALUES('old',$id,'worker','chat','started',0);
            INSERT INTO continuations(ticket,task,signal,due,state)
                VALUES('old','a',1,0,'sent'),('old','a',2,0,'uncertain'),('old','a',3,0,'closed');
            DROP TABLE progress_pages;
            CREATE TABLE progress_pages(draft TEXT PRIMARY KEY,final INTEGER NOT NULL DEFAULT 0,generation INTEGER NOT NULL DEFAULT 0);
            INSERT INTO progress_pages(draft,generation) VALUES($id,7);
            """);
        var legacy=new DispatchCatalog(data,readOnly:true);
        Check(!legacy.HasWorkspaceIndex() && legacy.Status(draft.DraftId,true).Continuations is {Count:3} &&
            Sql("SELECT COUNT(*) FROM pragma_table_info('continuations') WHERE name='attempts'") is 0L &&
            Sql("SELECT COUNT(*) FROM pragma_table_info('progress_pages')") is 3L,"legacy read changed the directory");
        catalog=new DispatchCatalog(data);
        Check(catalog.HasWorkspaceIndex() && Sql("SELECT group_concat(attempts,',' ORDER BY signal) FROM continuations") is "2,2,0",
            "migration lost the retry limit or counted unsent records");
        Check(catalog.TrySavePage(catalog.Status(draft.DraftId,true)) &&
            Sql("SELECT generation FROM progress_pages WHERE draft=$id") is 8L,"page migration reset the existing generation");
        Sql("UPDATE continuations SET attempts=1 WHERE signal=1");
        _=new DispatchCatalog(data);
        Check(Sql("SELECT attempts FROM continuations WHERE signal=1") is 1L,"reopening rewrote current retry counters");
    }

    private static void LegacyRead(string data,string folder)
    {
        var catalog=new DispatchCatalog(data);
        var draft=catalog.SaveDraft("升级前","lead","分工","现场",[new("window","worker","交窗口","能切换")],[new("worker",Guid.NewGuid().ToString("D"))],null,null,folder);
        catalog.PublishApproved(catalog.Approve(draft.DraftId,1));
        var ticket=catalog.Claim()!;
        catalog.Started(ticket);
        var dir=Path.Combine(data,"projects",ProjectCoordinator.ProjectScope(draft.RunProject));
        var board=new ProjectStore(dir);
        board.Join("lead","codex",new(12342,"lead","test"));
        board.Join("worker","antigravity",new(12341,"fixture","test"));
        board.Next("worker",null);
        board.Block("worker","window","old-question","lead","工程目录不可写");
        board.Answer("lead","old-question","交付至你可写的目录");
        board.Next("worker",null);
        board.Send("worker","old-files","原作者交付了旧版源码","lead","window");
        board.Send("lead","old-message","升级前的历史消息","worker","window");
        static void Sql(string file,string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file}.ToString());
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText=sql;
            cmd.ExecuteNonQuery();
        }
        Sql(Path.Combine(dir,"project.sqlite"),"DROP TABLE planned_hosts; DROP TABLE delivery_evidence; DROP TABLE wake_baseline");
        Sql(Path.Combine(data,"dispatch.sqlite"),"""
            DROP TABLE draft_routes;
            ALTER TABLE continuations DROP COLUMN attempts;
            UPDATE drafts SET spec=json_remove(spec,'$.Division','$.Targets[0].Host','$.Targets[0].Slot');
            """);
        var read=(PlanProgress)PlanDispatch.ReadWorkspace(data,"status",draft.DraftId,"");
        Check(read.Deliveries.Single().Host=="antigravity" && read.Activity!.Questions.Single().AnswerAcknowledged &&
            read.Activity.RecentMessages.Any(e=>e.Reference=="old-files") && read.Activity.Handoffs.Count==0,
            "read-only inspection of unmigrated data fabricated evidence or lost history");
        catalog=new DispatchCatalog(data);
        catalog.Reconcile();
        Check(catalog.Status(draft.DraftId).Continuations!.Count==0 && catalog.Claim() is null,"upgrade replayed an old directed message");
        catalog.Resume(draft.DraftId,"worker");
        Check(catalog.Claim() is {Continuation:true},"explicitly requested historic continuation was lost");
        Console.WriteLine("PASS pre-upgrade SQLite and JSON read-only inspection, legacy host identity, real question history, no unsolicited message replay on migration.");
    }
}
