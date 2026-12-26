namespace HarnessBridge;

public sealed record ChatWork(string TaskId,string Owner,string? Host,string State,string? DeliveryState,
    string? TargetChat,string? ChatUrl,DateTimeOffset? DeliveryAt,ObservedWork? LastAction,string? Blocker,long? CompletionEvent,
    ArtifactFile[] Files,string? Result)
{
    public string? PreviousBlocker { get; init; }
    [JsonIgnore(Condition=WhenWritingNull)]
    public string? PiWorkspace { get; init; }
}

public sealed record ChatProgress(string State,string? DetailsPage,List<ChatWork> Work,string? OriginWorkspace,string? CodexWorkspaceAccess)
{
    internal static ChatProgress For(PlanProgress run) => new(run.State,run.Display?.Page,
        Rows(run).Select(row=>row.Live).ToList(),run.Display?.AntigravityWorkspace,run.Display?.WorkspaceAccess);

    // Both the compact chat and the progress page use the same task dependencies and Pi receipts.
    internal static IEnumerable<(WorkStatus Work,ChatWork Live,string[] Pending,PiReceipt? Pi,string? MemberHost)> Rows(PlanProgress run)
    {
        var tasks=run.Tasks??[];
        var open=tasks.Where(t=>t.State!="done").Select(t=>t.Task.Id).ToHashSet();
        var deliveries=run.Deliveries.ToLookup(d=>d.Agent);
        var members=run.Activity?.Members.ToLookup(m=>m.Name,m=>m.Host);
        var denied=run.Activity?.AwaitingFinishPermission.ToHashSet();
        var actions=run.Activity?.LastActions.ToDictionary(a=>a.TaskId);
        var questions=run.Activity?.Questions.ToLookup(q=>q.Question.TaskId);
        foreach (var work in tasks)
        {
            var task=work.Task;
            var peer=deliveries[task.Assignee].FirstOrDefault();
            var host=members?[task.Assignee].FirstOrDefault();
            var pending=task.DependsOn?.Where(open.Contains).ToArray()??[];
            var question=questions?[task.Id].LastOrDefault(q=>q.QuestionEvent>=(work.Timing?.Claimed?.Event??long.MaxValue));
            var pi=peer?.Pi?.Receipts?.GetValueOrDefault(task.Id);
            var unanswered=question is {AnswerEvent:null}?question.Question.Question:null;
            var blocker=peer switch
            {
                _ when work.State=="done"=>unanswered,
                {State:"settings_blocked"} when peer.Pi is null || peer.Pi.RefusedTask==task.Id=>peer.Detail,
                _ when denied?.Contains(task.Id)==true=>"负责人报告 work_finish 权限被拒绝。",
                {StartDenied:{} denial}=>$"{denial.Server}/work_start 权限检查被宿主拒绝，步骤 {denial.HostStep}。",
                _=>pi?.Issue??unanswered
            };
            string state=work.State switch
            {
                "done"=>"已交付",
                _ when blocker is not null=>"阻塞",
                "running"=>"已领取",
                "blocked"=>"阻塞",
                _ when pending.Length>0=>"等待依赖",
                _ when work.Timing?.Claimed is not null=>"待原负责人续办",
                _=>"待领取"
            };
            var live=new ChatWork(task.Id,task.Assignee,peer?.Host??host,state,
                peer?.Pi is null ? peer?.State : work.State switch
                {
                    "done"=>"complete","running"=>"started","blocked"=>"blocked",
                    _ when peer.Pi.RefusedTask==task.Id=>"settings_blocked",
                    _ when work.Timing?.Ready is null=>"waiting_dependency",
                    _=>pi is null?"awaiting_join":"sent"
                },peer?.ConversationId??peer?.GrokDesktop?.Chat??peer?.GrokStandbyChat??(task.Assignee==run.Coordinator?run.CoordinatorConversationId:null),
                peer?.CodexChatUrl,peer?.Pi is null?peer?.SentAt:pi?.At,actions?.GetValueOrDefault(task.Id),blocker,
                work.State=="done"?work.Timing?.Completed?.Event:null,work.Evidence?.Files??[],
                work.Result is {Length:>400} result?result[..400]+"…":work.Result)
                {PiWorkspace=pi?.ReportedWorkspace,PreviousBlocker=state=="待原负责人续办" && question?.AnswerEvent is not null
                    ?question.Question.Question[..Math.Min(400,question.Question.Question.Length)]:null};
            yield return (work,live,pending,pi,host);
        }
    }
}
