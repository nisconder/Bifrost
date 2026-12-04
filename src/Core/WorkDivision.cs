namespace HarnessBridge;

public sealed record PlannedTask(string Id, string Assignee, string Instruction, string Acceptance,
    string[]? DependsOn = null, string? Deliverable = null, string? Kind = null);
public sealed record PlanHandoff(string FromTask, string FromAssignee, string ToTask, string ToAssignee, string Deliverable);
public sealed record DivisionPreview(string Collaboration, string Coordinator, PlannedTask[] Tasks,
    string[] ReadyAtStart, PlanHandoff[] Handoffs);

public static class WorkDivision
{
    public static DivisionPreview Preview(PlannedTask[] tasks, string? collaboration = null, string coordinator = "lead")
    {
        coordinator = ProjectStore.Name(coordinator);
        bool single=tasks is [{ } only] && only.Assignee!=coordinator;
        collaboration??=single?"delegated":"joint";
        if (collaboration is not ("joint" or "delegated"))
            throw new ArgumentException("collaboration 应为 joint（共同开发）或 delegated（委派）。");

        var validated = ProjectStore.ValidateTasks(AsWorkItems(tasks));
        var rows = new PlannedTask[validated.Length];
        for (int i = 0; i < validated.Length; i++)
        {
            var work = validated[i];
            var source = tasks[i];
            if (single && collaboration=="delegated")
                source=source with {Deliverable=source.Deliverable??work.Acceptance,Kind=source.Kind??"produce"};
            if (string.IsNullOrWhiteSpace(source.Deliverable))
                throw new ArgumentException($"任务 {work.Id} 缺少 deliverable。请写出接收人能检查的产物或接口。");
            if (source.Kind is not ("produce" or "integrate" or "verify"))
                throw new ArgumentException($"任务 {work.Id} 的 kind 应为 produce、integrate 或 verify。");
            if (source.Kind == "integrate" && work.DependsOn!.Length == 0)
                throw new ArgumentException($"集成任务 {work.Id} 应在 dependsOn 中列出要集成的上游任务。");
            rows[i] = source with { Id = work.Id, Assignee = work.Assignee, DependsOn = work.DependsOn };
        }

        if (!rows.Any(t => t.Assignee != coordinator))
            throw new ArgumentException("请把远端成员实际负责的交付列为单独任务。");
        if (collaboration == "joint")
        {
            var owners = rows.Where(t => t.Kind is "produce" or "integrate").Select(t => t.Assignee).ToHashSet();
            if (!owners.Contains(coordinator) || !owners.Any(a => a != coordinator))
                throw new ArgumentException($"共同开发需要 {coordinator} 与至少一位远端成员各自负责具体的制作或集成交付。若用户明确要求单方执行、另一方仅验收，使用 delegated。");
        }

        var byId = rows.ToDictionary(t => t.Id);
        var handoffs = (from next in rows
                        from id in next.DependsOn!
                        let prior = byId[id]
                        where prior.Assignee != next.Assignee
                        select new PlanHandoff(prior.Id, prior.Assignee, next.Id, next.Assignee, prior.Deliverable!)).ToArray();
        if (collaboration=="joint" && rows.Any(t=>t.Kind=="integrate"))
        {
            bool IncludesPeer(PlannedTask integration)
            {
                var pending=new Stack<string>(integration.DependsOn!);
                var seen=new HashSet<string>();
                while (pending.TryPop(out var id))
                {
                    if (!seen.Add(id)) continue;
                    var input=byId[id];
                    if (input.Assignee!=integration.Assignee) return true;
                    foreach (var need in input.DependsOn!) pending.Push(need);
                }
                return false;
            }
            if (!rows.Where(t=>t.Kind=="integrate").Any(IncludesPeer))
                throw new ArgumentException("共同开发的集成任务缺少其他负责人的上游交付，请明确交接依赖。");
        }
        return new(collaboration, coordinator, rows, rows.Where(t => t.DependsOn!.Length == 0).Select(t => t.Id).ToArray(), handoffs);
    }

    public static WorkItem[] ForDraft(PlannedTask[] tasks,string? collaboration,string coordinator) =>
        ForDraft(tasks,collaboration,coordinator,out _);

    public static WorkItem[] ForDraft(PlannedTask[] tasks, string? collaboration, string coordinator,out DivisionPreview? division)
    {
        // Clients predating structured planning send only the five original WorkItem fields.
        division=collaboration is not null || (tasks?.Any(t => t?.Kind is not null || t?.Deliverable is not null) ?? false)
            ? Preview(tasks!,collaboration,coordinator) : null;
        return AsWorkItems(division?.Tasks ?? tasks);
    }

    private static WorkItem[] AsWorkItems(PlannedTask[]? tasks)
    {
        if (tasks is null || tasks.Length == 0) throw new ArgumentException("计划至少需要一项工作。");
        return tasks.Select(t =>
        {
            if (t is null) throw new ArgumentException("任务不能为空。");
            var instruction = ProjectStore.Body(t.Instruction);
            if (t.Deliverable is not null) instruction += "\n\n交付物：" + t.Deliverable;
            return new WorkItem(t.Id, t.Assignee, instruction, t.Acceptance, t.DependsOn);
        }).ToArray();
    }
}
