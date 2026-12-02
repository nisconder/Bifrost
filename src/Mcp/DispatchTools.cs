using System.ComponentModel;
using ModelContextProtocol.Server;

namespace HarnessBridge.Mcp;

[McpServerToolType]
public sealed class DispatchTools
{
    [McpServerTool(Name="plan_preview",ReadOnly=true,Destructive=false,Idempotent=true,OpenWorld=false),
     Description("展示首次计划前只读核对负责人、产物、依赖和验收。joint 用于双方制作或集成，delegated 用于委派。写稿和模型试用也走同一桌面派工路径。将相同 collaboration 和 tasks 传给本服务的 plan_draft，用户确认后按 afterConfirmation 派工。")]
    public static Task<DivisionPreview> Preview(
        [Description("每项填写 id、assignee、instruction、deliverable（可核对的产物或接口）、kind（produce、integrate 或 verify）、dependsOn 和 acceptance。")] PlannedTask[] tasks,
        string collaboration="joint",string coordinator="lead")
        => ProjectTools.Run(() => Task.FromResult(WorkDivision.Preview(tasks,collaboration,coordinator)));

    [McpServerTool(Name="plan_targets",ReadOnly=true,Destructive=false,Idempotent=true),Description("按工程绝对目录、成员和宿主预览目标。AGY 的 antigravityDesktop 指明本 MCP 服务的草案和派工工具、由桥代调的原生操作及模型核验能力。此预览不会派工。其他 stdio 宿主返回 MCP 加入目标。")]
    public static Task<TargetChoice> Targets(PlanDispatch dispatch,string workspace,string agent="builder",string? host=null)
        => ProjectTools.Run(() => Task.FromResult(dispatch.Targets(workspace,agent,host)));

    [McpServerTool(Name="plan_runs"),Description("按当前工程的绝对路径列出最近二十个计划。空列表表示此目录没有登记过草案。用 plan_status 查看每项实际交付和产物。")]
    public static Task<List<WorkspaceRun>> Runs(PlanDispatch dispatch,string workspace)
        => ProjectTools.Run(() => Task.FromResult(dispatch.Runs(workspace)));

    [McpServerTool(Name=PlanDispatch.DraftTool),Description("保存待确认计划，使用已展示的 collaboration、tasks 和真实工程绝对目录 workspace。省略 targets 会按工程匹配另一端聊天。返回 afterConfirmation，用户批准本版后在同一 MCP 服务调用其中的 tool 和 arguments。")]
    public static Task<PlanProposal> Draft(PlanDispatch dispatch,string project,string plan,string context,PlannedTask[] tasks,
        ChatTarget[]? targets=null,string coordinator="lead",string? draftId=null,int? baseRevision=null,string? workspace=null,string? collaboration=null,
        [Description("Codex 需要在本工程写文件时，在计划中展示绝对目录与写入边界后填 workspace-write。纯文本协作默认沿用宿主权限。宿主仍执行自己的限制。")] string? workspaceAccess=null,
        [Description("Codex 工作聊天的思考深度，使用模型提供的档位，例如 high。inherit 沿用原聊天。Antigravity 桌面沿用目标聊天的设置。")] string? reasoningEffort=null)
        => ProjectTools.Run(() => Task.FromResult(dispatch.Draft(project,plan,context,
            WorkDivision.ForDraft(tasks,collaboration,coordinator,out var division),targets,coordinator,draftId,baseRevision,workspace,division,workspaceAccess,reasoningEffort)));

    [McpServerTool(Name=PlanDispatch.ExecuteTool),Description("在用户确认的原聊天，根据 draftId、revision 派工。Bifrost 负责通过宿主的原生接口投递到工程对话。通过旧 project_plan 发布过的工程可传 project、workspace 恢复原任务和历史交付。返回协调者 member，在本聊天持续 work_next 等待并验收，直到 complete。重复确认沿用同一票据。")]
    public static Task<ConfirmedPlan> Execute(PlanDispatch dispatch,string? draftId=null,int? revision=null,string? project=null,string? workspace=null,string? reasoningEffort=null,CancellationToken ct=default)
        => ProjectTools.Run(() => dispatch.ExecuteSelectedAsync(draftId,revision,project,workspace,ct,reasoningEffort));

    [McpServerTool(Name="plan_status"),Description("查看工程、聊天、队列前序计划、批准分工和实际交付。activity 给出提问、答复、消费状态、原作者声明的文件路径及 SHA-256、待授权任务。originalHandoff 给出按批准负责人收到的正式完成事件。最终文件需独立复验。")]
    public static Task<PlanProgress> Status(PlanDispatch dispatch,string draftId)
        => ProjectTools.Run(() => Task.FromResult(dispatch.Status(draftId)));

    [McpServerTool(Name="plan_resume"),Description("已确认的原对话收到桥内答复或依赖已完成、任务仍待领取时，用此工具续接。仅使用原聊天、原任务、原票据。返回 continuations，received 表示成员实际重新领取。重复请求合并，用 plan_status 查看进度。通信和排障都使用桥接口。")]
    public static Task<PlanProgress> Resume(PlanDispatch dispatch,string draftId,string agent)
        => ProjectTools.Run(() => Task.FromResult(dispatch.Resume(draftId,agent)));

    [McpServerTool(Name="work_start"),Description("Codex 或 Antigravity 的目标聊天凭派工消息中的 ticket 报到，再用 work_next 领取原任务、work_finish 回传结果。")]
    public static Task<ProjectMember> Start(PlanDispatch dispatch,string ticket,CancellationToken ct=default)
        => ProjectTools.Run(() => dispatch.StartAsync(ticket,ct));

    [McpServerTool(Name="plan_retry"),Description("已核实目标未开始处理，且启动回执不明或长时间未确认时，重发指定成员的同一张启动票。先查看 plan_status；正常等待、已接单或已完成时无需重发。")]
    public static Task<PlanProgress> Retry(PlanDispatch dispatch,string draftId,string agent)
        => ProjectTools.Run(() => Task.FromResult(dispatch.Retry(draftId,agent)));
}
