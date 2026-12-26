using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using static HarnessBridge.Checks.ProjectCheck;

namespace HarnessBridge.Checks;

internal static class DivisionCheck
{
    private static void Check(bool ok,string reason)
    { if (!ok) throw new InvalidOperationException(reason); }

    private static void CheckIntegrationPaths()
    {
        var single=new PlannedTask("e\u0301","owner","do","checked");
        var legacy=WorkDivision.ForDraft([single],null,"lead",out var early);
        Check(early is null && legacy is [{ Id:"e\u0301",Instruction:"do",DependsOn:null }],
            "legacy drafts must keep raw work until publication");
        var delegated=WorkDivision.ForDraft([single],"delegated","lead",out var previewOne);
        Check(previewOne?.Tasks is [{ Id:"é",Kind:"produce",Deliverable:"checked",Instruction:"do",DependsOn:[] }] &&
            delegated is [{ Id:"é",Instruction:"do\n\n交付物：checked",DependsOn:[] }] && single.Deliverable is null,
            "single-task defaults or the normalized work instruction changed");
        var explicitTask=single with { Deliverable="file",Kind="verify" };
        Check(WorkDivision.ForDraft([explicitTask],null,"lead") is [{ Instruction:"do\n\n交付物：file" }],
            "explicit delivery was dropped or added twice");

        PlannedTask Row(string id,string owner,string kind,params string[] needs) =>
            new(id,owner,"work","check",needs,"artifact",kind);
        // A dependency can precede its producer in the input. Only the last hop crosses ownership.
        PlannedTask[] rows=[
            Row("release","lead","integrate","test"),
            Row("test","lead","verify","build","build"),
            Row("build","lead","produce","peer"),
            Row("peer","author","produce"),
            Row("local","lead","integrate","own"),
            Row("own","lead","produce")
        ];
        var preview=WorkDivision.Preview(rows);
        Check(preview.Handoffs is [{FromTask:"peer",ToTask:"build"}] &&
            preview.ReadyAtStart.SequenceEqual(["peer","own"]) && preview.Tasks[1].DependsOn is ["build"],
            "transitive ownership, task order or duplicate dependencies changed");
        var published=WorkDivision.ForDraft(rows,null,"lead",out var joint);
        Check(joint?.Collaboration=="joint" && published[1].DependsOn is ["build"] &&
            published.Select(t=>t.Id).SequenceEqual(rows.Select(t=>t.Id)) &&
            published.All(t=>t.Instruction=="work\n\n交付物：artifact") && rows[1].DependsOn is ["build","build"],
            "preview and draft disagree or caller input changed");
        rows[2]=rows[2] with {DependsOn=[]};
        try { WorkDivision.Preview(rows); throw new InvalidOperationException("unrelated peer accepted as an integration input"); }
        catch (ArgumentException e) when (e.Message.Contains("上游交付")) { }
        Check(WorkDivision.Preview(rows,"delegated").Handoffs.Length==0,"delegation required a joint handoff");
        rows[2]=rows[2] with {DependsOn=["release"]};
        try { WorkDivision.Preview(rows); throw new InvalidOperationException("cycle accepted"); }
        catch (ArgumentException e) when (e.Message.Contains("形成了环")) { }
    }

