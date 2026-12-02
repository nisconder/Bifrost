using System.Diagnostics;
using System.IO;
using System.Text.Json;
using ModelContextProtocol.Client;
using static HarnessBridge.Checks.ProjectCheck;

namespace HarnessBridge.Checks;

internal static class ReverseDispatchCheck
{
    private static void Check(bool condition,string message)
    { if (!condition) throw new InvalidOperationException(message); }

    // Run in a separate process as the protocol fixture. Real desktop acceptance uses the installed Codex.
    internal static int Serve()
    {
        string data=Environment.GetEnvironmentVariable("HB_TEST_CODEX")!;
        var fixture=JsonDocument.Parse(File.ReadAllText(Path.Combine(data,"fixture.json"))).RootElement;
        string chat=fixture.GetProperty("chat").GetString()!;
        string dedicated=fixture.GetProperty("dedicated").GetString()!;
        string folder=fixture.GetProperty("folder").GetString()!;
        string? createdFolder=null;
        string effortFile=Path.Combine(data,"thread-effort");
        string Effort()=>File.Exists(effortFile)?File.ReadAllText(effortFile):"medium";
        object Thread(string id,string cwd,string origin="Codex Desktop") => new {id,cwd,originator=origin,updatedAt=10,name="fixture",model="fixture-model",reasoningEffort=Effort()};
        void Write(object message) { Console.WriteLine(JsonSerializer.Serialize(message));Console.Out.Flush(); }
        while (Console.ReadLine() is { } line)
        {
            using var doc=JsonDocument.Parse(line);var rpc=doc.RootElement;
            if (!rpc.TryGetProperty("id",out var id)) continue;
            var p=rpc.GetProperty("params");string? method=rpc.GetProperty("method").GetString();
            if (method=="thread/resume" && File.Exists(Path.Combine(data,"desktop-owns-chat")))
            {
                Write(new {id,error=new {code=-32000,message="thread already has an active writer"}});
                continue;
            }
            object response=method switch
            {
                "initialize" => new {},
                "thread/list" => new {data=new[]{Thread(chat,folder),Thread(Guid.NewGuid().ToString(),folder+"-other"),
                    Thread(Guid.NewGuid().ToString(),folder,"unrelated-client")},nextCursor=(string?)null},
                "thread/turns/list" => new {data=new[]{new {status="completed"}}},
                "thread/resume" when p.GetProperty("threadId").GetString()==chat => new {thread=Thread(chat,folder),model="fixture-model",reasoningEffort=Effort()},
                "thread/read" when p.GetProperty("threadId").GetString()==chat => new {thread=Thread(chat,folder)},
                "model/list" => new {data=new[]{new {id="fixture-model",model="fixture-model",supportedReasoningEfforts=new[]{new {reasoningEffort="medium"},new {reasoningEffort="high"}}}}},
                "thread/start" => new {thread=Thread(dedicated,createdFolder=p.GetProperty("cwd").GetString()!,"harness_bridge")},
                "thread/name/set" when createdFolder is not null && p.GetProperty("threadId").GetString()==dedicated => new {},
                "turn/start" when p.GetProperty("threadId").GetString()==chat || (createdFolder is not null && p.GetProperty("threadId").GetString()==dedicated) => new {turn=new {id="turn1"}},
                _ => throw new InvalidOperationException("Unexpected RPC: "+method)
            };
            if (method=="turn/start")
            {
                if (p.TryGetProperty("effort",out var selected)) File.WriteAllText(effortFile,selected.GetString()!);
                File.AppendAllText(Path.Combine(data,"turns"),p.GetProperty("input")[0].GetProperty("text").GetString()+Environment.NewLine);
            }
            Write(new {id,result=response});
            if (method=="turn/start") Write(new {method="turn/completed",@params=new {threadId=p.GetProperty("threadId").GetString(),turn=new {id="turn1",status="completed"}}});
        }
        return 0;
    }

