using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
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
        bool benchmark=fixture.TryGetProperty("benchmark",out var mode) && mode.GetBoolean();
        if (benchmark)
        {
            string instance=Environment.ProcessId+"-"+Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(data,"init-"+instance),"");
            AppDomain.CurrentDomain.ProcessExit+=(_,_)=>File.WriteAllText(Path.Combine(data,"exit-"+instance),"");
        }
        string? createdFolder=null;
        string effortFile=Path.Combine(data,"thread-effort");
        string modelFile=Path.Combine(data,"thread-model");
        string Effort()=>File.Exists(effortFile)?File.ReadAllText(effortFile):"medium";
        string Model()=>File.Exists(modelFile)?File.ReadAllText(modelFile):"fixture-model";
        object Thread(string id,string cwd,string origin="Codex Desktop") => new {id,cwd,originator=origin,updatedAt=10,name="fixture",model=Model(),reasoningEffort=Effort()};
        void Write(object message) { Console.WriteLine(JsonSerializer.Serialize(message));Console.Out.Flush(); }
        while (Console.ReadLine() is { } line)
        {
            using var doc=JsonDocument.Parse(line);var rpc=doc.RootElement;
            if (!rpc.TryGetProperty("id",out var id)) continue;
            rpc.TryGetProperty("params",out var p);string? method=rpc.GetProperty("method").GetString();
            if (method=="model/list" && File.Exists(Path.Combine(data,"pause-models")))
            {
                File.WriteAllText(Path.Combine(data,"reading-models"),"");
                if (!SpinWait.SpinUntil(()=>!File.Exists(Path.Combine(data,"pause-models")),TimeSpan.FromSeconds(12))) return 2;
            }
            string pageMode=Path.Combine(data,"page-mode");
            if (method is "thread/list" or "model/list" && File.Exists(pageMode))
            {
                bool first=p.GetProperty("cursor").ValueKind==JsonValueKind.Null;
                object[] rows=method=="thread/list"
                    ? [new {id=chat,cwd=folder,originator="Codex Desktop",updatedAt=first?1:2,name=first?"old":"new"}]
                    : [new {model="test",displayName=first?"first":"duplicate"},new {id=first?"one":"two"}];
                string? nextCursor=first || File.ReadAllText(pageMode)=="repeat" ? "opaque" : null;
                Write(new {id,result=new {data=rows,nextCursor}});
                continue;
            }
            if (method=="initialize" && File.Exists(Path.Combine(data,"reject-spare")))
            {
                File.Delete(Path.Combine(data,"reject-spare"));
                Write(new {id,error=new {code=-32000,message="fixture rejected speculative handshake"}});
                continue;
            }
            if (method=="thread/list" && File.Exists(Path.Combine(data,"disconnect-list")))
            {
                File.Delete(Path.Combine(data,"disconnect-list"));
                return 0;
            }
            if (method=="thread/resume" && File.Exists(Path.Combine(data,"desktop-owns-chat")))
            {
                Write(new {id,error=new {code=-32000,message="thread already has an active writer"}});
                continue;
            }
            if (benchmark && method=="thread/start") dedicated=Guid.NewGuid().ToString();
            string turnId=benchmark && method=="turn/start"?Guid.NewGuid().ToString("N"):"turn1";
            object response=method switch
            {
                "initialize" => new {},
                "fixture/identity" => new {cwd=Environment.CurrentDirectory,pid=Environment.ProcessId},
                "thread/list" when File.Exists(Path.Combine(data,"hide-chat")) => new {data=Array.Empty<object>(),nextCursor=(string?)null},
                "thread/list" => new {data=new[]{Thread(chat,folder),Thread(Guid.NewGuid().ToString(),folder+"-other"),
                    Thread(Guid.NewGuid().ToString(),folder,"unrelated-client")},nextCursor=(string?)null},
                "thread/turns/list" => new {data=new[]{new {status="completed"}}},
                "thread/resume" when p.GetProperty("threadId").GetString()==chat => new {thread=Thread(chat,folder),model="fixture-model",reasoningEffort=Effort()},
                "thread/read" when p.GetProperty("threadId").GetString()==chat => new {thread=Thread(chat,folder)},
                "model/list" => new {data=new[]{"fixture-model","fixture-selected"}.Select(model=>new {id=model,model,supportedReasoningEfforts=new[]{new {reasoningEffort="medium"},new {reasoningEffort="high"}}})},
                "thread/start" => new {thread=Thread(dedicated,createdFolder=p.GetProperty("cwd").GetString()!,"harness_bridge")},
                "thread/name/set" when createdFolder is not null && p.GetProperty("threadId").GetString()==dedicated => new {},
                "turn/start" when p.GetProperty("threadId").GetString()==chat || (createdFolder is not null && p.GetProperty("threadId").GetString()==dedicated) => new {turn=new {id=turnId}},
                _ => throw new InvalidOperationException("Unexpected RPC: "+method)
            };
            if (method=="turn/start")
            {
                if (p.TryGetProperty("effort",out var selected)) File.WriteAllText(effortFile,selected.GetString()!);
                if (p.TryGetProperty("model",out var selectedModel)) File.WriteAllText(modelFile,selectedModel.GetString()!);
                string prompt=p.GetProperty("input")[0].GetProperty("text").GetString()!;
                if (prompt=="fixture-observed-action")
                {
                    void Request(object key,string name,bool elicitation)
                    {
                        Write(new {id=key,method=name,@params=new {}});
                        using var reply=JsonDocument.Parse(Console.ReadLine()??throw new EndOfStreamException());
                        var root=reply.RootElement;
                        Check(root.GetProperty("id").GetRawText()==JsonSerializer.Serialize(key),"server request id changed");
                        if (elicitation)
                            Check(root.GetProperty("result").GetProperty("action").GetString()=="decline","consent was not declined");
                        else Check(root.GetProperty("error").GetProperty("code").GetInt32()==-32601 &&
                            root.GetProperty("error").GetProperty("message").GetString()!.Contains(name),"unknown interactive request was answered");
                    }
                    Request("fixture-before","mcpServer/elicitation/request",true);
                    void Notify(string method,string threadId,object item)=>Write(new {method,@params=new {threadId,turnId,item}});
                    Notify("item/started",chat,new {type="commandExecution",command="private fixture output"});
                    Notify("item/completed",Guid.NewGuid().ToString(),new {type="commandExecution",exitCode=42});
                    Write(new {id,result=response});
                    Request(903,"item/commandExecution/requestApproval",false);
                    Request("fixture-after","mcpServer/elicitation/request",true);
                    Notify("item/completed",chat,new {type="commandExecution",exitCode=1});
                    Write(new {method="turn/completed",@params=new {threadId=chat,turn=new {id=turnId,status="completed"}}});
                    continue;
                }
                if (prompt=="fixture-burst")
                {
                    for (int code=0;code<35;code++)
                        Write(new {method="item/completed",@params=new {threadId=chat,turnId,item=new {type="commandExecution",exitCode=code}}});
                    Write(new {method="turn/completed",@params=new {threadId=chat,turn=new {id=turnId,status="completed"}}});
                    Write(new {id,result=response});
                    continue;
                }
                File.AppendAllText(Path.Combine(data,"turns"),prompt+Environment.NewLine);
                if (benchmark)
                {
                    string thread=p.GetProperty("threadId").GetString()!;
                    string mark=Regex.Match(prompt,@"HBMARK-[a-f0-9]{32}").Value;
                    string ticket=Regex.Match(prompt,@"Harness Bridge (?:dispatch|resume) ([a-f0-9]{32})").Groups[1].Value;
                    var receipt=new {thread,turnId,mark,ticket,tick=Stopwatch.GetTimestamp(),frequency=Stopwatch.Frequency};
                    File.AppendAllText(Path.Combine(data,"native.jsonl"),JsonSerializer.Serialize(receipt)+"\n");
                    Write(new {id,result=response});
                    var item=new {type="agentMessage",id="reply",text="ACK "+mark};
                    Write(new {method="item/completed",@params=new {threadId=thread,turnId,item}});
                    Write(new {method="turn/completed",@params=new {threadId=thread,turn=new {id=turnId,status="completed",items=new[]{item}}}});
                    continue;
                }
            }
            Write(new {id,result=response});
            if (method=="turn/start") Write(new {method="turn/completed",@params=new {threadId=p.GetProperty("threadId").GetString(),turn=new {id="turn1",status="completed"}}});
        }
        return 0;
    }

    private static async Task CheckStandbyAsync(string root,string folder,string chat,CancellationToken ct)
    {
        using var standby=new CodexClientStandby();
        string reject=Path.Combine(root,"reject-spare");
        File.WriteAllText(reject,"");
        standby.Prime(folder);
        while (File.Exists(reject)) await Task.Delay(10,ct);
        string other=Directory.CreateDirectory(Path.Combine(root,"other-workspace")).FullName;
        var rentals=await Task.WhenAll(standby.RentAsync(folder,ct),standby.RentAsync(other,ct));
        using var first=rentals[0];
        using var second=rentals[1];
        var identities=await Task.WhenAll(first.RequestAsync("fixture/identity",new {},ct),second.RequestAsync("fixture/identity",new {},ct));
        Check(CodexAppServer.SameFolder(identities[0].GetProperty("cwd").GetString(),folder) &&
            CodexAppServer.SameFolder(identities[1].GetProperty("cwd").GetString(),other) &&
            identities[0].GetProperty("pid").GetInt32()!=identities[1].GetProperty("pid").GetInt32(),
            "failed spare blocked a dispatch or concurrent workspaces shared a writer");
        var turn=await first.RequestAsync("turn/start",new {threadId=chat,input=new[]{new {type="text",text="fixture-observed-action"}}},ct);
        var actions=new List<string>();
        await first.WaitTurnAsync(chat,turn.GetProperty("turn").GetProperty("id").GetString()!,ct,actions.Add);
        Check(actions.SequenceEqual(["开始执行命令","命令结束，退出码 1"]),"early action dropped, wrong chat attributed or raw command leaked");

        var burst=await first.RequestAsync("turn/start",new {threadId=chat,input=new[]{new {type="text",text="fixture-burst"}}},ct);
        actions.Clear();
        await first.WaitTurnAsync(chat,burst.GetProperty("turn").GetProperty("id").GetString()!,ct,actions.Add);
        Check(actions.SequenceEqual(Enumerable.Range(3,32).Select(i=>"命令结束，退出码 "+i)),
            "early completion lost the turn or bypassed the 32-entry action limit");
        string mode=Path.Combine(root,"page-mode");
        File.WriteAllText(mode,"two-pages");
        try
        {
            var models=await first.ModelsAsync(null,false,ct);
            Check(models.Select(m=>m.Name).SequenceEqual(["first","one","two"]),"model listing did not keep the first definition");
            Check((await first.WorkspaceAsync(folder,ct)).Single().Title=="new","thread listing did not keep the last observation");
            File.WriteAllText(mode,"repeat");
            try { await first.ModelsAsync(null,false,ct); throw new Exception("model cursor cycle accepted"); }
            catch(IOException e) when (e.Message.Contains("重复游标")) { }
            try { await first.WorkspaceAsync(folder,ct); throw new Exception("thread cursor cycle accepted"); }
            catch(IOException e) when (e.Message.Contains("重复游标")) { }
        }
        finally { File.Delete(mode); }

        async Task<Process> Child(CodexAppServer client) =>
            Process.GetProcessById((await client.RequestAsync("fixture/identity",new {},ct)).GetProperty("pid").GetInt32());
        using var discovery=new CodexClientStandby();
        var idle=await discovery.RentAsync(null,ct);
        using var idleChild=await Child(idle);
        discovery.ReturnDiscovery(idle);
        var redundant=await CodexAppServer.OpenAsync(ct);
        using var redundantChild=await Child(redundant);
        discovery.ReturnDiscovery(redundant);
        Check(redundantChild.WaitForExit(3000),"second discovery connection leaked");
        try { await discovery.RentAsync(null,new CancellationToken(true)); throw new Exception("cancelled rent succeeded"); }
        catch(OperationCanceledException) { }
        var reused=await discovery.RentAsync(null,ct);
        Check(ReferenceEquals(reused,idle) && reused.IsAlive,"cancelled rent consumed a healthy discovery connection");
        discovery.ReturnDiscovery(reused);
        discovery.Dispose();
        Check(idleChild.WaitForExit(3000),"idle transport survived cache shutdown");
        try { await discovery.RentAsync(null,ct); throw new Exception("rent after shutdown succeeded"); }
        catch(ObjectDisposedException) { }
    }

    private static void CheckCoordinatorLookup(string folder)
    {
        string root=Path.Combine(folder,"catalog");
        var catalog=new DispatchCatalog(root,origin:"antigravity");
        using var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder {
            DataSource=Path.Combine(root,DispatchCatalog.FileName("antigravity"))
        }.ToString());
        db.Open();
        string Add(string project,string state,bool published,string host="antigravity")
        {
            string id="a"+Guid.NewGuid().ToString("N")[1..];
            var spec=new DraftContent(project,"lead","同名计划","context",[],[],folder,
                CoordinatorHost:host,PublishedBoard:published);
            using var cmd=db.CreateCommand();
            cmd.CommandText="INSERT INTO drafts(id,revision,state,spec,created) VALUES($id,4,$state,$spec,0)";
            cmd.Parameters.AddWithValue("$id",id);
            cmd.Parameters.AddWithValue("$state",state);
            cmd.Parameters.AddWithValue("$spec",JsonSerializer.Serialize(spec));
            cmd.ExecuteNonQuery();
            return id;
        }
        bool Observe(string tool,object args,string chat="first") => catalog.ObserveExecution(
            JsonSerializer.SerializeToElement(new {name="call_mcp_tool",args=new {
                ServerName="harness_bridge",ToolName=tool,Arguments=args}}),chat);

        var other=Add("other","running",true);
        var closed=Add("final","complete",true);
        var direct=Add("internal","running",false);
        foreach (string id in new[]{Add("pending","approved",true),Add("pi","running",true,"pi"),
            direct.ToUpperInvariant(),direct+" ",Guid.NewGuid().ToString("N"),"unrelated"})
            Check(!Observe("plan_execute",new {draftId=id,revision=4}),"accepted wrong draft id, host or state");
        Check(!Observe("plan_execute",new {draftId=direct,revision=3}) &&
            !Observe("plan_execute",new {draftId=direct}) &&
            !Observe("plan_execute",new {project="HB-"+direct,workspace=folder}) &&
            !Observe("project_join",new {project="internal",agent="lead"}) &&
            !Observe("project_join",new {project="HB-"+direct,agent="peer"}),"accepted another draft or coordinator");
        Check(Observe("project_join",new {project="HB-"+direct,agent="lead"}) &&
            Observe("plan_execute",new {draftId=direct,revision=4}) &&
            !Observe("plan_execute",new {draftId=direct,revision=4},"second"),"direct project lost its first chat");

        string member=ProjectCoordinator.ProjectScope("final")+".secret";
        Check(!Observe("project_plan",new {member,plan="different"}) &&
            !Observe("plan_execute",new {project="final",workspace=Path.GetDirectoryName(folder)}) &&
            Observe("project_plan",new {member,plan="同名计划"},"second") &&
            Observe("plan_execute",new {project="final",workspace=folder},"second") &&
            Observe("plan_execute",new {project="other",workspace=folder}),"published project identity mismatch");
        using var query=db.CreateCommand();
        query.CommandText="""
            SELECT 1 FROM final_return_due f JOIN coordinator_returns c ON c.draft=f.draft
            WHERE f.draft=$p0 AND c.chat='second' AND (SELECT chat FROM coordinator_returns WHERE draft=$p1)='first'
            """;
        query.Parameters.AddWithValue("$p0",closed);
        query.Parameters.AddWithValue("$p1",other);
        Check(query.ExecuteScalar() is 1L,"wrong final return recipient");

        foreach (string name in new[]{"HB-"+direct,"other","final"})
        {
            var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(name)));
            board.Join("sender","codex",new(12341,"peer","local"));
            board.Publish("lead","plan","context",[new("work","sender","complete","ok")]);
            board.Next("sender",null);
            board.Finish("sender","work","ok");
        }
        query.CommandText="UPDATE final_return_due SET due=0";
        query.ExecuteNonQuery();
        catalog.IdleCoordinator("first",true);
        var race=Enumerable.Range(0,6).AsParallel().Select(_=>catalog.ClaimReturn(["first"])).OfType<CoordinatorNotice>().ToList();
        Check(race is [{Chat:"second",Signal:>0}] && race[0].Draft==closed,"final return lost or claimed twice");
        catalog.RecordReturn(race[0],"queued");
        Check(catalog.ClaimReturn(["first"]) is null,"retry ignored cooldown");
        query.CommandText="UPDATE coordinator_returns SET due=0 WHERE draft=$p0";
        query.ExecuteNonQuery();
        Check(catalog.ClaimReturn(["first"])==race[0],"retry changed chat, draft or signal");
        var a=catalog.ClaimReturn();
        Check(a?.Chat=="first" && catalog.ClaimReturn(["first"]) is null,"overlap on same-chat return");
        var b=catalog.ClaimReturn();
        Check(b?.Chat=="first" && new[]{a?.Draft,b.Draft}.ToHashSet().SetEquals([direct,other])
            && catalog.ClaimReturn() is null,"one chat lost a project or received an extra return");
        query.CommandText="SELECT COUNT(*) FROM final_return_due";
        Check(query.ExecuteScalar() is 0L,"claimed return left a final notice pending");
    }

    private static async Task CheckPublishedTranscript(string root,string folder)
    {
        const string project="published-optics",plan="optics";
        string scope=ProjectCoordinator.ProjectScope(project), chat=Guid.NewGuid().ToString();
        var board=new ProjectStore(Path.Combine(root,"projects",scope));
        board.Join("owner","antigravity",new(12341,"offline","local"),project);
        board.Detach("offline");
        WorkItem[] tasks=[new("work","codex","implement","verified")];
        board.Publish("owner",plan,folder,tasks);
        string logs=Directory.CreateDirectory(Path.Combine(root,".gemini","antigravity","brain",chat,".system_generated","logs")).FullName;
        string Row(string source,string server,string result)
        {
            var args=new {member=scope+".original",plan,context=folder,tasks=new[]{tasks[0] with {Acceptance=result}}};
            var tool=new {ServerName=server,ToolName="project_plan",Arguments=JsonSerializer.Serialize(args,JsonSerializerOptions.Web)};
            return JsonSerializer.Serialize(new {source,tool_calls=new[]{new {name="call_mcp_tool",args=tool}}});
        }
        string matched=Row("MODEL","harness_bridge","verified");
        File.WriteAllLines(Path.Combine(logs,"transcript.jsonl"),[matched]);
        string full=Path.Combine(logs,"transcript_full.jsonl");
        File.WriteAllLines(full,[Row("USER","harness_bridge","verified"),Row("MODEL","other","verified"),Row("MODEL","harness_bridge","changed")]);
        Task<PlanProgress> Restore()=>AntigravityWorkspaceHook.RestorePublishedAsync(project,folder,chat,root,root);
        try { await Restore(); throw new Exception("accepted a user, foreign server, altered task or abbreviated transcript"); }
        catch (InvalidOperationException error) when (error.Message.Contains("冻结分工")) { }
        File.AppendAllLines(full,[matched]);
        var progress=await Restore();
        Check(progress.RunProject==project && progress.Tasks?.Single().Task.Acceptance=="verified" &&
            AntigravityWorkspaceHook.Recover(chat,root,root)==1 &&
            new DispatchCatalog(root,true,"antigravity").Status(progress.DraftId,true).CoordinatorConversationId==chat,
            "published project lost the original plan or coordinator");
        Console.WriteLine("PASS published transcript recovery, frozen tasks, tool identity and original chat.");
    }

    private static async Task CheckQueueProcess(string root,string folder,CancellationToken ct)
    {
        Task<string> Queue(string mode,CancellationToken token) =>
            CodexAppServer.QueueOnOwnerAsync("queue-diagnostics",folder,mode,token);
        Check((await Queue("split",ct)).Contains("CLI 未确认唤起"),"stderr warning was lost");
        Check(!(await Queue("ok",ct)).Contains("CLI 未确认唤起"),"resume warning was fabricated");
        try { await Queue("fail",ct);throw new InvalidOperationException("queue failed without an exit code"); }
        catch (IOException e) when (e.Message.Contains("17")) { }
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var holding=Queue("hold",cancel.Token);
        string pid=Path.Combine(root,"holding.pid");
        while (!File.Exists(pid) && !holding.IsCompleted) await Task.Delay(10,ct);
        using var child=Process.GetProcessById(int.Parse(File.ReadAllText(pid)));
        cancel.Cancel();
        try { await holding;throw new InvalidOperationException("queue ignored cancellation"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        await child.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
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
        await CheckQueueProcess(root,folder,ct);
        CheckCoordinatorLookup(folder);
        await CheckPublishedTranscript(Path.Combine(root,"published"),folder);
        await CheckStandbyAsync(root,folder,chat,ct);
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
            File.WriteAllText(Path.Combine(root,"hide-chat"),"");
            var hidden=await Lead("plan_targets",new {workspace=folder});
            Check(hidden.GetProperty("candidates").GetArrayLength()==0,"discovery reused a stale catalog after the chat disappeared");
            File.Delete(Path.Combine(root,"hide-chat"));
            File.WriteAllText(Path.Combine(root,"disconnect-list"),"");
            var reconnected=await Lead("plan_targets",new {workspace=folder});
            Check(reconnected.GetProperty("target").GetProperty("conversationId").GetString()==chat,"discovery lost the workspace after disconnection");
            var tasks=new[]{new WorkItem("proof","builder","return token","matches"),new WorkItem("verify","lead","verify","checked",["proof"])};
            var wrong=new[]{new ChatTarget("builder",Guid.NewGuid().ToString(),Host:"codex")};
            await Call(lead,"plan_draft",new {project="test",workspace=folder,plan="reverse",context="sample",tasks,targets=wrong},true,ct);
            new ProjectPanel(root).Save(folder,new("fixture-selected","high"));
            var draft=await Lead("plan_draft",new {project="test",workspace=folder,plan="reverse",context="sample",tasks,workspaceAccess="workspace-write"});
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
            Check(scopeCatalog.Status(id).Deliveries.Single().ReportedModel=="fixture-selected" &&
                File.ReadAllText(Path.Combine(root,"thread-model"))=="fixture-selected","panel model did not reach turn/start and its native receipt");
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
            agyReports.ObserveChat(origin,[@"\\"+folder],null);
            Check(reverse.Status(id).Chat.OriginWorkspace?.Contains("无效工作目录")==true,"malformed drive UNC treated as a valid project mount");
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
            var v1=new TaskEvidence([new ArtifactFile(Path.Combine(folder,"T9-v1"),new string('a',64))]);
            await Call(worker,"work_finish",new {member,taskId="T9",result="builder fix",evidence=v1},ct:ct);
            await Lead("work_finish",new {member=key,taskId="T8",result="lead fix"});
            await ClaimFix("T10");
            await Call(worker,"work_block",new {member,taskId="T10",questionId="verify-access",to="lead",question="read_file requires workspace access"},ct:ct);
            await Lead("work_answer",new {member=key,questionId="verify-access",answer="已登记，等待工程权限",resolved=false});
            Check(reverse.Status(id).Chat.Work.Single(w=>w.TaskId=="T10").State=="阻塞","an acknowledgement alone cleared the blocker");
            await Lead("work_answer",new {member=key,questionId="verify-access",answer="工程已就绪"});
            var resume=reverse.Status(id);
            var resumable=resume.Chat.Work.Single(w=>w.TaskId=="T10");
            Check(resumable.State=="待原负责人续办" && resumable.PreviousBlocker?.Contains("read_file")==true &&
                resume.Display!.Headline.Contains("续办"),"an answer turned a previously claimed task into a first claim");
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
            var firstT9=reverse.Status(id).OriginalHandoff!.AdditionalSubmissions.Single(t=>t.TaskId=="T9");
            long firstDelivery=firstT9.CompletionEvent!.Value;
            string feedback="The second fixture case fails. Save version 2 and rerun it.";
            var review=new {member=key,taskId="T9",completionEvent=firstDelivery,feedback};
            await Call(worker,"work_rework",new {member,taskId="T9",completionEvent=firstDelivery,feedback},true,ct);
            var requested=await Lead("work_rework",review);
            long request=requested.GetProperty("sequence").GetInt64();
            Check((await Lead("work_rework",review)).GetProperty("sequence").GetInt64()==request,"duplicate feedback reopened the work twice");
            var pending=reverse.Status(id);
            var waiting=pending.Chat.Work.Single(x=>x.TaskId=="T9");
            Check(pending.State=="running" && waiting.State=="待领取" && waiting.TargetChat==chat && waiting.CompletionEvent is null
                && pending.Activity!.Revisions.Single().Event==firstDelivery,"rework lost its first delivery or displayed a stale completion");
            var returned=await Call(worker,"work_next",new {member,waitSeconds=0},ct:ct);
            Check(returned.GetProperty("assignment").GetProperty("rework").GetProperty("requestEvent").GetInt64()==request,"worker received a different feedback revision");
            Check(board.RecordNativeAction("builder","lead","命令结束，退出码 1"),"native work action was not recorded for the claimed task");
            var live=await Lead("work_next",new {member=key,waitSeconds=0});
            var workerRow=live.GetProperty("chat").GetProperty("work").EnumerateArray().Single(t=>t.GetProperty("taskId").GetString()=="T9");
            Check(workerRow.GetProperty("lastAction").GetProperty("detail").GetString()=="命令结束，退出码 1" &&
                workerRow.GetProperty("lastAction").GetProperty("at").ValueKind==JsonValueKind.String,"origin missed native action and timestamp");
            await Call(worker,"work_finish",new {member,taskId="T9",result="builder fix",evidence=v1},true,ct);
            var v2=new TaskEvidence([new ArtifactFile(Path.Combine(folder,"T9-v2"),new string('b',64))]);
            await Call(worker,"work_finish",new {member,taskId="T9",result="second case passed",evidence=v2,reworkEvent=request},ct:ct);
            var repaired=reverse.Status(id);
            var versions=repaired.Activity!.Revisions;
            Check(repaired.State=="complete" && versions.Count==2 && versions[0].Evidence!.Files![0]==v1.Files![0] &&
                versions[1].Evidence!.Files![0]==v2.Files![0] && versions[0].Review?.Feedback==feedback &&
                repaired.OriginalHandoff!.AdditionalSubmissions.Single(t=>t.TaskId=="T9").SubmittedFrom=="codex" &&
                (await Lead("work_rework",review)).GetProperty("sequence").GetInt64()==request && reverse.Status(id).State=="complete",
                "lost version history, original author or idempotency after redelivery");
            reverse.SavePage(repaired);
            var historyPage=System.Net.WebUtility.HtmlDecode(File.ReadAllText(page));
            Check(historyPage.Contains("动作与交付详情") && historyPage.Contains("T9-v1") && historyPage.Contains("T9-v2") &&
                historyPage.Contains(feedback) && historyPage.Contains("second case passed"),"HTML omitted versioned delivery or test evidence");
            Console.WriteLine("PASS T9 rework on original chat: pending, author claim, live event, stale finish rejected, versioned evidence, duplicate feedback.");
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
