using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HarnessBridge.Mcp;

[McpServerToolType]
public sealed class ProjectTools
{
    [McpServerTool(Name="bridge_capabilities",ReadOnly=true,Destructive=false,Idempotent=true,OpenWorld=false),
     Description("查看宿主身份、任务库目录、已加载的 Core 构建编号及宿主支持的协作能力。")]
    public static HarnessHost Capabilities(LaunchOptions options) => HarnessHost.Describe(options.Side)
        with { DataRoot=Path.GetFullPath(ProjectCoordinator.DataRoot(options)) };

    [McpServerTool(Name="work_listen"),Description("在当前已启动的 MCP 工作聊天按 workspace 等待本宿主已批准的任务。唯一角色自动匹配，多角色时填 agent。返回 participant.member 后使用 work_next。timeout 可以续等。")]
    public static Task<WorkOffer> Listen(PlanDispatch dispatch,string workspace,string? agent=null,int waitSeconds=25,CancellationToken ct=default)
        => Run(()=>dispatch.ListenAsync(workspace,agent,waitSeconds,ct));

    // Surface actionable workflow conflicts to the agent so it can recover in the same turn.
    internal static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name="project_join"), Description("加入同机项目。每个聊天使用独立的 agent 名，多个同类宿主也能加入。记住返回的 member 用于后续工具。重启后用相同 project 和 agent 恢复。")]
    public static Task<ProjectMember> Join(ProjectCoordinator coordination,string project,string agent,CancellationToken ct=default)
        => Run(() => coordination.JoinAsync(project,agent,ct));

    [McpServerTool(Name="project_plan"), Description("将已确认的计划发布到原项目板。Antigravity 给成员 codex 派工时填工程绝对目录 workspace，桥会自动唤起该工程的 Codex 聊天。返回 dispatch 后继续 work_next 等候原作者交付。普通共享板只通知已加入成员。")]
    public static Task<ProjectChange> Plan(ProjectCoordinator coordination,string member,string plan,string context,WorkItem[] tasks,string? workspace=null,string? reasoningEffort=null,CancellationToken ct=default)
        => Run(() => coordination.PublishAsync(member,plan,context,tasks,ct,workspace,reasoningEffort));

    [McpServerTool(Name="project_context"), Description("读取已定计划、共享事实、所有任务及结果、成员和与你有关的阻塞问题。恢复原工作时查看此快照，再调用 work_next。")]
    public static Task<ProjectView> Context(ProjectCoordinator coordination,string member,CancellationToken ct=default)
        => Run(() => coordination.ContextAsync(member,ct));

    [McpServerTool(Name="project_send"), Description("自主发送与项目相关的消息。to 指定成员；省略 to 会把决定、文件、测试结果等追加到所有成员和后续任务可读的共享上下文。重试使用相同 key 和正文。")]
    public static Task<ProjectChange> Send(ProjectCoordinator coordination,string member,string key,string text,string? to=null,string? taskId=null,
        [Description("原负责人可附 files（path、sha256）。宿主确实拒绝 work_finish 时填 finishPermissionDenied=true。此消息保留任务状态。")] TaskEvidence? evidence=null,CancellationToken ct=default)
        => Run(() => coordination.SendAsync(member,key,text,to,taskId,ct,evidence));

    [McpServerTool(Name="work_assign"), Description("在已定计划内增派具体工作给指定成员。传入唯一任务 id、assignee、instruction、acceptance 和已有依赖 dependsOn。受派成员离线时也会保存。需要等待委派结果时用 work_defer。")]
    public static Task<ProjectChange> Assign(ProjectCoordinator coordination,string member,WorkItem task,CancellationToken ct=default)
        => Run(() => coordination.AssignAsync(member,task,ct));

    [McpServerTool(Name="work_rework"),Description("原协调者按任务号把失败用例退回原负责人，沿用原工程、票据和聊天。completionEvent 取最近一次实际交付的事件号，相同反馈重试只登记一次。")]
    public static Task<ProjectChange> Rework(ProjectCoordinator coordination,string member,string taskId,long completionEvent,string feedback,CancellationToken ct=default)
        => Run(()=>coordination.ReworkAsync(member,taskId,completionEvent,feedback,ct));

    [McpServerTool(Name="work_next"), Description("领取/恢复一项本人的可做任务，同时收取定向消息。没有事件时阻塞等待。优先处理 question，用 work_answer 回答。处理完这批事件才把返回的 cursor 作为下次 after。work/resume 执行 assignment 并提交结果；events 处理后继续；timeout 续等；complete 才结束。")]
    public static Task<WorkTurn> Next(ProjectCoordinator coordination,string member,long? after=null,int waitSeconds=25,CancellationToken ct=default)
        => Run(() => coordination.NextAsync(member,after,waitSeconds,ct));

    [McpServerTool(Name="work_finish"), Description("按验收条件完成自己已领取的任务。result 给出实际产物、文件/提交和验证结果。自动把结果共享给项目成员并解除下游依赖。")]
    public static Task<ProjectChange> Finish(ProjectCoordinator coordination,string member,string taskId,string result,TaskEvidence? evidence=null,
        [Description("返工时填 assignment.rework.requestEvent。")] long? reworkEvent=null,CancellationToken ct=default)
        => Run(() => coordination.FinishAsync(member,taskId,result,ct,evidence,reworkEvent));

    [McpServerTool(Name="work_block"), Description("正在执行的任务需要另一成员澄清时调用。写清 question、指定 to 并给稳定的 questionId。该任务暂停，问题自动送达。继续调用 work_next 处理其他任务或等待。")]
    public static Task<ProjectChange> Block(ProjectCoordinator coordination,string member,string taskId,string questionId,string to,string question,CancellationToken ct=default)
        => Run(() => coordination.BlockAsync(member,taskId,questionId,to,question,ct));

    [McpServerTool(Name="work_answer"), Description("按 questionId 答复阻塞问题。已有可执行的答复时恢复原任务；仅确认收到、权限仍待处理时传 resolved=false，保留阻塞并通知原负责人。")]
    public static Task<ProjectChange> Answer(ProjectCoordinator coordination,string member,string questionId,string answer,CancellationToken ct=default,
        [Description("答复是否已提供可以继续执行的条件。")] bool resolved=true)
        => Run(() => coordination.AnswerAsync(member,questionId,answer,ct,resolved));

    [McpServerTool(Name="work_defer"), Description("让自己正在执行的任务等候一个或多个已派发的子任务。全部完成后自动可领取并携带子任务结果。等待期间继续 work_next 处理独立工作。")]
    public static Task<ProjectChange> Defer(ProjectCoordinator coordination,string member,string taskId,string[] dependsOn,CancellationToken ct=default)
        => Run(() => coordination.DeferAsync(member,taskId,dependsOn,ct));
}
