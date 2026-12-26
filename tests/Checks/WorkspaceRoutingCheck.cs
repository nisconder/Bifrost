using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;
using static HarnessBridge.Checks.ProjectCheck;

namespace HarnessBridge.Checks;

internal static class WorkspaceRoutingCheck
{
    private static void Check(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }
    private static string Id() => Guid.NewGuid().ToString("D");

    private static async Task Observe(string user,string data,string chat,string folder,string surface,string? prompt=null)
    {
        string artifact=Path.Combine(user,".gemini",surface,"brain",chat);
        byte[] json=JsonSerializer.SerializeToUtf8Bytes(new {conversationId=chat,workspacePaths=new[]{folder},artifactDirectoryPath=artifact,lastUserInput=prompt});
        using var input=new MemoryStream(json);
        await AntigravityWorkspaceHook.ObserveAsync(input,data,user);
    }

    private static async Task WorkspaceIdle(string data)
    {
        string chat=Id(),unknown=Id(),profile=Path.Combine(data,"profile"),folder=Path.Combine(data,"source");
        async Task ObserveState(string id,bool idle,string[]? paths=null,string surface="antigravity")
        {
            var json=JsonSerializer.SerializeToUtf8Bytes(new {conversationId=id,terminationReason="model_stop",fullyIdle=idle,
                transcriptPath=Path.Combine(profile,".gemini",surface,"brain",id,".system_generated","logs","transcript.jsonl"),workspacePaths=paths});
            using var input=new MemoryStream(json);
            await AntigravityWorkspaceHook.ObserveAsync(input,data,profile);
        }
        await ObserveState(unknown,true);
        Check(!Directory.Exists(data),"empty idle observation created a catalog");
        var catalog=new DispatchCatalog(data);
        var draft=catalog.SaveDraft("idle","lead","plan","context",[new("step","worker","run","ok")],[new("worker",chat)],null,null);
        catalog.PublishApproved(catalog.Approve(draft.DraftId,1));
        await ObserveState(chat,true,[folder,folder]);
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(data,"dispatch.sqlite")}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT group_concat(chat) FROM idle_chats";
        Check(cmd.ExecuteScalar() is DBNull && catalog.ReportedFolders(chat)?.Single()==folder,"unattempted chat became idle or reported duplicate paths");
        catalog.MarkSend(catalog.Claim()!,"sent",null);
        await ObserveState(chat,true,[folder]);
        await ObserveState(unknown,true);
        await ObserveState(chat,false,[],"antigravity-cli");
        Check(Equals(cmd.ExecuteScalar(),chat) && catalog.ReportedFolders(chat)?.Single()==folder,"idle receipt crossed chat or surface");
        await ObserveState(chat,false,["relative",folder]);
        Check(cmd.ExecuteScalar() is DBNull && catalog.ReportedFolders(chat)?.Single()==folder,"invalid path replaced a report or busy state was lost");
        await ObserveState(chat,true,[]);
        Check(Equals(cmd.ExecuteScalar(),chat) && catalog.ReportedFolders(chat) is [],"empty path receipt must replace prior paths");
        Console.WriteLine("PASS native idle and workspace observations, app-only identity, chat isolation, missing/invalid/empty path reports.");
    }

    internal static async Task Run(string root,string exe,CancellationToken ct)
    {
        await WorkspaceIdle(Path.Combine(root,"workspace-idle"));
        string data=Path.Combine(root,"routing-data"),user=Path.Combine(root,"profile"),folder=Path.Combine(root,"Web 工程");
        string old=Path.Combine(root,"旧工程"),other=Path.Combine(root,"另一个工程"),created=Id();
        var fresh=(TargetChoice)PlanDispatch.ReadWorkspace(data,"targets",folder,"builder");
        Check(fresh.Target.Dedicated && Directory.Exists(data)==false,"read-only preview created storage");
        Check(fresh.AntigravityDesktop is {NativeProgram:"agentapi",PlannedOperation:"new-conversation",ModelSelection:"inherit_chat",CanVerifyModel:false,StandaloneCliFallback:false},
            "compatibility preview gave a new desktop chat unsupported model or CLI capabilities");
        Directory.CreateDirectory(data);
        string mock=Path.Combine(root,"routing mock"),log=Path.Combine(data,"host.log");
        Directory.CreateDirectory(mock);
        await File.WriteAllTextAsync(Path.Combine(mock,"agentapi.bat"),
            "@echo off\r\n>>\"%BRIDGE_TEST_LOG%\" echo %1 %~2 %~3\r\nif /i \"%1\"==\"new-conversation\" echo {\"conversationId\":\"%BRIDGE_CREATED%\"}\r\nexit /b 0\r\n",ct);
        var launch=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};
        launch.Environment["PATH"]=mock;
        launch.Environment["BRIDGE_TEST_LOG"]=log;
        launch.Environment["BRIDGE_CREATED"]=created;
        foreach (string a in new[]{"--antigravity-sidecar","--data",data}) launch.ArgumentList.Add(a);
        using var service=Process.Start(launch)!;
        Task<McpClient> Host(string side) => McpClient.CreateAsync(new StdioClientTransport(new()
            {Name=side,Command=exe,Arguments=["--side",side,"--data",data]}),cancellationToken:ct);
        try
        {
            await using var lead=await Host("codex");
            await using var work=await Host("antigravity");
            string first=Id(),second=Id();
            await Observe(user,data,first,old,"antigravity");
            using (var stop=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new {conversationId=first,
                artifactDirectoryPath=Path.Combine(user,".gemini","antigravity","brain",first),terminationReason="model_stop"})))
                await AntigravityWorkspaceHook.ObserveAsync(stop,data,user);
            Check(new DispatchCatalog(data).ReportedFolders(first)?.Single()==old,"hook without paths erased the host workspace");
            await Observe(user,data,Id(),old,"antigravity-cli");
            var one=await Call(lead,"plan_targets",new {workspace=old},ct:ct);
            Check(one.GetProperty("target").GetProperty("conversationId").GetString()==first,"desktop-only workspace discovery failed");
            var capabilities=await Call(lead,"bridge_capabilities",new {},ct:ct);
            foreach (var response in new[]{capabilities,one})
            {
                var route=response.GetProperty("antigravityDesktop");
                Check(route.GetProperty("nativeProgram").GetString()=="agentapi" && route.GetProperty("draftTool").GetString()=="plan_draft" &&
                    route.GetProperty("dispatchTool").GetString()=="plan_execute" && route.GetProperty("modelSelection").GetString()=="inherit_chat" &&
                    !route.GetProperty("canVerifyModel").GetBoolean() && !route.GetProperty("standaloneCliFallback").GetBoolean(),
                    "the Codex coordinator or the matched desktop target advertised an unsupported route");
            }
            Check(one.GetProperty("antigravityDesktop").GetProperty("plannedOperation").GetString()=="send-message","existing chat preview chose the wrong native operation");
            await Observe(user,data,second,old,"antigravity");
            var multiple=await Call(lead,"plan_targets",new {workspace=old},ct:ct);
            Check(multiple.GetProperty("candidates").GetArrayLength()==2 && multiple.GetProperty("target").GetProperty("dedicated").GetBoolean(),"ambiguous chat silently selected");
            var tasks=new[]{new WorkItem("build","builder","交付网页","给出文件位置")};
            var newChoice=await Call(lead,"plan_targets",new {workspace=folder},ct:ct);
            var newRoute=newChoice.GetProperty("antigravityDesktop");
            Check((await Call(lead,"plan_runs",new {workspace=folder},ct:ct)).GetArrayLength()==0 && !File.Exists(log),"preview created a draft or sent work");
            var draft=await Call(lead,newRoute.GetProperty("draftTool").GetString()!,
                new {project="网页",workspace=folder,plan="实现首页",context="偏好 Carbon Medium，按桌面设置执行",tasks},ct:ct);
            string id=draft.GetProperty("draftId").GetString()!;
            var before=await Call(lead,"plan_runs",new {workspace=folder},ct:ct);
            Check(before[0].GetProperty("state").GetString()=="draft" && !File.Exists(log),"planning created a chat or lost the draft");
            var next=draft.GetProperty("afterConfirmation");
            Check(next.GetProperty("arguments").GetProperty("draftId").GetString()==id && next.GetProperty("arguments").GetProperty("revision").GetInt32()==1,
                "confirmation instructions lost the approved draft or revision");
            var begun=await Call(lead,next.GetProperty("tool").GetString()!,next.GetProperty("arguments"),ct:ct);
            string run=begun.GetProperty("progress").GetProperty("runProject").GetString()!;
            var db=new DispatchCatalog(data);
            while (db.Status(id).Deliveries.Single().ConversationId!=created) await Task.Delay(80,ct);
            string kickoff=File.ReadAllLines(log).Single();
            Check(kickoff.StartsWith(newRoute.GetProperty("plannedOperation").GetString()+" --title="+fresh.CreatedTitle+" Harness Bridge dispatch "),"sidecar diverged from preview or lost the title");
            string ticket=kickoff.Split("Harness Bridge dispatch ")[1][..32];
            var worker=await Call(work,"work_start",new {ticket},ct:ct);
            string member=worker.GetProperty("member").GetString()!;
            var assignment=await Call(work,"work_next",new {member,waitSeconds=0},ct:ct);
            Check(assignment.GetProperty("assignment").GetProperty("plan").GetProperty("context").GetString()!.Contains(folder),"worker did not receive the confirmed workspace");
            string file=Path.Combine(folder,"index.html");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(file,"<title>验收</title>",ct);
            await Call(work,"work_finish",new {member,taskId="build",result=file},ct:ct);
            var done=await Call(lead,"plan_status",new {draftId=id},ct:ct);
            var delivery=done.GetProperty("deliveries")[0];
            Check(done.GetProperty("state").GetString()=="complete" && done.GetProperty("tasks")[0].GetProperty("result").GetString()==file
                && delivery.GetProperty("createdTitle").GetString()==fresh.CreatedTitle,"completed run lost its artifact or chat title");
            Check(db.Choices(folder,"builder").Target.ConversationId==created,"unobserved bound chat was lost");
            db.ObserveChat(created,[],null);
            var replacement=db.Choices(folder,"builder");
            Check(replacement.Target is {Dedicated:true,Slot:1},"empty host workspace reused its historical dedicated destination");
            await Observe(user,data,created,other,"antigravity");
            string valid=Id();
            await Observe(user,data,valid,folder,"antigravity");
            Check(db.Choices(folder,"builder").Target.ConversationId==valid &&
                db.Status(id,true).Deliveries.Single().ConversationId==created,"moved chat overrode current workspace or rewrote an old ticket");
            db.ObserveChat(created,[other,root],null);
            Check(db.Choices(folder,"builder").Target.ConversationId==created,"a parent mount no longer covered its bound project");
            await Observe(user,data,created,folder,"antigravity");
            Check(db.Choices(folder,"builder").Target.ConversationId==created,"reattached original chat lost its project binding");
            var related=await Call(lead,"plan_draft",new {project="首页迭代",workspace=folder,plan="修改样式",context=folder,tasks},ct:ct);
            Check(related.GetProperty("content").GetProperty("targets")[0].GetProperty("conversationId").GetString()==created,"renaming the project lost its binding");
            string relatedId=related.GetProperty("draftId").GetString()!;
            await Call(lead,"plan_execute",new {draftId=relatedId,revision=1},ct:ct);
            while (db.Status(relatedId).Deliveries.Single().State!="sent") await Task.Delay(80,ct);
            Check(File.ReadAllLines(log)[1].StartsWith("send-message "+created+" "),"second execution created a duplicate chat");
            var isolated=await Call(lead,"plan_targets",new {workspace=other},ct:ct);
            Check(isolated.GetProperty("target").GetProperty("dedicated").GetBoolean(),"workspace isolation failed");
            var history=await Call(lead,"plan_runs",new {workspace=folder},ct:ct);
            Check(history.GetArrayLength()==2 && history[1].GetProperty("state").GetString()=="complete","workspace history missing");
            Check(run=="HB-"+id,"wrong dispatch board");
        }
        finally
        {
            if (!service.HasExited) {service.Kill(entireProcessTree:true); await service.WaitForExitAsync();}
        }
        await RecoverCreation(root,user,folder);
        await RecoverNativeReceipt(root,user,folder,exe,ct);
        await CheckCreationProject(root,user,folder,exe,ct);
        await StartPermissionCheck.Run(root,ct);
        Console.WriteLine("PASS desktop native program and operations match preview, confirmation call runs unchanged, model-preference dispatch receives an original artifact, desktop-only discovery, cross-workspace isolation, stable binding and creation recovery.");
    }

    private static async Task CheckCreationProject(string root,string user,string folder,string exe,CancellationToken ct)
    {
        string expected=Id(), serviceProject=Id(), name="project-check";
        string cfg=Directory.CreateDirectory(Path.Combine(user,".gemini","config")).FullName;
        string runtime=Directory.CreateDirectory(Path.Combine(user,".gemini","antigravity","sidecar_data",name,"data")).FullName;
        void SetProject(string id,bool enabled) => File.WriteAllText(Path.Combine(cfg,"config.json"),JsonSerializer.Serialize(new
            {sidecars=new Dictionary<string,object>{{name,new {projectId=id,enabled}}}}));
        SetProject(serviceProject,true);
        string? mismatch=AntigravitySidecar.CreationProjectIssue(expected,runtime,user);
        Check(mismatch is not null && mismatch.Contains(expected) && mismatch.Contains(serviceProject),"wrong project accepted for chat creation");
        SetProject(expected,false);
        Check(AntigravitySidecar.CreationProjectIssue(expected,runtime,user) is not null,"disabled sidecar accepted");
        SetProject(expected,true);
        Check(AntigravitySidecar.CreationProjectIssue(expected,runtime,user) is null &&
            AntigravitySidecar.CreationProjectIssue(null,null,user) is null,"valid or unpinned sidecar was blocked");

        string path=Path.Combine(root,"pinned-project");
        var db=new DispatchCatalog(path);
        var draft=db.SaveDraft("目标工程","lead","执行","核对",[new WorkItem("T","builder","实现","核对")],null,null,null,folder);
        db.PublishApproved(db.Approve(draft.DraftId,1));
        string shims=Directory.CreateDirectory(Path.Combine(path,"fixtures")).FullName,log=Path.Combine(path,"sends.log");
        File.WriteAllText(Path.Combine(shims,"agentapi.cmd"),"@echo off\r\n>>\"%BRIDGE_TEST_LOG%\" echo unexpected-send\r\nexit /b 0\r\n");
        // The synthetic runtime is outside the real host profile. A native creation must be refused before any shim runs.
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};
        start.Environment["PATH"]=shims;
        start.Environment["BRIDGE_TEST_LOG"]=log;
        start.Environment["HARNESSBRIDGE_ANTIGRAVITY_PROJECT_ID"]=expected;
        start.Environment["ANTIGRAVITY_EXECUTABLE_DATA_DIR"]=runtime;
        foreach (string arg in new[]{"--antigravity-sidecar","--data",path}) start.ArgumentList.Add(arg);
        using var service=Process.Start(start)!;
        try
        {
            PlanProgress p;
            while ((p=db.Status(draft.DraftId,true)).Deliveries.Single().State!="settings_blocked")
            { ct.ThrowIfCancellationRequested(); if (service.HasExited) throw new IOException("project check sidecar exited"); await Task.Delay(60,ct); }
            Check(p.Display is {Stage:"blocked"} && p.Display.Headline.Contains("工程") && !File.Exists(log) &&
                p.Tasks!.Single().State=="queued" && p.Deliveries.Single().ConversationId is null,
                "project mismatch hid the blocker, opened a chat or claimed a task");
        }
        finally { if (!service.HasExited) service.Kill(true); await service.WaitForExitAsync(); }
        Console.WriteLine("PASS pinned Antigravity project checked before native creation, mismatching project IDs reported, zero sends and zero owner claims.");
    }

    private static async Task RecoverNativeReceipt(string root,string user,string folder,string exe,CancellationToken ct)
    {
        const string server="bifrost_perf_candidate";
        string path=Path.Combine(root,"native-creation-receipts");
        var db=new DispatchCatalog(path);
        var draft=db.SaveDraft("原生回执","lead","执行","一项任务",[new WorkItem("T","builder","实现","核对")],null,null,null,folder);
        db.PublishApproved(db.Approve(draft.DraftId,1));
        var job=db.Claim()!;
        db.MarkSend(job,"uncertain","创建命令未返回编号");
        var before=db.Status(draft.DraftId,readOnly:true);
        string chat=Id(), prompt=AntigravitySidecar.Prompt(job,serverName:server);
        static string Event(string message,string id,string error="") => JsonSerializer.Serialize(new
            {error,payload=new {newConversation=new {prompt=message,conversationId=id}}});
        string scope=Path.Combine(user,".gemini","antigravity","sidecar_data","receipt-fixture");
        string data=Directory.CreateDirectory(Path.Combine(scope,"data")).FullName;
        string events=Directory.CreateDirectory(Path.Combine(scope,"events")).FullName;
        string other=Directory.CreateDirectory(Path.Combine(scope,"..","other-sidecar","events")).FullName;
        File.WriteAllText(Path.Combine(other,"unrelated.json"),Event(prompt,Id()));
        File.WriteAllText(Path.Combine(events,"error.json"),Event(prompt,Id(),"host error"));
        File.WriteAllText(Path.Combine(events,"other-server.json"),Event(AntigravitySidecar.Prompt(job,serverName:"other"),Id()));
        File.WriteAllText(Path.Combine(events,"altered.json"),Event(prompt+" changed",Id()));
        File.WriteAllText(Path.Combine(events,"empty-id.json"),Event(prompt,Guid.Empty.ToString("D")));
        File.WriteAllText(Path.Combine(events,"partial.json"),"{");
        File.WriteAllText(Path.Combine(events,"send.json"),JsonSerializer.Serialize(new
            {error="",payload=new {sendMessage=new {prompt,conversationId=chat}}}));
        Check(AntigravityCreationReceipts.FromSidecar(null) is null && AntigravityCreationReceipts.FromSidecar(root) is null,
            "event lookup ran without the sidecar data directory");
        var reader=AntigravityCreationReceipts.FromSidecar(data)!;
        var pending=db.UnboundCreations(draft.DraftId);
        Check(pending.Count==1 && reader.Recover(db,pending,server)==0,"wrong host event bound a conversation");
        string collision=Path.Combine(events,"conflicting-creation.json");
        string exact=Path.Combine(events,"exact.json");
        File.WriteAllText(exact,Event(prompt,chat));
        File.WriteAllText(collision,Event(prompt,Id()));
        Check(reader.Recover(db,pending,server)==0 && db.Status(draft.DraftId,true).Deliveries[0].ConversationId is null,
            "ambiguous creation receipts selected one of two chats");
        File.WriteAllText(collision,Event("a different initial prompt",chat));
        Check(reader.Recover(db,pending,server)==0,"two different native creation prompts claimed the same chat");
        File.Delete(collision);
        File.WriteAllText(Path.Combine(events,"duplicate.json"),Event(prompt,chat));

        // Start the normal progress service after delivery, just as after an adapter upgrade or restart.
        string log=Path.Combine(path,"native-sends.log"),shims=Directory.CreateDirectory(Path.Combine(path,"fixtures")).FullName;
        File.WriteAllText(Path.Combine(shims,"agentapi.cmd"),"@echo off\r\n>>\"%BRIDGE_TEST_LOG%\" echo unexpected-send\r\nexit /b 1\r\n");
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};
        start.Environment["PATH"]=shims;
        start.Environment["BRIDGE_TEST_LOG"]=log;
        start.Environment["HARNESSBRIDGE_MCP_SERVER"]=server;
        start.Environment["ANTIGRAVITY_EXECUTABLE_DATA_DIR"]=data;
        foreach (string arg in new[]{"--antigravity-sidecar","--data",path}) start.ArgumentList.Add(arg);
        using var service=Process.Start(start)!;
        try
        {
            string page=before.Display!.Page;
            while (db.Status(draft.DraftId,true).Deliveries.Single().ConversationId!=chat ||
                   !File.Exists(page) || !File.ReadAllText(page).Contains(chat,StringComparison.Ordinal))
            { ct.ThrowIfCancellationRequested(); if (service.HasExited) throw new IOException("sidecar stopped before reading creation event"); await Task.Delay(75,ct); }
        }
        finally { if (!service.HasExited) service.Kill(true); await service.WaitForExitAsync(); }
        var after=db.Status(draft.DraftId,true);
        var display=after.Display ?? throw new InvalidOperationException("missing progress after native receipt");
        Check(after.Deliveries.Single() is {Attempts:1,State:"uncertain"} && after.Tasks!.Single().State=="queued" &&
            before.Display!.EventRevision==display.EventRevision && display.CatalogRevision>before.Display.CatalogRevision &&
            !File.Exists(log) && reader.Recover(db,pending,server)==0,
            "native receipt changed ownership, replayed delivery or lost the progress revision");
        File.Delete(display.Page);
        Check(AntigravitySidecar.RecoverCreatedChat(path,draft.DraftId,"receipt-fixture",user)==(0,0) &&
            File.ReadAllText(display.Page).Contains(chat,StringComparison.Ordinal),"retry did not restore the visible receipt");
        db.Retry(draft.DraftId,"builder");
        var retry=db.Claim()!;
        Check(retry.Chat==chat && retry.Ticket==job.Ticket,"retry after native receipt did not preserve the chat and ticket");
        Console.WriteLine("PASS scoped native creation event after restart, exact server and prompt, ambiguous/failed events rejected, page ID, same-ticket retry, zero native resends or worker claims.");
    }

    private static async Task RecoverCreation(string root,string user,string folder)
    {
        string path=Path.Combine(root,"missing-create-receipt");
        var db=new DispatchCatalog(path);
        var draft=db.SaveDraft("丢回执","lead","等待回执","测试",[new WorkItem("T","builder","实现","核对")],null,null,null,folder);
        db.PublishApproved(db.Approve(draft.DraftId,1));
        var job=db.Claim()!;
        db.MarkSend(job,"uncertain","模拟已创建但回执丢失");
        bool refused=false;
        try {db.Retry(draft.DraftId,"builder");} catch (InvalidOperationException) {refused=true;}
        Check(refused && db.Claim() is null,"uncertain creation was repeated");
        string chat=Id();
        await Observe(user,path,chat,folder,"antigravity-cli",AntigravitySidecar.Prompt(job));
        Check(db.Status(draft.DraftId).Deliveries.Single().ConversationId is null,"CLI session consumed desktop ticket");
        string namedPrompt=AntigravitySidecar.Prompt(job,serverName:"bifrost_perf_candidate");
        await Observe(user,path,chat,folder,"antigravity",namedPrompt+" altered");
        Check(db.Status(draft.DraftId).Deliveries.Single().ConversationId is null,"modified named prompt consumed desktop ticket");
        await Observe(user,path,chat,folder,"antigravity",namedPrompt);
        db.Retry(draft.DraftId,"builder");
        var retry=db.Claim()!;
        Check(retry.Chat==chat && retry.Ticket==job.Ticket,"recovered creation did not use the existing chat");
    }
}
