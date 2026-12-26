namespace HarnessBridge;

public sealed record PlannedTask(string Id, string Assignee, string Instruction, string Acceptance,
    string[]? DependsOn = null, string? Deliverable = null, string? Kind = null);
public sealed record PlanHandoff(string FromTask, string FromAssignee, string ToTask, string ToAssignee, string Deliverable);
public sealed record DivisionPreview(string Collaboration, string Coordinator, PlannedTask[] Tasks,
    string[] ReadyAtStart, PlanHandoff[] Handoffs);

public static class WorkDivision
{
    public static DivisionPreview Preview(PlannedTask[] tasks, string? collaboration = null, string coordinator = "lead") =>
        Divide(tasks,collaboration,coordinator).Preview;

    private static (DivisionPreview Preview,WorkItem[] Work) Divide(PlannedTask[] tasks,string? collaboration,string coordinator)
    {
        coordinator = ProjectStore.Name(coordinator);
        bool single=tasks is [{ } only] && only.Assignee!=coordinator;
        collaboration??=single?"delegated":"joint";
        RejectInputIf(collaboration is not ("joint" or "delegated"), "collaboration 应为 joint（共同开发）或 delegated（委派）。");

        HashSet<string>? peerInputs=collaboration=="joint" ? [] : null;
        var validated=ProjectStore.ValidateTasks(AsWorkItems(tasks),peerInputs);
        var rows=tasks.Zip(validated,(source,work)=>
        {
            if (single && collaboration=="delegated")
                source=source with {Deliverable=source.Deliverable??work.Acceptance,Kind=source.Kind??"produce"};
            if (string.IsNullOrWhiteSpace(source.Deliverable))
                throw new ArgumentException($"任务 {work.Id} 缺少 deliverable。请写出接收人能检查的产物或接口。");
            if (source.Kind is not ("produce" or "integrate" or "verify"))
                throw new ArgumentException($"任务 {work.Id} 的 kind 应为 produce、integrate 或 verify。");
            if (source.Kind == "integrate" && work.DependsOn!.Length == 0)
                throw new ArgumentException($"集成任务 {work.Id} 应在 dependsOn 中列出要集成的上游任务。");
            return source with { Id=work.Id,Assignee=work.Assignee,DependsOn=work.DependsOn };
        }).ToArray();

        // Only a delegated task without an explicit deliverable gained text during preview.
        if (single && tasks[0].Deliverable is null) validated[0]=AsWorkItem(rows[0]);
        RejectInputIf(!rows.Any(t => t.Assignee != coordinator), "请把远端成员实际负责的交付列为单独任务。");
        if (peerInputs is not null)
        {
            var owners = rows.Where(t => t.Kind is "produce" or "integrate").Select(t => t.Assignee).ToHashSet();
            if (!owners.Contains(coordinator) || owners.Count<2)
                throw new ArgumentException($"共同开发需要 {coordinator} 与至少一位远端成员各自负责具体的制作或集成交付。若用户明确要求单方执行、另一方仅验收，使用 delegated。");
            RejectInputIf(rows.Any(t=>t.Kind=="integrate") && !rows.Any(t=>t.Kind=="integrate" && peerInputs.Contains(t.Id)),
                "共同开发的集成任务缺少其他负责人的上游交付，请明确交接依赖。");
        }

        var byId = rows.ToDictionary(t => t.Id);
        var handoffs = (from next in rows
                        from id in next.DependsOn!
                        let prior = byId[id]
                        where prior.Assignee != next.Assignee
                        select new PlanHandoff(prior.Id, prior.Assignee, next.Id, next.Assignee, prior.Deliverable!)).ToArray();
        var ready=rows.Where(t=>t.DependsOn!.Length==0).Select(t=>t.Id).ToArray();
        return (new(collaboration,coordinator,rows,ready,handoffs),validated);
    }

    public static WorkItem[] ForDraft(PlannedTask[] tasks,string? collaboration,string coordinator) =>
        ForDraft(tasks,collaboration,coordinator,out _);

    public static WorkItem[] ForDraft(PlannedTask[] tasks, string? collaboration, string coordinator,out DivisionPreview? division)
    {
        // Clients predating structured planning send only the five original WorkItem fields.
        (division,var work)=collaboration is not null || tasks?.Any(t=>t?.Kind is not null || t?.Deliverable is not null)==true
            ? Divide(tasks!,collaboration,coordinator) : (null,AsWorkItems(tasks));
        return work;
    }

    private static WorkItem[] AsWorkItems(PlannedTask[]? tasks) => tasks is {Length:>0}
        ? Array.ConvertAll(tasks,AsWorkItem) : throw new ArgumentException("计划至少需要一项工作。");

    private static WorkItem AsWorkItem(PlannedTask t) => t is null ? throw new ArgumentException("任务不能为空。") :
        new(t.Id,t.Assignee,ProjectStore.Body(t.Instruction)+(t.Deliverable is {} file ? "\n\n交付物："+file : null),
            t.Acceptance,t.DependsOn);
}
