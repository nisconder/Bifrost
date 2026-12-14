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

    internal static int Query(string[] args)
    {
        string side="codex";
        if (args.Length>=3 && args[^2]=="--side") { side=args[^1]; args=args[..^2]; }
        bool targets=args.Length is 6 or 7 && args[1]=="targets" && args[^2]=="--data";
        bool runs=args.Length==5 && args[1] is ("runs" or "status") && args[3]=="--data";
        if ((!targets && !runs) || !Path.IsPathFullyQualified(args[^1])) return 2;
        try
        {
            var result=PlanDispatch.ReadWorkspace(args[^1],args[1],args[2],targets?args[3]:"builder",targets && args.Length==7?args[4]:null,side);
            Console.WriteLine(JsonSerializer.Serialize(result,Json));
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        string side="codex";
        if (args.Length>=3 && args[^2]=="--side") { side=args[^1]; args=args[..^2]; }
        if (side is not ("codex" or "antigravity")) return 2;
        if (args.Length!=5 || args[3]!="--data" || !Path.IsPathFullyQualified(args[4])) return 2;
        try
        {
            string input=args[2]=="-"?await Console.In.ReadToEndAsync():await File.ReadAllTextAsync(args[2]);
            var options=new LaunchOptions(side,"default",Path.GetFullPath(args[4]),null);
            await using var projects=new ProjectCoordinator(options);
            var dispatch=new PlanDispatch(options,projects);
            T Read<T>() => JsonSerializer.Deserialize<T>(input,Json) ?? throw new ArgumentException("缺少计划输入。");
            object result;
            switch (args[1])
            {
                case "draft":
                    var d=Read<DraftArgs>();
                    result=dispatch.Draft(d.Project,d.Plan,d.Context,WorkDivision.ForDraft(d.Tasks,d.Collaboration,d.Coordinator,out var division),
                        d.Targets,d.Coordinator,d.DraftId,d.BaseRevision,d.Workspace,division,d.WorkspaceAccess,d.ReasoningEffort,d.Model);
                    break;
                case "targets":
                    var folder=Read<FolderArgs>();
                    result=dispatch.Targets(folder.Workspace,folder.Agent,folder.Host);
                    break;
                case "runs":
                    result=dispatch.Runs(Read<FolderArgs>().Workspace);
                    break;
                case "execute":
                    var a=Read<ExecuteArgs>();
                    if (a.Project is null && a.Workspace is null && a.DraftId is not null && a.Revision.HasValue)
                        result=dispatch.Confirm(a.DraftId,a.Revision.Value,a.ReasoningEffort);
                    else if (a.Project is not null && a.Workspace is not null && a.DraftId is null && a.Revision is null)
                        result=await dispatch.ConfirmPublishedAsync(a.Project,a.Workspace,CancellationToken.None,a.ReasoningEffort);
                    else throw new ArgumentException("提供 draftId、revision 或原 project、workspace。");
                    break;
                case "status":
                    result=dispatch.Status(Read<StatusArgs>().DraftId);
                    break;
                case "rework":
                    var review=Read<ReworkArgs>();
                    result=await projects.ReworkAsync(review.Member,review.TaskId,review.CompletionEvent,review.Feedback,CancellationToken.None);
                    break;
                case "resume":
                    var resume=Read<ResumeArgs>();
                    result=dispatch.Resume(resume.DraftId,resume.Agent);
                    break;
                case "retry":
                    var retry=Read<ResumeArgs>();
                    result=dispatch.Retry(retry.DraftId,retry.Agent);
                    break;
                default: return 2;
            }
            Console.WriteLine(JsonSerializer.Serialize(result,Json));
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
    }
}
