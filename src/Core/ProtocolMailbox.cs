using A2A;

namespace HarnessBridge;

// The SDK owns the JSON-RPC binding. Our acknowledgement must follow the same transaction
// that assigns the durable task id, including on retries after a lost response.
internal sealed class ProtocolMailbox(MailStore store, Action<BridgeMessage> changed) : IA2ARequestHandler
{
    public async Task<SendMessageResponse> SendMessageAsync(SendMessageRequest request, A2ARequestContext? requestContext, CancellationToken cancellationToken = default)
    {
        var message = request.Message;
        if (message is null || message.Role != Role.User || message.Parts.Count == 0)
            throw new A2AException("需要一条用户消息。", A2AErrorCode.InvalidParams);
        if (message.Parts.Any(part => part.ContentCase != PartContentCase.Text))
            throw new A2AException("收件箱支持纯文本消息。", A2AErrorCode.ContentTypeNotSupported);
        if (!string.IsNullOrEmpty(message.TaskId))
            throw new A2AException("请发送新消息，或由接收端回复已有任务。", A2AErrorCode.UnsupportedOperation);
        BridgeMessage saved;
        try { saved = store.Register(true, message.MessageId, string.Concat(message.Parts.Select(p => p.Text)), message.ContextId); }
        catch (ArgumentException ex) { throw new A2AException(ex.Message, A2AErrorCode.InvalidParams); }
        changed(saved);
        while (request.Configuration?.ReturnImmediately != true && saved.Reply is null)
        {
            await Task.Delay(200, cancellationToken);
            saved = store.IncomingTask(saved.TaskId!)!;
        }
        return new SendMessageResponse { Task = ToTask(saved, request.Configuration?.HistoryLength) };
    }

    public Task<AgentTask> GetTaskAsync(GetTaskRequest request, A2ARequestContext? unused, CancellationToken cancellationToken = default)
    {
        var row = store.IncomingTask(request.Id) ?? throw new A2AException("找不到该任务。", A2AErrorCode.TaskNotFound);
        return Task.FromResult(ToTask(row, request.HistoryLength));
    }

    public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, A2ARequestContext? unused, CancellationToken cancellationToken = default)
    {
        var size = request.PageSize ?? 50;
        var offset = 0;
        if (size is < 1 or > 100 || request.HistoryLength < 0 ||
            (!string.IsNullOrEmpty(request.PageToken) && (!int.TryParse(request.PageToken, out offset) || offset < 0)))
            throw new A2AException("分页参数无效。", A2AErrorCode.InvalidParams);
        var tasks = store.History().Where(row => row.Incoming)
            .Select(row => ToTask(row, request.HistoryLength))
            .Where(t => (request.ContextId is null || t.ContextId == request.ContextId)
                && (request.Status is null || t.Status.State == request.Status)
                && (request.StatusTimestampAfter is null || t.Status.Timestamp > request.StatusTimestampAfter))
            .OrderByDescending(t => t.Status.Timestamp).ThenBy(t => t.Id).ToList();
        var page = tasks.Skip(offset).Take(size).ToList();
        if (request.IncludeArtifacts != true) foreach (var task in page) task.Artifacts = null;
        var next = offset + (long)page.Count;
        return Task.FromResult(new ListTasksResponse { Tasks = page, PageSize = size, TotalSize = tasks.Count,
            NextPageToken = next < tasks.Count ? next.ToString(System.Globalization.CultureInfo.InvariantCulture) : "" });
    }

    private static AgentTask ToTask(BridgeMessage record, int? historyLength)
    {
        var task = new AgentTask
        {
            Id = record.TaskId!, ContextId = record.ContextId,
            Status = new A2A.TaskStatus { State = record.Reply is null ? TaskState.Submitted : TaskState.Completed,
                Timestamp = DateTimeOffset.Parse(record.Updated, System.Globalization.CultureInfo.InvariantCulture) }
        };
        if (historyLength != 0)
            task.History = [new Message { MessageId = record.MessageId, TaskId = task.Id, ContextId = task.ContextId,
                Role = Role.User, Parts = [Part.FromText(record.Body)] }];
        if (record.Reply is not null)
            task.Artifacts = [new Artifact { ArtifactId = task.Id + "-reply", Name = "reply", Parts = [Part.FromText(record.Reply)] }];
        return task;
    }

    public Task<AgentTask> CancelTaskAsync(CancelTaskRequest r, A2ARequestContext? ctx, CancellationToken ct = default)
        => throw new A2AException("已投递的信件无法撤回。", store.IncomingTask(r.Id) is null ? A2AErrorCode.TaskNotFound : A2AErrorCode.TaskNotCancelable);

    private static A2AException Unsupported() => new("本端仅提供查收式文本通信。", A2AErrorCode.UnsupportedOperation);
    public IAsyncEnumerable<StreamResponse> SendStreamingMessageAsync(SendMessageRequest r, A2ARequestContext? ctx, CancellationToken ct = default) => throw Unsupported();
    public IAsyncEnumerable<StreamResponse> SubscribeToTaskAsync(SubscribeToTaskRequest r, A2ARequestContext? ctx, CancellationToken ct = default) => throw Unsupported();
    public Task<TaskPushNotificationConfig> CreateTaskPushNotificationConfigAsync(TaskPushNotificationConfig r, A2ARequestContext? ctx, CancellationToken ct = default) => throw Unsupported();
    public Task<TaskPushNotificationConfig> GetTaskPushNotificationConfigAsync(GetTaskPushNotificationConfigRequest r, A2ARequestContext? ctx, CancellationToken ct = default) => throw Unsupported();
    public Task<ListTaskPushNotificationConfigsResponse> ListTaskPushNotificationConfigsAsync(ListTaskPushNotificationConfigsRequest r, A2ARequestContext? ctx, CancellationToken ct = default) => throw Unsupported();
    public Task DeleteTaskPushNotificationConfigAsync(DeleteTaskPushNotificationConfigRequest r, A2ARequestContext? ctx, CancellationToken ct = default) => throw Unsupported();
    public Task<AgentCard> GetExtendedAgentCardAsync(GetExtendedAgentCardRequest r, A2ARequestContext? ctx, CancellationToken ct = default) => throw Unsupported();
}