    internal static async Task RunAsync(string root,string exe)
    {
        CheckIntegrationPaths();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = deadline.Token;
        Directory.CreateDirectory(root);
        string data = Path.Combine(root,"data");
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new()
            { Name="planning", Command=exe, Arguments=["--side","codex","--data",data] }),cancellationToken:ct);
        var schema = (await client.ListToolsAsync(cancellationToken:ct)).Single(t => t.Name=="plan_preview");
        Check(schema.ProtocolTool.Annotations?.ReadOnlyHint == true,"preview must be discoverable as read-only");

        const string coordinator = "开发甲";
        const string peer = "开发乙";
        PlannedTask[] tasks = [
            new("contract",coordinator,"定义稳定文件标识与打开事件","同一份样例文件可由三个应用打开",[],"文件事件接口和样例","produce"),
            new("windows",peer,"实现窗口焦点和键盘切换","两个窗口切换后焦点正确",["contract"],"窗口控制器和键盘检查","produce"),
            new("storage",coordinator,"实现 IndexedDB 和应用读写","重命名后便笺仍可保存",["contract"],"持久化接口及读写测试","produce"),
            new("release",coordinator,"接入窗口和存储","重载后从终端和便笺读到同一段中文",["windows","storage"],"离线交付包和跨应用验证记录","integrate")
        ];
        var input = new { coordinator, collaboration="joint", tasks };
        var one=await Call(client,"plan_preview",new {coordinator,tasks=new[]{new WorkItem("T9",peer,"修复用例","回传测试结果")}},ct:ct);
        Check(one.GetProperty("collaboration").GetString()=="delegated" && one.GetProperty("tasks").GetArrayLength()==1,
            "single remote task required synthetic coordinator work");
        var preview = await Call(client,"plan_preview",input,ct:ct);
        var read = preview.Deserialize<DivisionPreview>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Check(read.ReadyAtStart.SequenceEqual(["contract"]) && read.Handoffs.Select(h=>(h.FromTask,h.ToTask))
            .SequenceEqual([("contract","windows"),("windows","release")]),"wrong initial tasks or cross-owner handoffs");
        Check(read.Tasks.Single(t=>t.Id=="windows").DependsOn!.SequenceEqual(["contract"]) &&
            read.Tasks.Single(t=>t.Id=="storage").DependsOn!.SequenceEqual(["contract"]),"parallel work gained a false dependency");
        var cli = await StdinPreview(exe,root,input,ct);
        Check(JsonElement.DeepEquals(cli,preview),"CLI and MCP previews differ");
        Check(!Directory.EnumerateFileSystemEntries(root).Any(),"read-only preview created project state");

        PlannedTask[] Replace(int index,PlannedTask replacement) => tasks.Select((t,i)=>i==index?replacement:t).ToArray();
        var oneSided = Replace(1,tasks[1] with { Kind="verify" });
        foreach (var invalid in new[] { oneSided, Replace(1,tasks[1] with { Deliverable=" " }),
            Replace(0,tasks[0] with { DependsOn=["unknown"] }), Replace(0,tasks[0] with { DependsOn=["release"] }),
            Replace(3,tasks[3] with { DependsOn=[] }) })
            await Call(client,"plan_preview",new { coordinator,tasks=invalid },true,ct);
        await Call(client,"plan_preview",new { coordinator, collaboration="delegated",tasks=oneSided },ct:ct);
        Check(!Directory.EnumerateFileSystemEntries(root).Any(),"invalid preview created project state");
        var args = new { project="浏览器桌面",plan="按接口分工",context="工程沙盘",workspace=root,coordinator,collaboration="joint" };
        var rejected = await Call(client,"plan_draft",new { args.project,args.plan,args.context,args.workspace,
            coordinator,args.collaboration,tasks=oneSided },true,ct);
        Check(rejected.GetString()!.Contains("共同开发"),"draft omitted ownership validation");
        var runs = await Call(client,"plan_runs",new { workspace=root },ct:ct);
        Check(runs.GetArrayLength()==0,"invalid draft was saved");
        var draft = await Call(client,"plan_draft",new { args.project,args.plan,args.context,args.workspace,
            coordinator,args.collaboration,tasks=preview.GetProperty("tasks") },ct:ct);
        var items = draft.GetProperty("content").GetProperty("tasks").Deserialize<WorkItem[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Check(items.Select(t=>t.Id).SequenceEqual(read.Tasks.Select(t=>t.Id)),"preview IDs changed at save");
        foreach (var (item,row) in items.Zip(read.Tasks))
            Check(item.Assignee==row.Assignee && item.DependsOn!.SequenceEqual(row.DependsOn!) && item.Acceptance==row.Acceptance &&
                item.Instruction.Contains(row.Instruction) && item.Instruction.Contains(row.Deliverable!),"approved work differed from the preview");
        Console.WriteLine("PASS joint and delegated planning, read-only UTF-8 CLI/MCP parity, parallel work and handoffs, invalid ownership/outputs/dependencies rejected, approved tasks preserved.");
    }

    private static async Task<JsonElement> StdinPreview(string exe,string root,object input,CancellationToken ct)
    {
        var start = new ProcessStartInfo(exe,"--plan-preview") { UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false) };
        using var proc = Process.Start(start)!;
        Task<string> stdout = proc.StandardOutput.ReadToEndAsync(ct), stderr = proc.StandardError.ReadToEndAsync(ct);
        await proc.StandardInput.WriteAsync(JsonSerializer.Serialize(input,new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        proc.StandardInput.Close();
        await proc.WaitForExitAsync(ct);
        Check(proc.ExitCode==0,"--plan-preview failed: "+await stderr);
        return JsonSerializer.Deserialize<JsonElement>(await stdout);
    }
}
