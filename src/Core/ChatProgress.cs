namespace HarnessBridge;

public sealed record ChatWork(string TaskId,string Owner,string? Host,string State,string? DeliveryState,
    string? TargetChat,string? ChatUrl,DateTimeOffset? DeliveryAt,ObservedWork? LastAction,string? Blocker,long? CompletionEvent,
    ArtifactFile[] Files,string? Result)
{
    public string? PreviousBlocker { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PiWorkspace { get; init; }
}

public sealed record ChatProgress(string State,string? DetailsPage,List<ChatWork> Work,string? OriginWorkspace,string? CodexWorkspaceAccess)
{
    internal static ChatProgress For(PlanProgress run)
    {
        var rows=new List<ChatWork>();
        var tasks=run.Tasks??[];
        var actions=run.Activity?.LastActions.ToDictionary(a=>a.TaskId);
        foreach (var work in tasks)
        {
            var task=work.Task;
            var peer=run.Deliveries.FirstOrDefault(d=>d.Agent==task.Assignee);
            var last=actions?.GetValueOrDefault(task.Id);
            var question=run.Activity?.Questions.LastOrDefault(q=>q.Question.TaskId==task.Id && q.QuestionEvent>=(work.Timing?.Claimed?.Event??long.MaxValue));
            string? blocker=question is {AnswerEvent:null}?question.Question.Question:null;
            var pi=peer?.Pi?.Receipts?.GetValueOrDefault(task.Id);
            if (work.State!="done" && pi?.Issue is {} stopped) blocker=stopped;
            if (work.State!="done" && peer?.StartDenied is {} denial)
                blocker=$"{denial.Server}/work_start 权限检查被宿主拒绝，步骤 {denial.HostStep}。";
            if (work.State!="done" && run.Activity?.AwaitingFinishPermission.Contains(task.Id)==true)
                blocker="负责人报告 work_finish 权限被拒绝。";
            if (work.State!="done" && peer?.State=="settings_blocked" && (peer.Pi is null || peer.Pi.RefusedTask==task.Id)) blocker=peer.Detail;
            string state=work.State switch
            {
                "done"=>"已交付",
                _ when blocker is not null=>"阻塞",
                "running"=>"已领取",
                "blocked"=>"阻塞",
                _ when tasks.Any(t=>task.DependsOn?.Contains(t.Task.Id)==true && t.State!="done")=>"等待依赖",
                _ when work.Timing?.Claimed is not null=>"待原负责人续办",
                _=>"待领取"
            };
            string? result=work.Result;
            if (result?.Length>400) result=result[..400]+"…";
            rows.Add(new(task.Id,task.Assignee,peer?.Host??run.Activity?.Members.FirstOrDefault(m=>m.Name==task.Assignee)?.Host,
                state,peer?.Pi is null ? peer?.State : work.State switch
                {
                    "done"=>"complete","running"=>"started","blocked"=>"blocked",
                    _ when peer.Pi.RefusedTask==task.Id=>"settings_blocked",
                    _ when work.Timing?.Ready is null=>"waiting_dependency",
                    _=>pi is null?"awaiting_join":"sent"
                },peer?.ConversationId??peer?.GrokDesktop?.Chat??peer?.GrokStandbyChat??(task.Assignee==run.Coordinator?run.CoordinatorConversationId:null),
                peer?.CodexChatUrl,peer?.Pi is null?peer?.SentAt:pi?.At,last,blocker,
                work.State=="done"?work.Timing?.Completed?.Event:null,work.Evidence?.Files??[],result)
                {PiWorkspace=pi?.ReportedWorkspace,PreviousBlocker=state=="待原负责人续办" && question?.AnswerEvent is not null
                    ?question.Question.Question[..Math.Min(400,question.Question.Question.Length)]:null});
        }
        return new(run.State,run.Display?.Page,rows,run.Display?.AntigravityWorkspace,run.Display?.WorkspaceAccess);
    }
}