    internal static async Task<int> RunAsync(string root,string exe)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var ct=limit.Token;
        string folder=Directory.CreateDirectory(Path.Combine(root,"工程")).FullName;
        string chat=Guid.NewGuid().ToString();
        string dedicated=Guid.NewGuid().ToString();
        File.WriteAllText(Path.Combine(root,"fixture.json"),JsonSerializer.Serialize(new {folder,chat,dedicated}));
        Environment.SetEnvironmentVariable("HARNESSBRIDGE_CODEX_CLI",Environment.ProcessPath);
        Environment.SetEnvironmentVariable("HB_TEST_CODEX",root);
        Environment.SetEnvironmentVariable("CODEX_THREAD_ID",chat);
        new DispatchCatalog(root).ObserveChat(Guid.NewGuid().ToString(),[folder],null);
        using var serviceStop=new CancellationTokenSource();
        var desktopLinks=new System.Collections.Concurrent.ConcurrentQueue<Uri>();
        void OpenDesktop(Uri uri)
        {
            desktopLinks.Enqueue(uri);
            // A missing protocol handler must surface in progress without aborting native dispatch.
            if (uri.AbsolutePath=="/new") throw new System.ComponentModel.Win32Exception(1155);
        }
        Task service=CodexDispatch.RunAsync(root,serviceStop.Token,OpenDesktop);
        Task<McpClient> Host(string role)=>McpClient.CreateAsync(new StdioClientTransport(new()
            {Name=role,Command=exe,Arguments=["--side",role,"--data",root]}),cancellationToken:ct);
        try
        {
            await using var lead=await Host("antigravity");
            await using var worker=await Host("codex");
            async Task<JsonElement> Lead(string tool,object input)=>await Call(lead,tool,input,ct:ct);
            var choice=await Lead("plan_targets",new {workspace=folder});
            Check(!choice.TryGetProperty("antigravityDesktop",out _),"Codex target incorrectly inherited Antigravity model restrictions");
            Check(choice.GetProperty("target").GetProperty("conversationId").GetString()==chat &&
                choice.GetProperty("candidates").GetArrayLength()==1,"reverse discovery crossed project or client identities");
            var tasks=new[]{new WorkItem("proof","builder","return token","matches"),new WorkItem("verify","lead","verify","checked",["proof"])};
            var wrong=new[]{new ChatTarget("builder",Guid.NewGuid().ToString(),Host:"codex")};
            await Call(lead,"plan_draft",new {project="test",workspace=folder,plan="reverse",context="sample",tasks,targets=wrong},true,ct);
            var draft=await Lead("plan_draft",new {project="test",workspace=folder,plan="reverse",context="sample",tasks,workspaceAccess="workspace-write",reasoningEffort="high"});
            string id=draft.GetProperty("draftId").GetString()!;
            var scopeCatalog=new DispatchCatalog(root,origin:"antigravity");
            Check(!scopeCatalog.MayWrite(id,folder),"unconfirmed draft acquired workspace access");
            string calls=Path.Combine(root,"turns");
            Check(!File.Exists(calls),"draft woke a chat before confirmation");
            await Call(worker,"plan_execute",new {draftId=id,revision=1},true,ct);
            var run=await Lead("plan_execute",new {draftId=id,revision=1});
            Check(scopeCatalog.MayWrite(id,folder) && !scopeCatalog.MayWrite(id,folder+"-other"),"workspace access went outside the confirmed run");
            string page=run.GetProperty("progress").GetProperty("display").GetProperty("page").GetString()!;
            Check(File.Exists(page) && File.ReadAllText(page).Contains("最近更新"),"confirmation has no readable local progress page");
            var again=await Lead("plan_execute",new {draftId=id,revision=1});
            string key=run.GetProperty("member").GetString()!;
            Check(key==again.GetProperty("member").GetString(),"duplicate reverse approval");
            while (!File.Exists(calls) || new FileInfo(calls).Length==0) await Task.Delay(100,ct);
            string ticket=File.ReadLines(calls).Single().Split(' ')[3].TrimEnd('.');
            while (scopeCatalog.Status(id).Deliveries.Single().ReportedEffort!="high") await Task.Delay(50,ct);
            Check(scopeCatalog.Status(id).ReasoningEffort=="high" && File.ReadAllText(Path.Combine(root,"thread-effort"))=="high","requested effort was not sent to the native turn or verified");
            await Call(lead,"work_start",new {ticket},true,ct);
            var joined=await Call(worker,"work_start",new {ticket},ct:ct);
            string member=joined.GetProperty("member").GetString()!;
            await Call(worker,"project_send",new {member,key="avoid-source",to="lead",taskId="proof",text="export function demo() { return 42; }"},true,ct);
            await Call(worker,"project_send",new {member,key="avoid-big",to="lead",taskId="proof",text=new string('x',4097)},true,ct);
            var claimed=await Call(worker,"work_next",new {member,waitSeconds=0},ct:ct);
            Check(claimed.GetProperty("assignment").GetProperty("work").GetProperty("task").GetProperty("id").GetString()=="proof","wrong task");
            await Call(worker,"work_finish",new {member,taskId="proof",result="codex-only-result"},ct:ct);
            var reverse=new DispatchCatalog(root,origin:"antigravity");
            var snapshot=reverse.Status(id);
            Check(desktopLinks.IsEmpty && snapshot.CodexProjectUrl==CodexDispatch.WorkspaceLink(folder).AbsoluteUri &&
                snapshot.Deliveries.Single().CodexChatUrl=="codex://threads/"+chat && snapshot.Deliveries.Single().Desktop is null,
                "dispatch to a known thread navigated the desktop or lost its optional project and chat links");
            var info=new ChatDelivery("builder",chat,"started",1,"已进入原生队列。",Host:"codex");
            Check(reverse.DescribeProgress(snapshot with {Deliveries=[info]}).Stage!="blocked" &&
                reverse.DescribeProgress(snapshot with {Deliveries=[info with {TurnInterrupted=true}]}).Stage=="blocked","queue information mislabeled as a turn failure");
            string origin=Guid.NewGuid().ToString();
            var call=JsonSerializer.SerializeToElement(new {name="call_mcp_tool",args=new {ServerName="\"harness_bridge\"",ToolName="\"plan_execute\"",
                Arguments=JsonSerializer.Serialize(new {draftId=id,revision=1})}});
            Check(reverse.ObserveExecution(call,origin) && !reverse.ObserveExecution(call,Guid.NewGuid().ToString()),"coordinator rebound to another conversation");
            var scopedCall=JsonSerializer.SerializeToElement(new {name="call_mcp_tool",args=new {ServerName="bifrost_perf_candidate",ToolName="plan_execute",Arguments=new {draftId=id,revision=1}}});
            string? previousName=Environment.GetEnvironmentVariable("HARNESSBRIDGE_MCP_SERVER");
            try
            {
                Environment.SetEnvironmentVariable("HARNESSBRIDGE_MCP_SERVER","bifrost_perf_candidate");
                Check(!reverse.ObserveExecution(call,origin) && reverse.ObserveExecution(scopedCall,origin),"coordinator hook accepted a different MCP namespace or missed its own");
            }
            finally { Environment.SetEnvironmentVariable("HARNESSBRIDGE_MCP_SERVER",previousName); }
            var agyReports=new DispatchCatalog(root);
            Check(reverse.Status(id).Display!.AntigravityWorkspace!.Contains("尚无"),"assumed an AGY workspace from the plan");
            agyReports.ObserveChat(origin,[],null);
            Check(reverse.Status(id).Display!.AntigravityWorkspace!.Contains("未挂载"),"explicitly empty host workspace lost");
            agyReports.ObserveChat(origin,[root],null);
            Check(reverse.Status(id).Display!.AntigravityWorkspace!.Contains("覆盖本工程"),"parent workspace not recognized");
            Check(reverse.ClaimReturn() is null,"active coordinator received a redundant wake");
            reverse.IdleCoordinator(origin,true);
            Check(reverse.ClaimReturn([origin]) is null,"overlapping return to the same occupied chat");
            var notice=reverse.ClaimReturn();
            Check(notice?.Chat==origin && notice.Draft==id && reverse.ClaimReturn() is null,"missing or duplicate return for idle original conversation");
            var verification=await Lead("work_next",new {member=key,waitSeconds=0});
            Check(verification.GetProperty("assignment").GetProperty("inputs")[0].GetProperty("result").GetString()=="codex-only-result","missing return");
            await Lead("work_finish",new {member=key,taskId="verify",result="agy-received"});
            var state=await Lead("plan_status",new {draftId=id});
            reverse.SavePage(reverse.Status(id));
            Check(state.GetProperty("display").GetProperty("stage").GetString()=="complete" && File.ReadAllText(page).Contains("原作者已交付"),"completed work left a stale running page");
            var owners=state.GetProperty("originalHandoff").GetProperty("tasks").EnumerateArray().ToDictionary(t=>t.GetProperty("taskId").GetString()!);
            var taskTimes=state.GetProperty("tasks").EnumerateArray().ToDictionary(t=>t.GetProperty("task").GetProperty("id").GetString()!);
            var released=taskTimes["verify"].GetProperty("timing").GetProperty("ready");
            Check(released.GetProperty("event").GetInt64()==owners["proof"].GetProperty("completionEvent").GetInt64() &&
                released.GetProperty("time").ValueKind==JsonValueKind.String,"downstream release did not share the actual upstream commit");
            Check(state.GetProperty("state").GetString()=="complete" && owners["proof"].GetProperty("submittedFrom").GetString()=="codex" &&
                owners["verify"].GetProperty("submittedFrom").GetString()=="antigravity" && File.ReadLines(calls).Count()==1,"unverified completion");
            Check(reverse.Choices(folder,"builder",[]).Target.Dedicated,"archived binding reused");
            Check(reverse.Choices(folder,"other",[new(chat,DateTimeOffset.UtcNow),new(Guid.NewGuid().ToString(),DateTimeOffset.UtcNow)]).Target.Dedicated,
                "ambiguous engineering chat guessed");

            var finished=reverse.Status(id);
            var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(finished.RunProject)));
            File.WriteAllText(Path.Combine(root,"desktop-owns-chat"),"");
            File.WriteAllText(Path.Combine(root,"thread-effort"),"medium");
            string ownerQueue=Path.Combine(root,"owner-queue");
            // Simulate an old worker that committed new work after the original run had already closed.
            board.Assign("lead",new("T8","lead","scene fix","verified",["verify"]));
            Check(reverse.Status(id,readOnly:true).State=="running","read-only status concealed an appended task");
            new DispatchCatalog(root,origin:"antigravity").Reconcile();
            Check(reverse.ReadDraft(id).State=="running" && reverse.PagesToUpdate().Contains(id),"restart did not reopen the original run and page");
            var extra=new WorkItem("T9","builder","window fix","verified"); // No prerequisite completion to wake the worker.
            await Lead("work_assign",new {member=key,task=extra});
            await Lead("work_assign",new {member=key,task=extra});
            await Lead("work_assign",new {member=key,task=new WorkItem("T10","builder","integrate","verified",["T8","T9"])});
            await Lead("project_send",new {member=key,key="fix-context",to="builder",taskId="T8",text="Review the scene receipt."});
            var opened=reverse.Status(id);
            reverse.SavePage(opened);
            reverse.SavePage(finished);
            string currentPage=File.ReadAllText(page);
            Check(opened.Deliveries.Single().ConversationId==chat && currentPage.Contains(">T9<") && !currentPage.Contains("原作者已交付全部任务"),
                "stale final page overwrote reopened work or original chat changed");
            await Lead("work_next",new {member=key,waitSeconds=0});
            while (reverse.Status(id).Deliveries.Single().State!="settings_blocked") await Task.Delay(100,ct);
            Check(!File.Exists(ownerQueue) && reverse.Status(id).Deliveries.Single().ReportedEffort=="medium","queued input at a different effort");
            File.WriteAllText(Path.Combine(root,"thread-effort"),"high");
            await Lead("plan_retry",new {draftId=id,agent="builder"});
            while (reverse.Status(id).Continuations!.All(r=>r.State!="sent")) await Task.Delay(100,ct);
            using var queued=JsonDocument.Parse(File.ReadAllLines(ownerQueue).Single());
            Check(queued.RootElement.GetProperty("chat").GetString()==chat && queued.RootElement.GetProperty("message").GetString()!.StartsWith("Harness Bridge resume "+ticket+"."),
                "append did not wake the original chat and ticket");
            var restarted=new DispatchCatalog(root,origin:"antigravity");
            int acceptedAttempts=restarted.Status(id).Continuations!.Single(r=>r.State=="sent").Attempts;
            var wake=new WakeJob(ticket,id,"builder",chat,true,opened.Tasks!.Single(t=>t.Task.Id=="T9").Timing!.Ready!.Event);
            Check(!restarted.ReserveOwnerNotice(wake with {Signal=99}) && CodexDispatch.MessageId(wake)==CodexDispatch.MessageId(wake with {}) &&
                CodexDispatch.MessageId(wake)!=CodexDispatch.MessageId(wake with {Signal=99}),"queue reservation or event ID unstable across restart");
            using (var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+Path.Combine(root,DispatchCatalog.FileName("antigravity"))))
            {
                db.Open();
                using var expire=db.CreateCommand();
                expire.CommandText="UPDATE continuations SET due=0 WHERE state='sent'";
                expire.ExecuteNonQuery();
            }
            for (int repeat=0;repeat<3;repeat++) restarted.Resume(id,"builder");
            Check(restarted.Claim() is null && restarted.Status(id).Continuations!.Single(r=>r.State=="sent").Attempts==acceptedAttempts &&
                File.ReadAllLines(ownerQueue).Length==1,
                "poll, restart or explicit resume enqueued an acknowledged notification again");
            await Call(worker,"work_start",new {ticket},ct:ct);
            async Task ClaimFix(string expected)
            {
                var pick=await Call(worker,"work_next",new {member,waitSeconds=0},ct:ct);
                Check(pick.GetProperty("assignment").GetProperty("work").GetProperty("task").GetProperty("id").GetString()==expected,
                    "wrong appended task or unmet dependencies");
            }
            await ClaimFix("T9");
            await Lead("project_send",new {member=key,key="later-handoff",to="builder",taskId="T8",text="Additional owner paths are ready."});
            Check(board.ReadyToResume("builder",codexQueue:true) is null && desktopLinks.IsEmpty,"processing an assignment triggered a redundant chat message or desktop navigation");
            await Call(worker,"work_finish",new {member,taskId="T9",result="builder fix"},ct:ct);
            await Lead("work_finish",new {member=key,taskId="T8",result="lead fix"});
            await ClaimFix("T10");
            await Call(worker,"work_finish",new {member,taskId="T10",result="regression passed"},ct:ct);
            var closedAgain=reverse.Status(id);
            reverse.SavePage(closedAgain);
            var t10=closedAgain.Tasks!.Single(t=>t.Task.Id=="T10");
            long finalEvent=t10.Timing!.Completed!.Event;
            string finalPage=System.Net.WebUtility.HtmlDecode(File.ReadAllText(page));
            Check(closedAgain.State=="complete" && closedAgain.OriginalHandoff!.Tasks.SequenceEqual(finished.OriginalHandoff!.Tasks) &&
                finalPage.Contains("事件 "+finalEvent+" · codex") && finalPage.Contains("每 15 秒检查追加任务") &&
                File.ReadLines(calls).Count()==1 && File.ReadLines(ownerQueue).Count()==1,"appended work lost or duplicated a receipt, a turn, or final page refresh");
            reverse.IdleCoordinator(origin,false); // The original host can omit its Stop hook.
            using (var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+Path.Combine(root,DispatchCatalog.FileName("antigravity"))))
            {
                db.Open();
                using var expire=db.CreateCommand();
                expire.CommandText="UPDATE final_return_due SET due=0";
                expire.ExecuteNonQuery();
            }
            using (var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(finished.RunProject),"project.sqlite")))
            {
                db.Open();
                using var expire=db.CreateCommand();
                expire.CommandText="UPDATE worker_contact SET seen=0";
                expire.ExecuteNonQuery();
            }
            Check(reverse.ClaimReturn() is {Chat:var recipient,Signal:var finalSignal} && recipient==origin &&
                finalSignal==finalEvent && reverse.ClaimReturn() is null,"unread final delivery without a Stop hook was lost or sent twice");
            await Lead("work_assign",new {member=key,task=new WorkItem("next-round","lead","new round","checked")});
            Check(reverse.ReadDraft(id).State=="running","normal work_assign left a completed catalog closed");
            await Lead("work_next",new {member=key,waitSeconds=0});
            await Lead("work_finish",new {member=key,taskId="next-round",result="checked"});
            Check(reverse.Status(id).State=="complete","second reopening failed");
            Console.WriteLine("PASS appended tasks: upgrade recovery, read-only status, original ticket wake, independent claims, owner receipts, stale-page rejection and final return.");
            var legacyTasks=new[]{new WorkItem("T1","antigravity","spec","frozen"),new WorkItem("T2","codex","implement","verified",["T1"])};
            const string old="legacy-optics";
            var owner=await Lead("project_join",new {project=old,agent="antigravity"});
            string legacyMember=owner.GetProperty("member").GetString()!;
            await Call(lead,"project_plan",new {member=legacyMember,plan="optics",context=folder,tasks=legacyTasks},true,ct);
            var legacyBoard=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(old)));
            legacyBoard.Publish("antigravity","optics",folder,legacyTasks);
            await Lead("work_next",new {member=legacyMember,waitSeconds=0});
            await Lead("work_finish",new {member=legacyMember,taskId="T1",result="existing delivery"});
            var adopted=await Lead("plan_execute",new {project=old,workspace=folder});
            var againPublished=await Lead("project_plan",new {member=legacyMember,plan="optics",context=folder,tasks=legacyTasks,workspace=folder});
            var status=adopted.GetProperty("progress");
            Check(status.GetProperty("runProject").GetString()==old && againPublished.GetProperty("dispatch").GetProperty("draftId").GetString()==status.GetProperty("draftId").GetString(),"legacy board duplicated");
            Check(status.GetProperty("tasks")[0].GetProperty("result").GetString()=="existing delivery" && status.GetProperty("tasks")[1].GetProperty("state").GetString()=="queued","legacy task state lost");
            string empty=Directory.CreateDirectory(Path.Combine(root,"新的工程")).FullName;
            var fresh=await Lead("plan_draft",new {project="fresh",workspace=empty,plan="fresh",context=empty,tasks});
            string freshId=fresh.GetProperty("draftId").GetString()!;
            await Lead("plan_execute",new {draftId=freshId,revision=1});
            ChatDelivery delivery;
            do { await Task.Delay(60,ct); delivery=reverse.Status(freshId).Deliveries.Single(); } while (delivery.Desktop?.Issue is null || delivery.State!="sent");
            var links=desktopLinks.ToArray();
            Check(links.SequenceEqual([CodexDispatch.WorkspaceLink(empty)]) &&
                delivery.ConversationId==dedicated && delivery.Desktop is {WorkspaceRequested:false,ChatRequested:false} &&
                delivery.Desktop.Issue.Contains("1155"),"expected one first-project registration, a surfaced error and independent native delivery");
            Console.WriteLine("PASS original Codex queue deduplication across restart, pending receipt and repeated resume, silent existing chat, scoped workspace reports, idle AGY callback, new project registration and desktop error visibility.");
            return 0;
        }
        finally
        {
            serviceStop.Cancel();
            try { await service; } catch (OperationCanceledException) { }
        }
    }
}
