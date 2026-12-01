using System.Text.Json;

namespace HarnessBridge;

public static class AntigravityWorkspaceHook
{
    public static async Task ObserveAsync(Stream input,string dataRoot,string profile)
    {
        using var document=await JsonDocument.ParseAsync(input);
        var root=document.RootElement;
        if (root.ValueKind!=JsonValueKind.Object) return;
        string? Field(string key) => root.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String ? v.GetString() : null;
        if (!Guid.TryParseExact(Field("conversationId"),"D",out var id) || id==Guid.Empty) return;
        // The same personal plugin may also be loaded by the CLI or IDE. Only the App can receive our sidecar messages.
        string brain=Path.Combine(profile,".gemini","antigravity","brain",id.ToString("D"));
        string? artifact=Field("artifactDirectoryPath"),transcript=Field("transcriptPath");
        static bool Same(string? actual,string expected) => !string.IsNullOrEmpty(actual) && Path.IsPathFullyQualified(actual)
            && StringComparer.OrdinalIgnoreCase.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(actual)),expected);
        if (!Same(artifact,brain) && !Same(transcript,Path.Combine(brain,".system_generated","logs","transcript.jsonl"))) return;
        string chat=id.ToString("D");
        List<string>? folders=null;
        if (root.TryGetProperty("workspacePaths",out var paths) && paths.ValueKind==JsonValueKind.Array &&
            paths.EnumerateArray().All(p=>p.ValueKind==JsonValueKind.String && Path.IsPathFullyQualified(p.GetString()!)))
            folders=paths.EnumerateArray().Select(p=>p.GetString()!).ToList();
        DispatchCatalog? forward=null;
        if (folders is not null || Field("lastUserInput") is not null)
        {
            forward=new DispatchCatalog(dataRoot);
            forward.ObserveChat(chat,folders,Field("lastUserInput"));
        }
        bool stopped=Field("terminationReason")=="model_stop" &&
            root.TryGetProperty("fullyIdle",out var idle) && idle.ValueKind==JsonValueKind.True;
        if (forward is not null || File.Exists(Path.Combine(dataRoot,DispatchCatalog.FileName("codex"))))
            (forward ?? new DispatchCatalog(dataRoot)).ObserveWorkerIdle(chat,stopped);
        if (root.TryGetProperty("toolCall",out var call))
        {
            if (string.IsNullOrEmpty(Field("error")) && File.Exists(Path.Combine(dataRoot,DispatchCatalog.FileName("antigravity"))))
                new DispatchCatalog(dataRoot,origin:"antigravity").ObserveExecution(call,chat);
            return;
        }
        if (File.Exists(Path.Combine(dataRoot,DispatchCatalog.FileName("antigravity"))))
            new DispatchCatalog(dataRoot,origin:"antigravity").IdleCoordinator(chat,stopped);
    }

    // An upgrade can land after the original chat already stopped. Reconstruct its subscription from real tool calls.
    public static int Recover(string chat,string dataRoot,string profile)
    {
        chat=DispatchCatalog.Conversation(chat);
        var catalog=new DispatchCatalog(dataRoot,origin:"antigravity");
        int found=0;
        foreach (var call in RecordedCalls(profile,chat)) if (catalog.ObserveExecution(call,chat)) found++;
        if (found>0) catalog.IdleCoordinator(chat,true,runningOnly:true);
        return found;
    }

    private static IEnumerable<JsonElement> RecordedCalls(string profile,string chat,bool full=false)
    {
        string logs=Path.Combine(profile,".gemini","antigravity","brain",DispatchCatalog.Conversation(chat),".system_generated","logs");
        string transcript=Path.Combine(logs,full && File.Exists(Path.Combine(logs,"transcript_full.jsonl"))?"transcript_full.jsonl":"transcript.jsonl");
        if (!File.Exists(transcript)) throw new ArgumentException("找不到所指定原聊天的宿主记录。");
        using var file=new FileStream(transcript,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(file);
        while (reader.ReadLine() is { Length:>0 } line)
        {
            using var doc=JsonDocument.Parse(line);
            var e=doc.RootElement;
            if (!e.TryGetProperty("source",out var source) || source.GetString()!="MODEL" ||
                !e.TryGetProperty("tool_calls",out var calls) || calls.ValueKind!=JsonValueKind.Array) continue;
            foreach (var call in calls.EnumerateArray()) yield return call;
        }
    }

    public static async Task<PlanProgress> RestorePublishedAsync(string project,string workspace,string chat,string dataRoot,string profile)
    {
        chat=DispatchCatalog.Conversation(chat);
        string scope=ProjectCoordinator.ProjectScope(project);
        string store=Path.Combine(dataRoot,"projects",scope);
        if (!File.Exists(Path.Combine(store,"project.sqlite"))) throw new ArgumentException("找不到指定工程的原任务板。");
        var (plan,tasks)=new ProjectStore(store,true).PublishedBy("antigravity");
        string folder=DispatchCatalog.Folder(workspace);
        var json=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        JsonElement verified=default;
        string boundary="(?<![\\w/\\\\.-])"+System.Text.RegularExpressions.Regex.Escape(folder.Replace('/','\\'))+"(?=$|[\\s`'\"),，。;；])";
        if (!System.Text.RegularExpressions.Regex.IsMatch(plan.Context.Replace('/','\\'),boundary,System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidOperationException("指定目录与原任务板中的工程目录不匹配。");
        foreach (var call in RecordedCalls(profile,chat,true))
        {
            if (!DispatchCatalog.ReadBridgeCall(call,out var name,out var a) || name!="project_plan" ||
                !a.TryGetProperty("member",out var member) || member.GetString()?.Split('.',2)[0]!=scope ||
                !a.TryGetProperty("plan",out var body) || body.GetString()!=plan.Plan ||
                !a.TryGetProperty("context",out var context) || context.GetString()!=plan.Context ||
                !a.TryGetProperty("tasks",out var items)) continue;
            var actual=ProjectStore.ValidateTasks(items.Deserialize<WorkItem[]>(json)!);
            if (JsonSerializer.Serialize(actual)==JsonSerializer.Serialize(tasks)) { verified=call.Clone(); break; }
        }
        if (verified.ValueKind==JsonValueKind.Undefined) throw new InvalidOperationException("原聊天的真实发布记录、工程目录和冻结分工未同时匹配。");
        var options=new LaunchOptions("antigravity","default",dataRoot,null);
        await using var coordinator=new ProjectCoordinator(options);
        var run=await new PlanDispatch(options,coordinator).ConfirmPublishedAsync(project,workspace,CancellationToken.None);
        var catalog=new DispatchCatalog(dataRoot,origin:"antigravity");
        if (!catalog.ObserveExecution(verified,chat)) throw new InvalidOperationException("原工程已关联其他发起聊天。");
        catalog.IdleCoordinator(chat,true);
        return run.Progress;
    }
}
