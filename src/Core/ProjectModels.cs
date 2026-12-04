namespace HarnessBridge;

public sealed record WorkItem(string Id, string Assignee, string Instruction, string Acceptance, string[]? DependsOn = null);
public sealed record ProjectPlan(string Owner, string Plan, string Context);
public sealed record WorkMoment(long Event,DateTimeOffset? Time);
public sealed record WorkTiming(WorkMoment? Ready,WorkMoment? Claimed,WorkMoment? Completed);
public sealed record TaskReview(long CompletionEvent,long RequestEvent,string Feedback);
public sealed record WorkStatus(WorkItem Task, string CreatedBy, string State, string? Result,TaskEvidence? Evidence=null,WorkTiming? Timing=null);
public sealed record WorkQuestion(string Id, string TaskId, string AskedBy, string To, string Question, string? Answer);
public sealed record ProjectEvent(long Seq, string Kind, string From, string? To, string? TaskId, string? Reference, string Text,TaskEvidence? Evidence=null);
public sealed record AgentRole(string Name, string Host);
public sealed record ProjectView(ProjectPlan? Plan, long Revision, List<AgentRole> Members, List<WorkStatus> Tasks,
    List<ProjectEvent> SharedNotes, List<WorkQuestion> Questions,RunActivity? Activity=null);
public sealed record WorkPacket(WorkStatus Work, ProjectPlan Plan, List<ProjectEvent> SharedNotes,
    List<WorkStatus> Inputs, List<WorkQuestion> Clarifications)
{
    public string FileHandoff => "工程文件由原作者在获准目录写入。通过 evidence.files 返回路径、SHA-256 和简短测试结果。权限受限时保留原任务阻塞。";
    public TaskReview? Rework { get; init; }
}
public sealed record WorkTurn(string Status, long Cursor, WorkPacket? Assignment, List<ProjectEvent> Events)
{
    public ChatProgress? Chat { get; init; }
}
public sealed record ProjectMember(string Project, string Agent, string Member);
internal sealed record ProjectRoute(int Port, string Instance, string Token);
