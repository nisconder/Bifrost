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
        string? collaboration=null,string coordinator="lead")
        => ProjectTools.Run(() => Task.FromResult(WorkDivision.Preview(tasks,collaboration,coordinator)));

    [McpServerTool(Name="plan_targets",ReadOnly=true,Destructive=false,Idempotent=true),Description("按工程绝对目录、成员和宿主预览目标。Pi 用 host=pi，workspace 必须是发起聊天当前打开的工程根目录。宿主只提供一个根时可自动采用。pi.model 和 pi.effort 是会话观测值，工程选择见 pi.preferences。仅派给 Pi 且未指定设置时，choose_in_panel 表示先用当前工程的面板选模，保存后重读。plan_draft 沿用此 target。AGY 的 antigravityDesktop 描述原生投递和模型核验能力。Grok 桌面查看 grokDesktop.state。其他 stdio 宿主返回 MCP 加入目标。")]
    public static Task<TargetChoice> Targets(PlanDispatch dispatch,McpServer server,string? workspace=null,
        string agent="builder",string? host=null,CancellationToken ct=default)
        => ProjectTools.Run(async () =>
        {
            if (host=="pi" || (host is null && agent=="pi"))
                workspace=await PiWorkspace.ResolveAsync(server,workspace,ct);
            return dispatch.Targets(workspace??throw new ArgumentException("请传入当前工程绝对目录 workspace。"),agent,host);
        });

    [McpServerTool(Name="plan_runs"),Description("按当前工程的绝对路径列出最近二十个计划。空列表表示此目录没有登记过草案。用 plan_status 查看每项实际交付和产物。")]
    public static Task<List<WorkspaceRun>> Runs(PlanDispatch dispatch,string workspace)
        => ProjectTools.Run(() => Task.FromResult(dispatch.Runs(workspace)));

    [McpServerTool(Name=PlanDispatch.DraftTool),Description("保存待确认计划，使用已展示的 collaboration、tasks 和真实工程绝对目录 workspace。派给 Pi 时沿用 plan_targets 的 target 和 pi.workspace，必须是本聊天当前工程根目录。使用 Pi 工程偏好时省略 model 和 reasoningEffort，核对草案与 pi.preferences。勿复制会话观测值。省略 targets 会按工程匹配另一端聊天。返回 afterConfirmation，用户批准本版后在同一 MCP 服务调用其中的 tool 和 arguments。")]
    public static Task<PlanProposal> Draft(PlanDispatch dispatch,McpServer server,string project,string plan,string context,PlannedTask[] tasks,
        ChatTarget[]? targets=null,string coordinator="lead",string? draftId=null,int? baseRevision=null,string? workspace=null,string? collaboration=null,
        [Description("Codex 需要在本工程写文件时，在计划中展示绝对目录与写入边界后填 workspace-write。纯文本协作默认沿用宿主权限。宿主仍执行自己的限制。")] string? workspaceAccess=null,
        [Description("Codex 或仅派给 Pi 时的思考深度。使用宿主提供的档位，inherit 沿用原聊天。Antigravity 桌面沿用目标聊天的设置。")] string? reasoningEffort=null,
        [Description("Codex 原生模型标识或 Pi 的 provider/model。省略时使用工程面板的默认值，inherit 沿用目标聊天。")] string? model=null,CancellationToken ct=default)
        => ProjectTools.Run(async () =>
        {
            var items=WorkDivision.ForDraft(tasks,collaboration,coordinator,out var division);
            var existing=draftId is null?null:dispatch.PiWorkspaceFor(draftId);
            if (existing is not null || targets?.Any(t=>t?.Host=="pi")==true ||
                (draftId is null && coordinator!="pi" && items.Any(t=>t.Assignee=="pi") && targets?.Any(t=>t?.Agent=="pi")!=true))
                workspace=await PiWorkspace.ResolveAsync(server,workspace??existing,ct);
            return dispatch.Draft(project,plan,context,items,targets,coordinator,draftId,baseRevision,workspace,
                division,workspaceAccess,reasoningEffort,model);
        });

    [McpServerTool(Name=PlanDispatch.ExecuteTool),Description("在用户确认的原聊天按 draftId、revision 派工。旧 project_plan 可传 project、workspace 恢复原任务与交付。读取 progress.display 和 progress.chat。出现 desktop_turn_required 时，向发起聊天报告 Grok 桌面缺少此票的接单回合，保留原票。已预填或显示 Create Chat 仍属待领取。用协调者 member 通过 work_next 继续已就绪的工作，按原负责人的领取和交付回执验收。重复确认沿用同一票据。")]
    public static Task<ConfirmedPlan> Execute(PlanDispatch dispatch,McpServer server,string? draftId=null,int? revision=null,string? project=null,string? workspace=null,string? reasoningEffort=null,CancellationToken ct=default)
        => ProjectTools.Run(async () =>
        {
            await PiWorkspace.CheckExistingAsync(server,dispatch,draftId,ct);
            return await dispatch.ExecuteSelectedAsync(draftId,revision,project,workspace,ct,reasoningEffort);
        });

    [McpServerTool(Name="plan_status"),Description("查看工程、聊天、队列前序计划、批准分工和实际交付。activity 给出提问、答复、消费状态、原作者声明的文件路径及 SHA-256、待授权任务。originalHandoff 给出按批准负责人收到的正式完成事件。最终文件需独立复验。")]
    public static Task<PlanProgress> Status(PlanDispatch dispatch,string draftId)
        => ProjectTools.Run(() => Task.FromResult(dispatch.Status(draftId)));

    [McpServerTool(Name="plan_resume"),Description("已确认的原对话收到桥内答复或依赖已完成、任务仍待领取时，用此工具续接。仅使用原聊天、原任务、原票据。返回 continuations，received 表示成员实际重新领取。重复请求合并，用 plan_status 查看进度。通信和排障都使用桥接口。")]
    public static Task<PlanProgress> Resume(PlanDispatch dispatch,McpServer server,string draftId,string agent,CancellationToken ct=default)
        => ProjectTools.Run(async () =>
        {
            await PiWorkspace.CheckExistingAsync(server,dispatch,draftId,ct);
            return dispatch.Resume(draftId,agent);
        });

    [McpServerTool(Name="work_start"),Description("Codex 或 Antigravity 的目标聊天凭派工消息中的 ticket 报到，再用 work_next 领取原任务、work_finish 回传结果。")]
    public static Task<ProjectMember> Start(PlanDispatch dispatch,string ticket,CancellationToken ct=default)
        => ProjectTools.Run(() => dispatch.StartAsync(ticket,ct));

    [McpServerTool(Name="plan_retry"),Description("已核实目标未开始处理，且启动回执不明或长时间未确认时，重发指定成员的同一张启动票。先查看 plan_status；正常等待、已接单或已完成时无需重发。")]
    public static Task<PlanProgress> Retry(PlanDispatch dispatch,McpServer server,string draftId,string agent,CancellationToken ct=default)
        => ProjectTools.Run(async () =>
        {
            await PiWorkspace.CheckExistingAsync(server,dispatch,draftId,ct);
            return dispatch.Retry(draftId,agent);
        });
}
