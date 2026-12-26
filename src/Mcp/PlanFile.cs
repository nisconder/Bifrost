using System.Text.Json;

namespace HarnessBridge.Mcp;

// Compatibility entry point for existing desktop turns whose in-memory MCP catalog predates plan_draft.
internal static class PlanFile
{
    private sealed record DraftArgs(string Project,string Plan,string Context,PlannedTask[] Tasks,ChatTarget[]? Targets,
        string Coordinator="lead",string? DraftId=null,int? BaseRevision=null,string? Workspace=null,string? Collaboration=null,string? WorkspaceAccess=null,string? ReasoningEffort=null,string? Model=null);
    private sealed record PreviewArgs(PlannedTask[] Tasks,string? Collaboration=null,string Coordinator="lead");
    private sealed record FolderArgs(string Workspace,string Agent="builder",string? Host=null);
    private sealed record ExecuteArgs(string? DraftId,int? Revision,string? Project=null,string? Workspace=null,string? ReasoningEffort=null);
    private sealed record StatusArgs(string DraftId);
    private sealed record ResumeArgs(string DraftId,string Agent);
    private sealed record ReworkArgs(string Member,string TaskId,long CompletionEvent,string Feedback);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<int> PreviewAsync()
    {
        try
        {
            var input = await JsonSerializer.DeserializeAsync<PreviewArgs>(Console.OpenStandardInput(),Json)
                ?? throw new ArgumentException("缺少计划输入。");
            var result = WorkDivision.Preview(input.Tasks,input.Collaboration,input.Coordinator);
            await JsonSerializer.SerializeAsync(Console.OpenStandardOutput(),result,Json);
            return 0;
        }
        catch (Exception e) when (e is ArgumentException or JsonException)
        { Console.Error.WriteLine(e.Message); return 1; }
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        string side = "codex";
        if (args is [_, .., "--side", var host]) { side = host; args = args[..^2]; }
        if (args is not [_,var action,var source,..,"--data",var data] || !Path.IsPathFullyQualified(data)) return 2;

        // A query must never create the project coordinator or a missing catalog.
        if (args[0]=="--plan-query")
        {
            if (action=="targets" ? args.Length is not (6 or 7) : args.Length!=5 || action is not ("runs" or "status")) return 2;
            return Output(PlanDispatch.ReadWorkspace(data, action, source, args.Length>5 ? args[3] : "builder",
                args.Length==7 ? args[4] : null, side));
        }
        if (args.Length!=5 || side is not ("codex" or "antigravity")) return 2;
        string input=source=="-" ? await Console.In.ReadToEndAsync() : await File.ReadAllTextAsync(source);
        var options=new LaunchOptions(side,"default",Path.GetFullPath(data),null);
        await using var projects=new ProjectCoordinator(options);
        var dispatch=new PlanDispatch(options,projects);
        T Read<T>() => JsonSerializer.Deserialize<T>(input,Json) ?? throw new ArgumentException("缺少计划输入。");
        switch (action)
        {
            case "draft":
                var d=Read<DraftArgs>();
                return Output(dispatch.Draft(d.Project,d.Plan,d.Context,WorkDivision.ForDraft(d.Tasks,d.Collaboration,d.Coordinator,out var division),
                    d.Targets,d.Coordinator,d.DraftId,d.BaseRevision,d.Workspace,division,d.WorkspaceAccess,d.ReasoningEffort,d.Model));
            case "targets":
                var folder=Read<FolderArgs>();
                return Output(dispatch.Targets(folder.Workspace,folder.Agent,folder.Host));
            case "runs": return Output(dispatch.Runs(Read<FolderArgs>().Workspace));
            case "execute":
                var a=Read<ExecuteArgs>();
                if (a is { Project:null, Workspace:null, DraftId:{} id, Revision:{} revision })
                    return Output(dispatch.Confirm(id,revision,a.ReasoningEffort));
                if (a is { Project:{} project, Workspace:{} workspace, DraftId:null, Revision:null })
                    return Output(await dispatch.ConfirmPublishedAsync(project,workspace,CancellationToken.None,a.ReasoningEffort));
                throw new ArgumentException("提供 draftId、revision 或原 project、workspace。");
            case "status": return Output(dispatch.Status(Read<StatusArgs>().DraftId));
            case "rework":
                var r=Read<ReworkArgs>();
                return Output(await projects.ReworkAsync(r.Member,r.TaskId,r.CompletionEvent,r.Feedback,CancellationToken.None));
            case "resume" or "retry":
                var request=Read<ResumeArgs>();
                return Output(action=="resume" ? dispatch.Resume(request.DraftId,request.Agent) : dispatch.Retry(request.DraftId,request.Agent));
            default: return 2;
        }
    }

    private static int Output(object value)
    {
        Console.WriteLine(JsonSerializer.Serialize(value,Json));
        return 0;
    }
}
