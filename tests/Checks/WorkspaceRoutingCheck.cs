using System.Diagnostics;
using System.IO;
using System.Text.Json;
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

    internal static async Task Run(string root,string exe,CancellationToken ct)
    {
        string data=Path.Combine(root,"routing-data"),user=Path.Combine(root,"profile"),folder=Path.Combine(root,"Web 工程");
        string old=Path.Combine(root,"旧工程"),other=Path.Combine(root,"另一个工程"),created=Id();
        var fresh=(TargetChoice)PlanDispatch.ReadWorkspace(data,"targets",folder,"builder");
        Check(fresh.Target.Dedicated && Directory.Exists(data)==false,"read-only preview created storage");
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
            await Observe(user,data,second,old,"antigravity");
            var multiple=await Call(lead,"plan_targets",new {workspace=old},ct:ct);
            Check(multiple.GetProperty("candidates").GetArrayLength()==2 && multiple.GetProperty("target").GetProperty("dedicated").GetBoolean(),"ambiguous chat silently selected");
            var tasks=new[]{new WorkItem("build","builder","交付网页","给出文件位置")};
            var draft=await Call(lead,"plan_draft",new {project="网页",workspace=folder,plan="实现首页",context="验收首页标题",tasks},ct:ct);
            string id=draft.GetProperty("draftId").GetString()!;
            var before=await Call(lead,"plan_runs",new {workspace=folder},ct:ct);
            Check(before[0].GetProperty("state").GetString()=="draft" && !File.Exists(log),"planning created a chat or lost the draft");
            var begun=await Call(lead,"plan_execute",new {draftId=id,revision=1},ct:ct);
            string run=begun.GetProperty("progress").GetProperty("runProject").GetString()!;
            var db=new DispatchCatalog(data);
            while (db.Status(id).Deliveries.Single().ConversationId!=created) await Task.Delay(80,ct);
            string kickoff=File.ReadAllLines(log).Single();
            Check(kickoff.StartsWith("new-conversation --title="+fresh.CreatedTitle+" Harness Bridge dispatch "),"new chat has no searchable title or kickoff");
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
        Console.WriteLine("PASS no-ID workspace routing, native desktop hook, ambiguous/cross-workspace isolation, confirmation-only new chat, searchable title, stable binding, recover lost creation receipt, real artifact path and per-project status.");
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
        await Observe(user,path,chat,folder,"antigravity",AntigravitySidecar.Prompt(job));
        db.Retry(draft.DraftId,"builder");
        var retry=db.Claim()!;
        Check(retry.Chat==chat && retry.Ticket==job.Ticket,"recovered creation did not use the existing chat");
    }
}
