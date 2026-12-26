using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using static HarnessBridge.Checks.ProjectCheck;

namespace HarnessBridge.Checks;

// Run the real stdio adapter against an isolated Pi extension peer and the local App Server fixture.
// This suite is intentionally independent of the optional live Pi model check.
internal static class PiCheck
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static void Check(bool value,string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    // Opt-in UI smoke test. Never load the user's extensions, sessions or model configuration.
    internal static async Task<int> Terminal(string root)
    {
        string folder=Directory.CreateDirectory(Path.Combine(root,"issuer","项目 Pi #1")).FullName;
        string other=Directory.CreateDirectory(Path.Combine(root,"other","项目 Pi #1")).FullName;
        string agent=Directory.CreateDirectory(Path.Combine(root,"agent")).FullName;
        string chat=PiSessions.DedicatedId(root,folder,"pi");
        string marker=Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(folder,"issuer.txt"),marker);
        File.WriteAllText(Path.Combine(other,"issuer.txt"),"wrong");
        string receipt=Path.Combine(root,"terminal.json"), probe=Path.Combine(root,"observe.ts");
        File.WriteAllText(probe,$$"""
            import { readFileSync, writeFileSync, renameSync } from "node:fs";
            export default function(pi) {
                pi.on("session_start",(_,ctx)=>{
                    setTimeout(()=>process.exit(0),500);
                    const file={{JsonSerializer.Serialize(receipt)}};
                    const marker=readFileSync("issuer.txt","utf8");
                    if (marker==={{JsonSerializer.Serialize(marker)}}) writeFileSync("pi-reply.txt",marker);
                    writeFileSync(file+".tmp",JSON.stringify({cwd:ctx.cwd,processCwd:process.cwd(),
                        mode:ctx.mode,chat:ctx.sessionManager.getSessionId(),marker}));
                    renameSync(file+".tmp",file);
                    ctx.shutdown();
                });
            }
            """);
        var start=PiLauncher.Terminal(folder,chat);
        foreach (string option in new[]{"--agent-dir",agent,"--no-extensions","-e",probe,
            "--no-context-files","--no-skills","--no-prompt-templates"}) start.ArgumentList.Add(option);
        start.Environment["PI_OFFLINE"]="1";
        using var process=System.Diagnostics.Process.Start(start)??throw new IOException("Windows Terminal did not start");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!File.Exists(receipt)) await Task.Delay(100,timeout.Token);
        var actual=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(receipt));
        string? Read(string field)=>actual.GetProperty(field).GetString();
        Check(Read("mode")=="tui" && Read("chat")==chat && Read("marker")==marker &&
            CodexAppServer.SameFolder(Read("cwd"),folder) && CodexAppServer.SameFolder(Read("processCwd"),folder) &&
            File.ReadAllText(Path.Combine(folder,"pi-reply.txt"))==marker && !File.Exists(Path.Combine(other,"pi-reply.txt")),
            "Pi TUI directory, session or relative file mismatch: "+receipt);
        Console.WriteLine("PASS Windows Terminal and Pi TUI opened the issuing folder, relative read/write verified. "+receipt);
        return 0;
    }

    private static void SessionChoices(string root,string folder,string other)
    {
        string dedicated=PiSessions.DedicatedId(root,folder,"pi");
        TargetChoice Pick(string? chat=null)=>PiSessions.Target(root,folder,"pi",chat);
        Check(Pick() is {Reason:"pi_dedicated_session",Candidates.Count:0,Pi.State:"offline"} &&
            !Directory.Exists(root),"Pi discovery wrote a catalog before a session had connected");
        var store=new PiSessions(root);
        var a=new PiConnection(folder,"manual",Guid.NewGuid());
        var b=a with {Chat="Manual",Pipe=Guid.NewGuid()};
        var c=a with {Workspace=other,Pipe=Guid.NewGuid()};
        Check(store.Connect(a,"provider/a","high",false) && store.Connect(c,"provider/c","low",true),
            "could not create independent manual sessions");
        store.SaveSettings(folder,new("provider/p","off"));
        Check(Pick() is {Reason:"pi_active_session",Candidates.Count:1,Pi:{Chat:"manual",Model:"provider/a",Preferences.Model:"provider/p"}}
            && Pick(dedicated).Pi?.Chat==dedicated,"unbound or explicitly dedicated session chose the wrong lease or settings");
        Check(store.Connect(b,"provider/b","medium",true) && Pick().Pi?.Chat==dedicated &&
            Pick(b.Chat).Pi is {State:"busy",Model:"provider/b"} && Pick(a.Chat).Pi?.Model=="provider/a",
            "conflicting or case-distinct sessions were merged");
        Check(!store.Pulse(a with {Pipe=b.Pipe},false,"bad","low") &&
            PiSessions.Owns(root,a) && !PiSessions.Owns(root,a with {Pipe=b.Pipe}),"a different pipe acquired the lease");
        store.Disconnect(a);
        Check(Pick(a.Chat) is {Reason:"pi_bound_session",Pi.State:"offline"} && Pick().Pi?.Chat==b.Chat &&
            !PiSessions.Online(root,folder,a.Chat) && PiSessions.Online(root,other,a.Chat),"offline binding crossed a workspace");
        try { Pick("unknown"); throw new InvalidOperationException("accepted unknown manual chat"); }
        catch (ArgumentException) { }
        store.SaveSettings(folder,InferenceSettings.Inherit);
        Check(Pick().Pi?.Preferences==InferenceSettings.Inherit,"reset Pi preference survived");
        Console.WriteLine("PASS Pi exact leases, ambiguous and offline bindings, dedicated selection and preference reset.");
    }

    private static void SessionRetries(string root,string folder)
    {
        var db=new PiSessions(root);
        var lease=new PiConnection(folder,"busy",Guid.NewGuid());
        var notice=new PiNotice("codex","draft","project","worker","task",12);
        Check(db.Connect(lease,"provider/a","high",true) && !db.ReserveLaunch(folder,lease.Chat,true),
            "a retry replaced a live busy session");
        db.Accepted(notice,lease,"provider/a","high",folder);
        db.Retry(notice,folder,lease.Chat);
        Check(db.HasNotice(notice),"retry dropped an accepted turn that is still running");
        db.Refused(notice,"manual");
        db.Interrupted(notice,"interrupted");
        using var con=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {DataSource=Path.Combine(root,"pi-sessions.sqlite")}.ToString());
        con.Open();
        using var command=con.CreateCommand();
        void Sql(string sql) { command.CommandText=sql; command.ExecuteNonQuery(); }
        Sql("CREATE TRIGGER stop_retry BEFORE DELETE ON notices BEGIN SELECT RAISE(ABORT,'test'); END");
        try { db.Retry(notice,folder,lease.Chat); throw new InvalidOperationException("retry ignored a failed delete"); }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode==19) { }
        command.CommandText="SELECT COUNT(*) FROM refusals";
        Check((long)command.ExecuteScalar()! == 1,"a failed retry committed part of the cleanup");
        Sql("DROP TRIGGER stop_retry");
        db.Retry(notice,folder,lease.Chat);
        Check(!db.HasNotice(notice),"an interrupted receipt or refusal survived an explicit retry");
        Sql("UPDATE sessions SET seen=0");
        Check(!PiSessions.Owns(root,lease) && db.ReserveLaunch(folder,lease.Chat,false)
            && !db.ReserveLaunch(folder,lease.Chat,true),"stale worker or duplicate launch");
        db.LaunchFailed(folder,lease.Chat,"test");
        Check(!db.ReserveLaunch(folder,lease.Chat,false) && db.ReserveLaunch(folder,lease.Chat,true),"error retry policy");
        Sql("UPDATE sessions SET seen=0");
        Check(!db.ReserveLaunch(folder,lease.Chat,false) && db.ReserveLaunch(folder,lease.Chat,true)
            && !db.Pulse(lease,true,"provider/stale","off"),"expired start or stale heartbeat acquired a new lease");
        db.RememberModels(lease,[null!,new("bad",["off"]),new("valid/a",["high"]),new("valid/a",["low"]),new("other/a",["?"])]);
        Check(PiSessions.Models(root,folder) is [{Id:"valid/a",Efforts:["high"]}],"invalid or duplicate model choices");
        Console.WriteLine("PASS Pi busy/expired leases, rollback of interrupted retries, first valid model choice.");
    }

    internal static async Task<int> Run(string root,string exe)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var ct=timeout.Token;
        string folder=Directory.CreateDirectory(Path.Combine(root,"Pi 工程")).FullName;
        string other=Directory.CreateDirectory(Path.Combine(root,"other","Pi 工程")).FullName;
        SessionChoices(Path.Combine(root,"leases"),folder,other);
        SessionRetries(Path.Combine(root,"lease-retries"),folder);
        string chat=Guid.NewGuid().ToString(),dedicated=Guid.NewGuid().ToString();
        File.WriteAllText(Path.Combine(root,"fixture.json"),JsonSerializer.Serialize(new {folder,chat,dedicated}));
        Environment.SetEnvironmentVariable("HARNESSBRIDGE_CODEX_CLI",Environment.ProcessPath);
        Environment.SetEnvironmentVariable("HB_TEST_CODEX",root);
        Environment.SetEnvironmentVariable("CODEX_THREAD_ID",chat);
        McpClientOptions clientOptions=new();
        Task<McpClient> Host(string name,params string[] extra)=>McpClient.CreateAsync(new StdioClientTransport(new()
            {Name=name,Command=exe,Arguments=["--side",name,"--data",root,..extra]}),clientOptions,cancellationToken:ct);
        await using var lead=await Host("codex");
        await using var legacy=await Host("pi");
        await using var ag=await Host("antigravity");
        string piChat=PiSessions.DedicatedId(root,folder,"pi"),nonce=Guid.NewGuid().ToString("N");
        Check(piChat!=PiSessions.DedicatedId(root,other,"pi"),"same basename shared a Pi chat");
        var launch=PiLauncher.TerminalCommand(Path.Combine(folder,"."),piChat,"wt.exe","node.exe","pi-launcher.js");
        Check(launch.WorkingDirectory==folder && launch.ArgumentList.Take(7).SequenceEqual(
            new[]{"-w","new","new-tab","-d",folder,"node.exe","pi-launcher.js"}),"Pi tab did not start in the issuing workspace");
        Check(launch.ArgumentList.Skip(7).SequenceEqual(["--no-approve","--session-id",piChat,"--name","Bifrost · Pi · "+Path.GetFileName(folder)])
            && PiLauncher.TerminalCommand(folder,"manual","wt.exe","node.exe","pi-launcher.js").ArgumentList.Skip(7)
                .SequenceEqual(["--no-approve","--session-id","manual"]),"Pi session selection, approvals or tab name changed");
        string[] args=["--pi-pipe",nonce,"--pi-workspace",folder,"--pi-chat",piChat];
        using var pipe=new NamedPipeServerStream("Bifrost-Pi-"+nonce,PipeDirection.InOut,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await using var pi=await Host("pi",args);
        await pipe.WaitForConnectionAsync(ct);
        using var input=new StreamReader(pipe,Encoding.UTF8,false,4096,true);
        await using var output=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
        Task Send(string type,string? key=null,bool busy=false,string? reason=null) =>
            output.WriteLineAsync(JsonSerializer.Serialize(new {type,key,busy,reason,model="fixture/pi",effort="high",workspace=type=="accepted"?folder:null}));
        async Task<JsonElement> Read(string type)
        {
            var response=JsonSerializer.Deserialize<JsonElement>(await input.ReadLineAsync(ct)??throw new EndOfStreamException());
            Check(response.GetProperty("type").GetString()==type,"unexpected Pi control packet "+response);
            return response;
        }
        async Task<PiNotice> Offer(string task)
        {
            var notice=(await Read("offer")).GetProperty("notice").Deserialize<PiNotice>(Json)!;
            Check(notice.Task==task,"duplicate notice or incorrect assignment: "+notice.Task);
            Check(notice.Workspace==folder,"Pi offer dropped the exact workspace");
            await Send("accepted",notice.Key);
            return notice;
        }
        Task<JsonElement> Lead(string tool,object data)=>Call(lead,tool,data,ct:ct);
        Task<JsonElement> Pi(string tool,object data)=>Call(pi,tool,data,ct:ct);
        await Send("ready",busy:true);
        await Read("connected");
        await output.WriteLineAsync("""{"type":"models","models":[{"id":"fixture/pi","efforts":["high","medium"]}]}""");
        var panel=new ProjectPanel(root);
        while (panel.PiModels(folder).Count==0) await Task.Delay(20,ct);
        var unselected=(await Lead("plan_targets",new {workspace=folder,agent="pi"})).Deserialize<TargetChoice>(Json)!;
        Check(unselected.Pi is {ModelSelection:"choose_in_panel",Model:not null} &&
            unselected.Pi.Preferences==InferenceSettings.Inherit,"session model was treated as the user's project preference");
        panel.SavePi(folder,new("fixture/pi","high"));
        Check(panel.PiSettings(folder).Model=="fixture/pi" && panel.Settings(folder)==InferenceSettings.Inherit &&
            panel.PiSettings(other)==InferenceSettings.Inherit,"Pi panel preferences leaked across hosts or folders");
        var cap=(await Pi("bridge_capabilities",new {})).Deserialize<HarnessHost>(Json)!;
        Check(cap.PlanCoordinator && cap.PiSession==piChat && cap.NativeChatWake && !cap.PairMailbox,"Pi tools or identity missing");
        var target=(await Lead("plan_targets",new {workspace=folder,agent="pi"})).Deserialize<TargetChoice>(Json)!;
        Check(target.Pi?.Workspace==folder,"target did not identify the launch directory");
        Check(target.Pi is {ModelSelection:"project_preference",Preferences:{Model:"fixture/pi",Effort:"high"}},
            "plan_targets did not surface the panel's project settings");
        await Call(lead,"plan_targets",new {agent="pi",host="pi"},true,ct);
        Check(target.Pi?.State=="busy" && target.Target.ConversationId==piChat,"no warm binding");
        var sessions=new PiSessions(root);
        Check(!sessions.Connect(new(folder,piChat,Guid.NewGuid()),"other","off",false),"duplicate session lease");
        var wrong=new PiConnection(folder,"different-chat",Guid.NewGuid());
        Check(sessions.Connect(wrong,"other","off",false),"second distinct chat unavailable");
        var lease=new PiConnection(other,"lease-test",Guid.NewGuid());
        var replacement=lease with { Pipe=Guid.NewGuid() };
        Check(sessions.Connect(lease,"model/one","high",true) && sessions.Pulse(lease,false,"model/one","high"),
            "the owner could not renew its own lease");
        sessions.Disconnect(lease);
        Check(!sessions.Pulse(lease,true,"model/stale","high") && !PiSessions.Owns(root,lease),
            "a stale heartbeat reacquired a disconnected chat");
        Check(sessions.Connect(replacement,"model/two","off",false) && !sessions.Pulse(lease,true,"model/stale","high"),
            "an old Pi connection overwrote the current lease");
        sessions.Disconnect(lease);
        Check(PiSessions.Owns(root,replacement),"stale disconnect evicted another session");
        sessions.Disconnect(replacement);
        var foreign=new PiConnection(other,piChat,Guid.NewGuid());
        Check(sessions.Connect(foreign,"other","off",false),"another folder was incorrectly reserved");
        var jobs=new[]{new WorkItem("T1","pi","read fixture","marker")};
        await Call(lead,"plan_draft",new {project="pi-without-root",context="fixture",plan="no directory",tasks=jobs},true,ct);
        var draft=await Lead("plan_draft",new {workspace=folder,project="pi-fixture",context="fixture",plan="Pi reads",tasks=jobs,targets=new[]{target.Target}});
        string id=draft.GetProperty("draftId").GetString()!;
        string project="HB-"+id;
        await Call(pi,"project_join",new {project,agent="pi"},true,ct);
        await Call(pi,"plan_execute",new {draftId=id,revision=1},true,ct);
        var run=await Lead("plan_execute",new {draftId=id,revision=1});
        string leadKey=run.GetProperty("member").GetString()!;
        await Lead("plan_execute",new {draftId=id,revision=1});
        var cat=new DispatchCatalog(root);
        Check(!cat.PiOffers(foreign).Any() && !cat.PiOffers(wrong).Any(),"Pi crossed a workspace or session boundary");
        await Call(legacy,"project_join",new {project,agent="pi"},true,ct);
        await using(var impostor=new ProjectCoordinator(new LaunchOptions("pi","default",root,null){Pi=wrong}))
        {
            bool refused=false;
            try { await impostor.JoinAsync(project,"pi",ct); }
            catch (InvalidOperationException) { refused=true; }
            Check(refused,"another registered Pi chat joined this task");
        }
        var queued=cat.Status(id);
        Check(queued.Chat.Work.Single() is { State:"待领取",DeliveryAt:null } && cat.Claim() is null,"queued work counted as delivered or leaked to desktop queue");
        await Send("state");
        var blocked=(await Read("offer")).GetProperty("notice").Deserialize<PiNotice>(Json)!;
        Check(blocked is {Model:"fixture/pi",Effort:"high"},"panel preferences were not sent to Pi");
        await Send("accepted",blocked.Key+"-other");
        await Send("refused",blocked.Key+"-other");
        await Send("deferred",blocked.Key);
        await Send("state");
        var deferred=(await Read("offer")).GetProperty("notice").Deserialize<PiNotice>(Json)!;
        Check(deferred==blocked && cat.Status(id).Chat.Work.Single().DeliveryAt is null,
            "stale or deferred Pi response consumed an offer");
        await Send("refused",blocked.Key);
        while (cat.Status(id).Deliveries.Single().State!="settings_blocked") await Task.Delay(20,ct);
        Check(cat.Status(id).Chat.Work.Single() is {State:"阻塞",DeliveryAt:null,DeliveryState:"settings_blocked"},"refused model counted as delivered");
        await Call(pi,"plan_retry",new {draftId=id,agent="pi"},true,ct);
        await Call(pi,"plan_resume",new {draftId=id,agent="pi"},true,ct);
        await Lead("plan_retry",new {draftId=id,agent="pi"});
        var retried=(await Read("offer")).GetProperty("notice").Deserialize<PiNotice>(Json)!;
        Check(retried==blocked && cat.Claim() is null,"Pi retry changed the ticket, model settings or destination");
        await Send("refused",retried.Key);
        while (cat.Status(id).Deliveries.Single().State!="settings_blocked") await Task.Delay(20,ct);
        await Lead("plan_resume",new {draftId=id,agent="pi"});
        var mismatch=(await Read("offer")).GetProperty("notice").Deserialize<PiNotice>(Json)!;
        await Send("refused",mismatch.Key,reason:"workspace");
        while (cat.Status(id).Chat.Work.Single().Blocker?.Contains("工作目录")!=true) await Task.Delay(20,ct);
        Check(cat.Status(id).Chat.Work.Single() is {State:"阻塞",DeliveryAt:null,PiWorkspace:null},
            "wrong directory produced a delivery");
        await Lead("plan_resume",new {draftId=id,agent="pi"});
        var one=await Offer("T1");
        Check(one.Key==blocked.Key,"model retry changed ticket");
        await Send("refused",one.Key);
        await Send("deferred",one.Key);
        await Send("settled",one.Key+"-other");
        string member=(await Pi("project_join",new {project,agent="pi"})).GetProperty("member").GetString()!;
        Check((await Pi("work_next",new {member,waitSeconds=0})).GetProperty("status").GetString()=="work","claim failed");
        var claimed=cat.Status(id);
        Check(File.ReadAllText(claimed.Display!.Page).Contains("已领取"),"Pi page missing claim");
        Task Report(string key,string tool) => output.WriteLineAsync(JsonSerializer.Serialize(new {type="action",key,tool}));
        await Report(one.Key+"-stale","wrong");
        await Report(one.Key,"@repo/read !中+1");
        await Report(one.Key,"@repo/read !中+1");
        await Report(one.Key,new string('x',100));
        var lastTool="Pi · "+new string('x',72);
        while (cat.Status(id).Activity?.LastActions.Any(a=>a.Detail==lastTool)!=true) await Task.Delay(25,ct);
        var actions=panel.Timeline(cat.Status(id)).Where(a=>a.Kind=="native_action" && a.TaskId=="T1").OrderBy(a=>a.Event);
        Check(actions.Select(a=>a.Detail).SequenceEqual(["Pi · @repo/read+1",lastTool]),
            "stale, duplicate or unfiltered Pi actions leaked into the work timeline");
        await Pi("work_block",new {member,taskId="T1",questionId="break-minutes",to=claimed.Coordinator,question="minutes?"});
        await Send("settled",one.Key,busy:true);
        Check(cat.Status(id).Chat.Work.Single().State=="阻塞","Pi question not recorded");
        await Lead("work_answer",new {member=leadKey,questionId="break-minutes",answer="23"});
        Check(cat.Status(id).Chat.Work.Single() is {State:"待原负责人续办",DeliveryAt:null},
            "answer was marked delivered before the Pi callback");
        await Send("state");
        var callback=await Offer("T1");
        Check(callback.Signal>one.Signal,"answer failed to generate a new notification");
        await Pi("work_next",new {member,waitSeconds=0});
        await Pi("work_finish",new {member,taskId="T1",result="first"});
        await Send("settled",callback.Key);
        var first=cat.Status(id);
        Check(first.Chat.Work.Single().PiWorkspace==folder &&
            first.Deliveries.Single().Pi!.Receipts!["T1"].ReportedWorkspace==folder,"Pi directory receipt missing");
        Check(first.State=="complete" && first.OriginalHandoff!.AllSubmittedByOwners && first.Chat.Work.Single().DeliveryAt.HasValue,"missing first receipt");
        var page=File.ReadAllText(first.Display!.Page);
        Check(page.Contains("Pi 工作目录") && page.Contains(folder),"Pi progress page dropped the directory receipt");
        Check(page.Contains(piChat) && page.Contains("fixture/pi") && page.Contains("first"),"Pi page remained stale without desktop sidecar");
        var firstAt=first.Chat.Work.Single().DeliveryAt;
        Check(first.Deliveries.Single().Pi?.Receipts?["T1"].FirstAt is {} original && original<firstAt &&
            File.ReadAllText(first.Display.Page).Contains("Pi 已接收续办通知"),"initial Pi receipt lost on continuation");
        await Lead("work_assign",new {member=leadKey,task=new WorkItem("T3","pi","append","check",["T1"])});
        var next=await Offer("T3");
        Check(cat.Status(id).State=="running","appended work remained complete");
        await Pi("work_next",new {member,waitSeconds=0});
        await Pi("work_finish",new {member,taskId="T3",result="v1"});
        await Send("settled",next.Key);
        var previous=cat.Status(id);
        long completed=previous.OriginalHandoff!.AdditionalSubmissions.Single().CompletionEvent!.Value;
        await Lead("work_rework",new {member=leadKey,taskId="T3",completionEvent=completed,feedback="case 3"});
        var revision=await Offer("T3");
        Check(revision.Signal>next.Signal && revision.Draft==one.Draft,"old receipt consumed rework");
        var reopened=cat.Status(id);
        Check(reopened.Chat.Work.Single(t=>t.TaskId=="T1").DeliveryAt==firstAt &&
            reopened.Chat.Work.Single(t=>t.TaskId=="T3").DeliveryAt!=previous.Chat.Work.Single(t=>t.TaskId=="T3").DeliveryAt,
            "reused a stale receipt");
        await Send("settled",revision.Key);
        while (cat.Status(id).Display?.Stage!="blocked") await Task.Delay(25,ct);
        await Lead("plan_resume",new {draftId=id,agent="pi"});
        var retry=await Offer("T3");
        Check(retry.Key==revision.Key,"resume created a new ticket");
        var turn=await Pi("work_next",new {member,waitSeconds=0});
        long request=turn.GetProperty("assignment").GetProperty("rework").GetProperty("requestEvent").GetInt64();
        await Pi("work_finish",new {member,taskId="T3",result="v2",reworkEvent=request});
        await Send("settled",retry.Key);
        Check(cat.Status(id).OriginalHandoff?.AllSubmittedByOwners==true,"retry did not finish");
        Console.WriteLine("PASS Pi stdio: busy/idle, duplicate approval, exact workspace and session, append, rework, interruption and retry.");

        var choice=await Pi("plan_targets",new {workspace=folder,host="codex",agent="builder"});
        Check(choice.GetProperty("target").GetProperty("conversationId").GetString()==chat,"Pi chose a foreign Codex thread");
        await Call(pi,"plan_targets",new {workspace=other,host="codex"},true,ct);
        var rev=await Pi("plan_draft",new {project="pi-lead",workspace=folder,plan="verify native queue",context="fixture",
            tasks=new[]{new WorkItem("C1","builder","receipt","fixture")}});
        string rid=rev.GetProperty("draftId").GetString()!;
        await Call(ag,"plan_execute",new {draftId=rid,revision=1},true,ct);
        var started=await Pi("plan_execute",new {draftId=rid,revision=1});
        string leadPi=started.GetProperty("member").GetString()!;
        string path=Path.Combine(root,"turns");
        while (!File.Exists(path) || new FileInfo(path).Length==0) await Task.Delay(50,ct);
        string ticket=File.ReadLines(path).Single().Split(' ')[3].TrimEnd('.');
        string builder=(await Lead("work_start",new {ticket})).GetProperty("member").GetString()!;
        await Lead("work_next",new {member=builder,waitSeconds=0});
        await Lead("work_finish",new {member=builder,taskId="C1",result="Codex fixture result"});
        var result=await Offer("");
        Check(result.Return && result.Draft==rid,"missing original coordinator return");
        var inbox=await Pi("work_next",new {member=leadPi,waitSeconds=0});
        Check(inbox.GetProperty("chat").GetProperty("work")[0].GetProperty("result").GetString()=="Codex fixture result","return missing in Pi");
        await Send("settled",result.Key);
        var reversed=(await Pi("plan_status",new {draftId=rid})).Deserialize<PlanProgress>(Json)!;
        Check(reversed.State=="complete" && reversed.CoordinatorConversationId==piChat && reversed.CoordinatorHost=="pi" &&
            reversed.Deliveries.Single().ConversationId==chat && reversed.OriginalHandoff!.AllSubmittedByOwners,"wrong coordinator or owner");
        Check(new ProjectPanel(root).Runs(folder).Single(r=>r.Id==rid).CoordinatorHost=="pi","panel misidentified Pi");
        var toAg=await Pi("plan_targets",new {workspace=folder,host="antigravity",agent="ag"});
        Check(toAg.GetProperty("target").GetProperty("host").GetString()=="antigravity","wrong AGY queue");
        Console.WriteLine("PASS Pi coordinator: scoped Codex App Server fixture, original chat return, panel identity and AGY target preview.");

        // Upgrade a board that predates workspace receipts. Opening the panel must be read-only.
        using var oldDb=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {DataSource=Path.Combine(root,"pi-sessions.sqlite"),Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString());
        oldDb.Open();
        using var schema=oldDb.CreateCommand();
        schema.CommandText="ALTER TABLE notices DROP COLUMN workspace";
        schema.ExecuteNonQuery();
        schema.CommandText="SELECT COUNT(*) FROM pragma_table_info('notices') WHERE name='workspace'";
        var oldStatus=new DispatchCatalog(root,true).Status(id);
        Check(oldStatus.Chat.Work.Single(t=>t.TaskId=="T1") is {PiWorkspace:null,DeliveryAt:not null} &&
            Convert.ToInt32(schema.ExecuteScalar())==0,"read-only panel modified the old schema or fabricated a receipt");
        _=new PiSessions(root);
        Check(Convert.ToInt32(schema.ExecuteScalar())==1 &&
            cat.Status(id).Chat.Work.Single(t=>t.TaskId=="T1").PiWorkspace is null,"old receipt did not survive upgrade");
        Console.WriteLine("PASS Pi legacy directory receipts: read-only view, non-destructive upgrade.");
        return 0;
    }
}
