using System.Diagnostics;
using System.IO;
using System.Text.Json;
using ModelContextProtocol.Client;
using static HarnessBridge.Checks.ProjectCheck;

namespace HarnessBridge.Checks;

internal static class DispatchCheck
{
    private static void Assert(bool ok,string why) { if (!ok) throw new InvalidOperationException(why); }
    private static async Task Until(Func<Task<bool>> condition,CancellationToken ct)
    { while (!await condition()) await Task.Delay(80,ct); }
    private static string Value(JsonElement obj,string key) => obj.GetProperty(key).GetString()!;

    // The batch shim appends asynchronously. Do not contend with its writer or count a partial line.
    private static async Task<string[]> WaitForCalls(string path,int expected,CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var reader=new StreamReader(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
                var text=reader.ReadToEnd();
                if (text.EndsWith('\n'))
                {
                    var lines=text.ReplaceLineEndings("\n")[..^1].Split('\n');
                    Assert(lines.Length<=expected,"native dispatch logged extra sends");
                    if (lines.Length==expected) return lines;
                }
            }
            catch (FileNotFoundException) { }
            catch (IOException e) when (e.HResult==unchecked((int)0x80070020)) { } // Windows sharing violation
            await Task.Delay(80,ct);
        }
    }

    internal static async Task<int> RunAsync(string root,string exe)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var ct=limit.Token;
        string shimDir=Path.Combine(root,"AG test bin");
        Directory.CreateDirectory(shimDir);
        string partial=Path.Combine(root,"partial-log.txt");
        Task<string[]> observed;
        using (var locked=File.Create(partial))
        {
            observed=WaitForCalls(partial,1,ct);
            Assert(!observed.IsCompleted,"locked log was treated as ready");
        }
        await File.WriteAllTextAsync(partial,"first",ct);
        var incomplete=WaitForCalls(partial,1,ct);
        Assert(!incomplete.IsCompleted,"partial dispatch line was treated as complete");
        await File.AppendAllTextAsync(partial," call\r\n",ct);
        Assert((await observed).Single()=="first call" && (await incomplete).Single()=="first call","lost a dispatch log line");
        string log=Path.Combine(root,"calls.txt");
        await File.WriteAllTextAsync(Path.Combine(shimDir,"agentapi.bat"),"@echo off\r\n>>\"%BRIDGE_TEST_LOG%\" echo %1 %~2 %~3\r\nexit /b 0\r\n",ct);
        var start=new ProcessStartInfo(exe) { UseShellExecute=false,CreateNoWindow=true };
        start.Environment["PATH"]=shimDir;
        start.Environment["BRIDGE_TEST_LOG"]=log;
        start.Environment["HARNESSBRIDGE_MCP_SERVER"]="bifrost_perf_candidate";
        foreach (var arg in new[]{"--antigravity-sidecar","--data",root}) start.ArgumentList.Add(arg);
        using var sidecar=Process.Start(start)!;
        Task<McpClient> Host(string role,string? data=null) => McpClient.CreateAsync(new StdioClientTransport(new()
            {Name=role,Command=exe,Arguments=["--side",role,"--data",data??root]}),cancellationToken:ct);
        try
        {
            await using var lead=await Host("codex");
            await using var worker=await Host("antigravity");
            string project="计费测试", marker=Guid.NewGuid().ToString("N"),chat=Guid.NewGuid().ToString("D");
            var tasks=new[] { new {id="code",assignee="builder",instruction="给出校验值",acceptance="标记一致",dependsOn=Array.Empty<string>(),deliverable="带标记的校验记录",kind="produce"},
                new {id="verify",assignee="lead",instruction="验证上游交付",acceptance="实际校验",dependsOn=new[]{"code"},deliverable="校验报告",kind="verify"} };
            const string collaboration="delegated";
            await Call(lead,"plan_draft",new {project,plan="初稿",context=marker,tasks,collaboration},true,ct);
            var targets=new[]{new {agent="builder",conversationId="https://127.0.0.1:4321/c/"+chat+"?project=outside-of-project"}};
            var input=new {project,plan="初稿",context=marker,tasks,targets,collaboration};
            await Call(worker,"plan_draft",input,true,ct);
            var draft=await Call(lead,"plan_draft",input,ct:ct);
            string id=Value(draft,"draftId");
            var version=await Call(lead,"plan_draft",new {project,plan="定稿",context=marker,tasks,collaboration,draftId=id,baseRevision=1},ct:ct);
            Assert(version.GetProperty("revision").GetInt32()==2,"revision missing");
            Assert(version.GetProperty("afterConfirmation").GetProperty("arguments").GetProperty("revision").GetInt32()==2,
                "revised draft advertised the old confirmation arguments");
            await Call(lead,"plan_execute",new {draftId=id,revision=1},true,ct);
            await Until(async()=>(await Call(lead,"plan_status",new {draftId=id},ct:ct)).GetProperty("sidecarOnline").GetBoolean(),ct);
            Assert(!File.Exists(log),"draft or stale approval sent a message");
            var executions=await Task.WhenAll(Call(lead,"plan_execute",new {draftId=id,revision=2},ct:ct),Call(lead,"plan_execute",new {draftId=id,revision=2},ct:ct));
            string leadKey=Value(executions[0],"member");
            Assert(leadKey==Value(executions[1],"member"),"duplicate approval created a new coordinator");
            string[] parts=(await WaitForCalls(log,1,ct)).Single().Split(' ');
            Assert(parts[0]=="send-message"&&parts[1]==chat&&parts[2]=="Harness"&&parts[4]=="dispatch"&&!string.Join(" ",parts).Contains(marker),"wrong target or proposal contents leaked into bootstrap");
            Assert(parts.Contains("bifrost_perf_candidate.work_start") && parts.Contains("bifrost_perf_candidate.project_join"),"named sidecar selected a different MCP server");
            string ticket=parts[5].TrimEnd('.');
            await Call(lead,"work_start",new {ticket},true,ct);
            string otherData=Path.Combine(root,"another-board");
            await using (var other=await Host("antigravity",otherData))
            {
                var rejected=await Call(other,"work_start",new {ticket},true,ct);
                Assert(rejected.GetString()!.Contains(otherData),"a ticket sent to another board did not identify the active data directory");
            }
            var joined=await Call(worker,"work_start",new {ticket},ct:ct);
            string workerKey=Value(joined,"member");
            Assert(Value(await Call(worker,"work_start",new {ticket},ct:ct),"member")==workerKey,"ticket replay changed membership");
            var first=await Call(worker,"work_next",new {member=workerKey,waitSeconds=0},ct:ct);
            Assert(Value(first.GetProperty("assignment").GetProperty("plan"),"context")==marker,"context mismatch");
            var received=first.GetProperty("assignment").GetProperty("work").GetProperty("task");
            Assert(Value(received,"assignee")=="builder" && Value(received,"acceptance")==tasks[0].acceptance &&
                Value(received,"instruction").Contains(tasks[0].deliverable),"worker did not receive approved ownership, deliverable and acceptance");
            await Call(worker,"work_block",new {member=workerKey,taskId="code",questionId="handoff",to="lead",
                question="当前工作区只读，可交付文本吗？"},ct:ct);
            var pending=await Call(lead,"plan_resume",new {draftId=id,agent="builder"},ct:ct);
            Assert(pending.GetProperty("continuations").GetArrayLength()==0 && File.ReadAllLines(log).Length==1,
                "an unanswered host permission question caused a wake");
            await Call(lead,"work_answer",new {member=leadKey,questionId="handoff",answer="按原任务交付文本。"},ct:ct);
            // Keep the worker chat idle, with its MCP server alive and no work_next waiter.
            await Until(async()=>(await Call(lead,"plan_status",new {draftId=id},ct:ct)).GetProperty("continuations")
                .EnumerateArray().Any(c=>Value(c,"state")=="sent"),ct);
            var resumeLine=File.ReadAllLines(log);
            Assert(resumeLine.Length==2 && resumeLine[1].StartsWith("send-message "+chat+" Harness Bridge resume "+ticket+"."),
                "native resume must address the original conversation and ticket exactly once");
            await Task.WhenAll(Call(lead,"plan_resume",new {draftId=id,agent="builder"},ct:ct),
                Call(lead,"plan_resume",new {draftId=id,agent="builder"},ct:ct));
            var resumed=await Call(worker,"work_next",new {member=workerKey,waitSeconds=0},ct:ct);
            Assert(Value(resumed.GetProperty("assignment").GetProperty("clarifications")[0],"answer")=="按原任务交付文本。",
                "the resumed worker missed the original answer");
            await Until(async()=>(await Call(lead,"plan_status",new {draftId=id},ct:ct)).GetProperty("continuations")
                .EnumerateArray().Any(c=>Value(c,"state")=="received"),ct);
            var inspected=(PlanProgress)PlanDispatch.ReadWorkspace(root,"status",id,"");
            Assert(inspected.Continuations is [{TaskId:"code",State:"received"}],
                "read-only diagnosis lost the work receipt");
            Console.WriteLine("PASS idle worker resumed by native agentapi in the original chat after work_answer, same ticket and task, no second send, receipt verified by work_next, unresolved permission left pending.");
            // A later approved plan pins the saved binding and waits its turn in this same conversation.
            var next=await Call(lead,"plan_draft",new {project,plan="下一轮",context=marker,tasks,collaboration},ct:ct);
            string nextId=Value(next,"draftId");
            await Call(lead,"plan_execute",new {draftId=nextId,revision=1},ct:ct);
            await Task.Delay(1200,ct);
            Assert(File.ReadAllLines(log).Length==2,"same conversation received overlapping kickoffs");
            var envelope=await Call(lead,"work_next",new {member=leadKey,waitSeconds=0},ct:ct);
            var blocked=Call(lead,"work_next",new {member=leadKey,after=envelope.GetProperty("cursor").GetInt64(),waitSeconds=10},ct:ct);
            await Task.Delay(250,ct);
            Assert(!blocked.IsCompleted,"lead did not wait for the remote result");
            await Call(worker,"work_finish",new {member=workerKey,taskId="code",result=marker},ct:ct);
            var verify=await blocked;
            Assert(Value(verify.GetProperty("assignment").GetProperty("inputs")[0],"result")==marker,"completed task lacked the remote result");
            await Call(lead,"work_finish",new {member=leadKey,taskId="verify",result="validated"},ct:ct);
            Assert(Value(await Call(lead,"plan_status",new {draftId=id},ct:ct),"state")=="complete","execution did not finish");
            string again=(await WaitForCalls(log,3,ct))[2];
            Assert(again.StartsWith("send-message "+chat+" ")&&!again.Contains(ticket),"binding or unique ticket lost");
            await Call(lead,"plan_execute",new {draftId=id,revision=2},ct:ct);
            Assert(File.ReadAllLines(log).Length==3,"completed plan sent again");
            Console.WriteLine("PASS draft makes zero sends, stale revision and wrong host rejected, simultaneous execution and ticket replay idempotent, exact conversation pinned and reused, one active run per chat, waiting lead receives true MCP result.");
        }
        finally
        {
            if (!sidecar.HasExited) { sidecar.Kill(entireProcessTree:true); await sidecar.WaitForExitAsync(); }
        }
        Recovery(root);
        FastDependencyWake(Path.Combine(root,"dependency-wake"));
        FastDependencyWake(Path.Combine(root,"confirmed-idle"),confirmedIdle:true);
        await ConcurrentChatsAsync(Path.Combine(root,"concurrent-chats"));
        ReopenSeveralOwners(Path.Combine(root,"several-owners"));
        ScopedClaims(Path.Combine(root,"scoped-claims"));
        OriginalOwners(Path.Combine(root,"original-owners"));
        await CompatibilityAsync(Path.Combine(root,"legacy"),exe,ct);
        await WorkspaceRoutingCheck.Run(root,exe,ct);
        await DivisionCheck.RunAsync(Path.Combine(root,"只读分工"),exe);
        await ProgressAlertsAsync(Path.Combine(root,"monitor-retry"),shimDir);
        return 0;
    }

    private static async Task ProgressAlertsAsync(string root,string shimDir)
    {
        var catalog=new DispatchCatalog(root,origin:"antigravity");
        string folder=Directory.CreateDirectory(Path.Combine(root,"workspace")).FullName;
        (string Id,string Chat,JsonElement Call) Block(string name)
        {
            string target=Guid.NewGuid().ToString("D"),chat=Guid.NewGuid().ToString("D");
            var plan=catalog.SaveDraft(name,"lead","plan","context",[new("task","worker","work","done")],
                [new("worker",target,Host:"codex")],null,null,folder,codexChats:[new(target,DateTimeOffset.UtcNow)]);
            catalog.PublishApproved(catalog.Approve(plan.DraftId,plan.Revision));
            catalog.MarkSend(catalog.Claim()!,"settings_blocked","check model");
            var call=JsonSerializer.SerializeToElement(new {name="call_mcp_tool",args=new {
                ServerName=AntigravitySidecar.ConfiguredServerName,ToolName="plan_execute",
                Arguments=new {draftId=plan.DraftId,revision=plan.Revision}}});
            return (plan.DraftId,chat,call);
        }

        // Both jobs must already be blocked before the monitor starts. A live
        // queued -> sending -> blocked transition can legitimately change the alert key.
        var first=Block("delayed");
        var second=Block("immediate");
        Assert(catalog.ObserveExecution(first.Call,first.Chat),"could not attach first coordinator");
        string log=Path.Combine(root,"alerts.txt");
        string? oldPath=Environment.GetEnvironmentVariable("PATH"),oldLog=Environment.GetEnvironmentVariable("BRIDGE_TEST_LOG");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var timer=Stopwatch.StartNew();
        Task? monitor=null;
        try
        {
            Environment.SetEnvironmentVariable("PATH",folder); // empty, the first attempt must re-arm
            Environment.SetEnvironmentVariable("BRIDGE_TEST_LOG",log);
            monitor=AntigravitySidecar.MonitorProgressAsync(root,stop.Token,root);
            Environment.SetEnvironmentVariable("PATH",shimDir);
            Assert(catalog.ObserveExecution(second.Call,second.Chat),"could not attach second coordinator");
            DispatchSignal.Notify(root,DispatchChannel.Progress);
            var calls=await WaitForCalls(log,2,stop.Token);
            Assert(calls[0].StartsWith("send-message "+second.Chat+" Harness Bridge status update "+second.Id) &&
                calls[1].StartsWith("send-message "+first.Chat+" Harness Bridge status update "+first.Id) &&
                timer.Elapsed>=TimeSpan.FromSeconds(5),$"alert order or cooldown failed after {timer.Elapsed}: expected {second.Id}, {first.Id}, got {string.Join(", ",calls)}");
            for(int i=0;i<3;i++)
            {
                DispatchSignal.Notify(root,DispatchChannel.Progress);
                await Task.Delay(100,stop.Token);
            }
            Assert(File.ReadAllLines(log).Length==2,"unchanged alerts were delivered more than once");
        }
        finally
        {
            stop.Cancel();
            try { if(monitor is not null) await monitor; }
            catch (OperationCanceledException) when(stop.IsCancellationRequested) { }
            finally
            {
                Environment.SetEnvironmentVariable("PATH",oldPath);
                Environment.SetEnvironmentVariable("BRIDGE_TEST_LOG",oldLog);
            }
        }
        Console.WriteLine("PASS delayed alert retry, independent coordinator and unchanged alert suppression.");
    }

    private static async Task CompatibilityAsync(string root,string exe,CancellationToken ct)
    {
        var db=new DispatchCatalog(root);
        string file=Path.Combine(root,"计划 输入.json");
        async Task<JsonElement> Invoke(string action,object input)
        {
            await File.WriteAllTextAsync(file,JsonSerializer.Serialize(input),ct);
            var start=new ProcessStartInfo(exe) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach (string arg in new[]{"--plan-file",action,file,"--data",root}) start.ArgumentList.Add(arg);
            using var child=Process.Start(start)!;
            Task<string> log=child.StandardOutput.ReadToEndAsync(ct),error=child.StandardError.ReadToEndAsync(ct);
            await child.WaitForExitAsync(ct);
            Assert(child.ExitCode==0,"plan-file failed: "+await error);
            using var json=JsonDocument.Parse(await log);
            return json.RootElement.Clone();
        }

        string chat=Guid.NewGuid().ToString("D");
        var draft=await Invoke("draft",new {project="旧对话",plan="处理一项工作",context="本地用途",
            tasks=new[]{new {id="code",assignee="builder",instruction="返回结果",acceptance="检查正文"}},
            targets=new[]{new {agent="builder",conversationId=chat}}});
        string id=Value(draft,"draftId");
        Assert(db.ReadDraft(id).Content.Coordinator=="lead" && db.Claim() is null,"legacy draft was not inert or ignored its default coordinator");
        db.Beat(); // Isolated test profile stands in for an online desktop service.
        var confirmation=draft.GetProperty("afterConfirmation");
        Assert(Value(confirmation,"tool")=="plan_execute" && Value(confirmation.GetProperty("arguments"),"draftId")==id,
            "legacy draft did not name the same bridge tool and draft as MCP");
        var approved=await Invoke("execute",new {draftId=id.ToUpperInvariant(),revision=1});
        string run=Value(approved.GetProperty("progress"),"runProject");
        var job=db.Claim() ?? throw new InvalidOperationException("old chat did not dispatch");
        Assert(job.Chat==chat && AntigravitySidecar.Prompt(job).Contains("project_join with project "+run+" and agent builder"),"legacy bootstrap names the wrong run or assignee");
        db.MarkSend(job,"sent",null);
        await using var worker=new ProjectCoordinator(new LaunchOptions("antigravity","default",root,null));
        var joined=await worker.JoinAsync(run,"builder",ct);
        var work=await worker.NextAsync(joined.Member,null,0,ct);
        Assert(work.Assignment?.Work.Task.Id=="code","old chat could not take the actual assignment");
        await worker.FinishAsync(joined.Member,"code","旧聊天已交付",ct);
        var status=await Invoke("status",new {draftId=id});
        Assert(Value(status,"state")=="complete" && Value(status.GetProperty("deliveries")[0],"state")=="complete","completion raced the legacy acknowledgement");
        PlannedTask[] split=[
            new("api","lead","发布读取接口","样例能按 ID 打开",[],"接口与样例","produce"),
            new("editor","builder","接入编辑器","通过样例保存中文",["api"],"编辑器组件及保存测试","produce")];
        var structured=await Invoke("draft",new {project="联合编辑器",plan="按接口交接",context="旧工具清单的结构化草案",
            collaboration="joint",tasks=split,targets=new[]{new {agent="builder",conversationId=chat}}});
        var saved=db.ReadDraft(Value(structured,"draftId"));
        Assert(saved.State=="draft" && saved.Content.Tasks[1].Instruction.Contains(split[1].Deliverable!) &&
            saved.Content.Tasks[1].DependsOn!.SequenceEqual(["api"]) && db.Claim() is null,"plan-file lost an approved work boundary or dispatched a draft");
        Console.WriteLine("PASS existing Codex plan-file and Antigravity project_join share the same approval, pinned target, completed work and delivery state.");
    }

    private static void OriginalOwners(string root)
    {
        var catalog=new DispatchCatalog(root);
        var draft=catalog.SaveDraft("署名验收","lead","远端实现，本地验证","隔离测试",
            [new("desktop","builder","实现桌面","提交窗口源码"),new("release","lead","测试并打包","验证远端源码",["desktop"])],
            [new("builder",Guid.NewGuid().ToString("D"))],null,null);
        catalog.PublishApproved(catalog.Approve(draft.DraftId,1));
        var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject)));
        board.Join("lead","codex",new(12341,"local-A","test"));
        board.Join("builder","antigravity",new(12342,"local-B","test"));
        board.Assign("lead",new("local-release","lead","独立本地试验","可启动"));
        board.Next("lead",null);
        board.Finish("lead","local-release","本地版本已通过");
        var before=catalog.Status(draft.DraftId,readOnly:true).OriginalHandoff!;
        Assert(!before.AllSubmittedByOwners && before.AdditionalTaskIds.SequenceEqual(["local-release"]) &&
            before.Tasks.All(t=>t.CompletionEvent is null),"supplemental local success replaced an approved task");
        board.Next("builder",null);
        board.Finish("builder","desktop","原成员实现");
        board.Next("lead",null);
        board.Finish("lead","release","基于原成员交付验收");
        var after=catalog.Status(draft.DraftId,readOnly:true).OriginalHandoff!;
        Assert(after.AllSubmittedByOwners && after.Tasks[0] is { SubmittedBy:"builder",SubmittedFrom:"antigravity",CompletionEvent:>0 }
            && after.Tasks[1].CompletionEvent>after.Tasks[0].CompletionEvent,"original completion source is missing");
        var wrong=after.Tasks[0] with { SubmittedFrom="codex" };
        Assert(!(new OriginalHandoff([wrong],[])).AllSubmittedByOwners,"wrong host credited for a remote delivery");
        board.Assign("lead",new("extra-b","builder","补交","包"));
        board.Assign("lead",new("late","reviewer","复查","记录"));
        board.Assign("lead",new("unknown","guest","整理","清单"));
        board.Join("reviewer","vscode",new(12343,"local-C","test"));
        board.Next("reviewer",null);
        board.Finish("reviewer","late","已复查");
        var extended=board.DispatchWork(draft.Content).Item2;
        Assert(!extended.AllSubmittedByOwners && extended.Tasks.SequenceEqual(after.Tasks)
            && extended.AdditionalTaskIds.SequenceEqual(["local-release","extra-b","late","unknown"])
            && extended.AdditionalSubmissions is [{ExpectedHost:"codex"},{ExpectedHost:"antigravity"},
                {ExpectedHost:"vscode",SubmittedBy:"reviewer",SubmittedFrom:"vscode"},{ExpectedHost:"unbound",SubmittedBy:null}],
            "new owners changed approval, host fallback or task order");
        var incomplete=draft.Content with { Tasks=[..draft.Content.Tasks,new("lost","builder","已批","原产物")] };
        Assert(board.DispatchWork(incomplete).Item2.Tasks.Last() is { State:"missing",ExpectedHost:"antigravity",CompletionEvent:null },
            "a missing approved task was credited");
        try { board.DispatchWork(draft.Content with {Targets=[]}); throw new Exception("missing approved host accepted"); }
        catch(InvalidOperationException) { }
        Console.WriteLine("PASS original work receipts follow the approved IDs, producer host and actual finish events; a completed Codex substitute cannot satisfy them.");
    }

    private static void FastDependencyWake(string root,bool confirmedIdle=false)
    {
        var catalog=new DispatchCatalog(root);
        var draft=catalog.SaveDraft("交接检查","lead","依据接口并行","隔离测试",
            [new("api","lead","发布接口","样例可读"),new("app","builder","接入接口","读出样例",["api"])],
            [new("builder",Guid.NewGuid().ToString("D"))],null,null);
        catalog.PublishApproved(catalog.Approve(draft.DraftId,1));
        var job=catalog.Claim()!;
        catalog.MarkSend(job,"sent",null);
        catalog.Started(job);
        var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject)));
        board.Join("lead","codex",new(12341,"local-test-A","test"));
        board.Join("builder","antigravity",new(12342,"local-test-B","test"));
        Assert(catalog.Resume(draft.DraftId,"builder").Continuations!.Count==0,"unmet prerequisite triggered a chat notification");
        board.Next("lead",null);
        board.Finish("lead","api","已交付");
        catalog.Reconcile();
        Assert(catalog.Status(draft.DraftId).Continuations is [{State:"waiting",TaskId:"app"}],"ready dependency was not observed");
        if (confirmedIdle)
        {
            catalog.ObserveWorkerIdle(Guid.NewGuid().ToString("D"),true);
            catalog.Reconcile();
            Assert(catalog.Claim() is null,"idle receipt crossed into another chat");
            catalog.ObserveWorkerIdle(job.Chat,true);
            catalog.Reconcile();
            var wake=catalog.Claim();
            Assert(wake is {Continuation:true} && wake.Ticket==job.Ticket && wake.Chat==job.Chat,"confirmed idle owner did not receive its dependency immediately");
            catalog.MarkSend(wake!,"sent",null);
        }
        board.Next("builder",null);
        catalog.Reconcile();
        Assert(catalog.Claim() is null && catalog.Resume(draft.DraftId,"builder").Continuations is [{State:"received"}],
            "an active MCP waiter received a duplicate native wake");
    }

    private static void ScopedClaims(string root)
    {
        var db=new DispatchCatalog(root,origin:"antigravity");
        string folder=Directory.CreateDirectory(Path.Combine(root,"one")).FullName;
        var pi=new PiConnection(folder,"original",Guid.NewGuid());
        var alternate=pi with {Chat="different"};
        var elsewhere=pi with {Workspace=Directory.CreateDirectory(Path.Combine(root,"two")).FullName};
        string Approve(string name,PiConnection? link)
        {
            string chat=Guid.NewGuid().ToString("D");
            var draft=db.SaveDraft(name,"lead","plan","context",[new("a","worker","do","test")],
                [new("worker",chat,Host:"codex")],null,null,link?.Workspace??folder,
                codexChats:[new(chat,DateTimeOffset.UnixEpoch)],pi:link);
            return db.Approve(draft.DraftId,draft.Revision).DraftId;
        }
        string outside=Approve("outside",elsewhere),other=Approve("other",alternate),main=Approve("main",pi),native=Approve("desktop",null);
        db.Reconcile(pi);
        Assert(db.ReadDraft(main).State=="running" && new[]{outside,other,native}.All(id=>db.ReadDraft(id).State=="approved"),
            "Pi reconciliation published another workspace or session");
        db.Reconcile();
        var primary=db.Claim(pi:pi)!;
        Assert(primary.DraftId==main && db.Claim(pi:pi) is null,"scoped claim escaped the Pi chat");
        var second=db.Claim(pi:alternate)!;
        Assert(second.DraftId==other && db.Claim([primary.Ticket,second.Ticket],elsewhere)?.DraftId==outside,
            "concurrent claims crossed coordinator scopes");
        var desktop=db.Claim()!;
        Assert(desktop.DraftId==native,"unscoped native job was consumed by Pi");
        using var store=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {DataSource=Path.Combine(root,DispatchCatalog.FileName("antigravity"))}.ToString());
        store.Open();
        using var command=store.CreateCommand();
        command.CommandText="""
            UPDATE wakes SET touched=0;
            INSERT INTO continuations(ticket,task,signal,due,state) SELECT ticket,'a',1,0,'sending' FROM wakes
            """;
        command.ExecuteNonQuery();
        Assert(db.Claim(pi:pi) is null,"recovered ambiguous ticket was resent");
        foreach (string id in new[]{main,other,outside,native})
        {
            var p=db.Status(id,true);
            string expected=id==main?"uncertain":"sending";
            Assert(p.Deliveries.Single().State==expected && p.Continuations!.Single().State==expected,
                "stale ticket recovery changed another Pi scope or left its continuation behind");
        }
        string owner=Guid.NewGuid().ToString("D");
        command.CommandText="INSERT INTO coordinator_returns(draft,chat) VALUES($draft,$owner)";
        command.Parameters.AddWithValue("$draft",native);
        command.Parameters.AddWithValue("$owner",owner);
        command.ExecuteNonQuery();
        db.AllowWorkspace(native,folder);
        Assert(db.ClaimWorkspaceNotice()==(native,owner) && db.ClaimWorkspaceNotice() is null,"workspace notice was lost or repeated");
        db.RearmWorkspaceNotice(native);
        Assert(db.ClaimWorkspaceNotice()==(native,owner),"workspace notice could not be retried");
        PlanProgress status=db.Status(native,true);
        PlanProgress Stage(string stage,string? problem=null)=>status with {Display=status.Display! with {Stage=stage,Headline="headline",Problem=problem}};
        var blocked=Stage("blocked","needs review");
        Assert(db.Alert(Stage("working")) is null && db.Alert(Stage("queued")) is null && db.Alert(blocked)==(owner,"headline needs review") &&
            db.Alert(blocked) is null && db.Alert(Stage("waiting")) is null && db.Alert(Stage("queued")) is null,"incorrect alert transition or duplicate");
        Assert(db.Alert(Stage("working"))==(owner,"recovered") && db.Alert(Stage("working")) is null,"recovery notice missing or repeated");
        Assert(db.Alert(blocked with {State="complete"}) is null && db.Alert(blocked with {CoordinatorHost="pi"}) is null,"sent after completion or to Pi");
        db.RearmAlert(native,"recovered");
        Assert(db.Alert(Stage("working")) is null && db.Alert(Stage("queued","busy"))==(owner,"headline busy"),"incorrect alert re-arm");
    }

    private static void ReopenSeveralOwners(string root)
    {
        var catalog=new DispatchCatalog(root);
        string[] owners=["z-worker","a-worker","m-worker"];
        string[] chats=[Guid.NewGuid().ToString("D"),Guid.NewGuid().ToString("D")];
        var tasks=owners.Select(agent=>new WorkItem("task-"+agent,agent,"build","owner review")).ToArray();
        var draft=catalog.SaveDraft("shared","lead","run","handoff",tasks,
            [new(owners[0],chats[0]),new(owners[1],chats[1]),new(owners[2],Host:"grok-build")],null,null);
        catalog.PublishApproved(catalog.Approve(draft.DraftId,1));
        var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject)));
        var tickets=new List<WakeJob>();
        while (catalog.Claim() is {} wake)
        {
            tickets.Add(wake);
            catalog.MarkSend(wake,"sent",null);
            catalog.Started(wake);
        }
        Assert(tickets.Select(job=>job.Chat).SequenceEqual(chats.Reverse()),"native dispatch did not follow pinned owner order");
        foreach (var owner in owners)
        {
            board.Join(owner,owner==owners[2]?"grok-build":"antigravity",new(12341,"several-"+owner,"test"));
            Assert(board.Next(owner,null).Assignment?.Work.Task.Assignee==owner,"assigned work changed owner");
            board.Finish(owner,"task-"+owner,"ok");
        }
        Assert(catalog.Status(draft.DraftId).State=="complete","mixed run did not close");
        foreach (var owner in owners) board.Assign("lead",new("append-"+owner,owner,"another","ok"));
        DispatchCatalog.AssignmentCommitted(root,draft.RunProject);
        var active=catalog.Status(draft.DraftId,true);
        Assert(active.State=="running" && active.Deliveries.All(d=>d.State=="started") && active.Deliveries.Count==3,
            "some original owners were not reopened");
        Assert(tickets.All(job=>catalog.ReadTicket(job.Ticket).Job==job),"reopen replaced original tickets or routes");
        foreach (var owner in owners)
            Assert(board.Next(owner,null).Assignment?.Work.Task.Id=="append-"+owner,"append did not return to the original owner");
        var follow=catalog.SaveDraft("shared","lead","next","ctx",tasks[..2],null,null,null);
        Assert(follow.Content.Targets.Select(t=>t.ConversationId).SequenceEqual(chats.Reverse()),"project bindings were not preserved");
    }

    private static async Task ConcurrentChatsAsync(string root)
    {
        var catalog=new DispatchCatalog(root);
        string chatA=Guid.NewGuid().ToString("D"), chatB=Guid.NewGuid().ToString("D");
        PlanProposal Publish(string name,string chat)
        {
            var d=catalog.SaveDraft(name,"lead","并发传递","测试",[new("task","builder","回传标记","收到同一标记")],
                [new("builder",chat)],null,null);
            var approved=catalog.Approve(d.DraftId,1);
            catalog.PublishApproved(approved);
            catalog.PublishApproved(approved);
            return d;
        }
        var first=Publish("first",chatA);
        var next=Publish("second",chatA);
        var independent=Publish("independent",chatB);
        var order=new System.Collections.Concurrent.ConcurrentQueue<(string,string)>();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherDone=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nextDone=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pump=DispatchPump.RunAsync(root,"codex",async (db,job,ct)=>
        {
            order.Enqueue((job.DraftId,job.Chat));
            if (job.DraftId==first.DraftId) await release.Task.WaitAsync(ct);
            db.MarkSend(job,"sent",null);
            db.Started(job);
            var draft=db.ReadDraft(job.DraftId);
            var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(draft.RunProject)));
            board.Join("builder","antigravity",new(12445,"test","local"));
            board.Next("builder",null);
            board.Finish("builder","task",job.Ticket);
            if (job.DraftId==independent.DraftId) otherDone.TrySetResult();
            if (job.DraftId==next.DraftId) nextDone.TrySetResult();
        },stop.Token);
        try
        {
            await otherDone.Task.WaitAsync(stop.Token);
            Assert(order.SequenceEqual([(first.DraftId,chatA),(independent.DraftId,chatB)]),"independent chat stalled or a busy chat received a second delivery");
            release.SetResult();
            await nextDone.Task.WaitAsync(stop.Token);
        }
        finally { stop.Cancel(); release.TrySetResult(); await pump; }
        Assert(order.SequenceEqual([(first.DraftId,chatA),(independent.DraftId,chatB),(next.DraftId,chatA)]),"lost, misrouted or duplicate ticket");
        Console.WriteLine("PASS independent chat delivered while first is blocked; same-chat FIFO, duplicate publication and exact destinations verified.");
    }

    private static void Recovery(string root)
    {
        var path=Path.Combine(root,"restart");
        var db=new DispatchCatalog(path);
        string chat=Guid.NewGuid().ToString("D");
        var draft=db.SaveDraft("恢复","lead","确认之后恢复发布","上下文",[new WorkItem("T","伙伴 A","完成","验证")],
            [new ChatTarget("伙伴 A",chat)],null,null);
        db.Approve(draft.DraftId,1);
        db=new DispatchCatalog(path);
        db.Reconcile();
        var job=db.Claim() ?? throw new InvalidOperationException("durable approval lost");
        Assert(AntigravitySidecar.Prompt(job).Contains(@"\u4F19\u4F34\u0020A"),"unsafe alias in batch arguments");
        db.MarkSend(job,"uncertain","simulated lost acknowledgement");
        db.Reconcile();
        Assert(db.Claim() is null,"ambiguous send was blindly repeated");
        db.Retry(draft.DraftId,job.Agent);
        var retry=db.Claim();
        Assert(retry?.Ticket==job.Ticket && retry?.Chat==chat,"recovery changed target or ticket");
        db.Started(job);
        db.MarkSend(job,"sent",null);
        Assert(db.Status(draft.DraftId).Deliveries.Single().State=="started","late CLI receipt overwrote worker acknowledgement");
        Console.WriteLine("PASS approved-run recovery, safe Windows argument encoding, ambiguous receipt handling and stable manual retry.");
    }
}
