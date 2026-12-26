namespace HarnessBridge;

public static class AntigravityWorkspaceHook
{
    public static async Task ObserveAsync(Stream input,string dataRoot,string profile)
    {
        using var document=await JsonDocument.ParseAsync(input);
        var root=document.RootElement;
        if (BridgeId.Chat(root.Text("conversationId")) is not {} chat) return;
        // The same personal plugin may also be loaded by the CLI or IDE. Only the App can receive our sidecar messages.
        string brain=Path.Combine(profile,".gemini","antigravity","brain",chat);
        bool Matches(string field,string expected) => root.Text(field) is {} path && Path.IsPathFullyQualified(path) &&
            StringComparer.OrdinalIgnoreCase.Equals(DispatchCatalog.Folder(path),expected);
        if (!Matches("artifactDirectoryPath",brain) && !Matches("transcriptPath",Transcript(profile,chat))) return;
        List<string>? folders=null;
        if (root.Child("workspacePaths") is {ValueKind:JsonValueKind.Array} paths &&
            paths.EnumerateArray().All(p=>p.ValueKind==JsonValueKind.String && Path.IsPathFullyQualified(p.GetString()!)))
            folders=paths.EnumerateArray().Select(p=>p.GetString()!).ToList();
        bool stopped=root.Text("terminationReason")=="model_stop" && root.Child("fullyIdle").ValueKind==JsonValueKind.True;
        var prompt=root.Text("lastUserInput");
        if (folders is not null || prompt is not null || File.Exists(Path.Combine(dataRoot,DispatchCatalog.FileName("codex"))))
            new DispatchCatalog(dataRoot).ObserveChat(chat,folders,prompt,stopped);
        if (!File.Exists(Path.Combine(dataRoot,DispatchCatalog.FileName("antigravity")))) return;
        if (!root.TryGetProperty("toolCall",out var call))
            new DispatchCatalog(dataRoot,origin:"antigravity").IdleCoordinator(chat,stopped);
        else if (string.IsNullOrEmpty(root.Text("error")))
            new DispatchCatalog(dataRoot,origin:"antigravity").ObserveExecution(call,chat);
    }

    // An upgrade can land after the original chat already stopped. Reconstruct its subscription from real tool calls.
    public static int Recover(string chat,string dataRoot,string profile)
    {
        chat=DispatchCatalog.Conversation(chat);
        var catalog=new DispatchCatalog(dataRoot,origin:"antigravity");
        int found=RecordedCalls(profile,chat).Count(call => catalog.ObserveExecution(call,chat));
        if (found>0) catalog.IdleCoordinator(chat,true,runningOnly:true);
        return found;
    }

    internal static string Transcript(string profile,string chat,bool full=false)
    {
        string logs=Path.Combine(profile,".gemini","antigravity","brain",chat,".system_generated","logs");
        string extended=Path.Combine(logs,"transcript_full.jsonl");
        return full && File.Exists(extended) ? extended : Path.Combine(logs,"transcript.jsonl");
    }

    private static IEnumerable<JsonElement> RecordedCalls(string profile,string chat,bool full=false)
    {
        string transcript=Transcript(profile,chat,full);
        RejectInputIf(!File.Exists(transcript), "找不到所指定原聊天的宿主记录。");
        using var reader=new StreamReader(HostJson.OpenShared(transcript));
        while (reader.ReadLine() is { Length:>0 } line)
        {
            using var doc=JsonDocument.Parse(line);
            var e=doc.RootElement;
            if (e.OptionalString("source")=="MODEL" && e.Child("tool_calls") is {ValueKind:JsonValueKind.Array} calls)
                foreach (var call in calls.EnumerateArray()) yield return call;
        }
    }

    public static async Task<PlanProgress> RestorePublishedAsync(string project,string workspace,string chat,string dataRoot,string profile)
    {
        chat=DispatchCatalog.Conversation(chat);
        string store=ProjectCoordinator.BoardPath(dataRoot,project);
        RejectInputIf(!File.Exists(Path.Combine(store,"project.sqlite")), "找不到指定工程的原任务板。");
        var (plan,tasks)=new ProjectStore(store,true).PublishedBy("antigravity");
        string folder=DispatchCatalog.Folder(workspace);
        string scope=Path.GetFileName(store);
        string boundary="(?<![\\w/\\\\.-])"+Regex.Escape(folder.Replace('/','\\'))+"(?=$|[\\s`'\"),，。;；])";
        RejectStateIf(!Regex.IsMatch(plan.Context.Replace('/','\\'),boundary,RegexOptions.IgnoreCase),
            "指定目录与原任务板中的工程目录不匹配。");
        string frozen=JsonSerializer.Serialize(tasks);
        bool Matches(JsonElement call) => DispatchCatalog.ReadBridgeCall(call,out var name,out var a) && name=="project_plan" &&
            a.OptionalString("member")?.Split('.',2)[0]==scope && a.OptionalString("plan")==plan.Plan &&
            a.OptionalString("context")==plan.Context && a.TryGetProperty("tasks",out var items) &&
            JsonSerializer.Serialize(ProjectStore.ValidateTasks(items.Deserialize<WorkItem[]>(JsonSerializerOptions.Web)!))==frozen;
        // The transcript reader owns its documents. Retain only the matching call.
        var verified=RecordedCalls(profile,chat,true).Where(Matches).Select(c=>c.Clone()).FirstOrDefault();
        RejectStateIf(verified.ValueKind==JsonValueKind.Undefined, "原聊天的真实发布记录、工程目录和冻结分工未同时匹配。");
        var options=new LaunchOptions("antigravity","default",dataRoot,null);
        await using var coordinator=new ProjectCoordinator(options);
        var run=await new PlanDispatch(options,coordinator).ConfirmPublishedAsync(project,workspace,CancellationToken.None);
        var catalog=new DispatchCatalog(dataRoot,origin:"antigravity");
        RejectStateIf(!catalog.ObserveExecution(verified,chat), "原工程已关联其他发起聊天。");
        catalog.IdleCoordinator(chat,true);
        return run.Progress;
    }
}
