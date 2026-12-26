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

    public Task<AgentTask> GetTaskAsync(GetTaskRequest request, A2ARequestContext? unused, CancellationToken cancellationToken = default) =>
        Task.FromResult(ToTask(store.IncomingTask(request.Id) ?? throw new A2AException("找不到该任务。", A2AErrorCode.TaskNotFound),
            request.HistoryLength));

    public Task<ListTasksResponse> ListTasksAsync(ListTasksRequest request, A2ARequestContext? unused, CancellationToken cancellationToken = default)
    {
        var size = request.PageSize ?? 50;
        var offset = 0;
        if (size is < 1 or > 100 || request.HistoryLength < 0 ||
            (!string.IsNullOrEmpty(request.PageToken) && (!int.TryParse(request.PageToken, out offset) || offset < 0)))
            throw new A2AException("分页参数无效。", A2AErrorCode.InvalidParams);
        var (rows, total) = request.Status is null or TaskState.Submitted or TaskState.Completed
            ? store.IncomingPage(request.ContextId, request.Status is null ? null : request.Status == TaskState.Completed,
                request.StatusTimestampAfter, offset, size) : ([], 0);
        long next = (long)offset + rows.Count;
        return Task.FromResult(new ListTasksResponse {
            Tasks = rows.ConvertAll(row => ToTask(row, request.HistoryLength, request.IncludeArtifacts == true)),
            PageSize = size, TotalSize = total, NextPageToken = next < total ? next.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""
        });
    }

    private static AgentTask ToTask(BridgeMessage row, int? historyLength, bool includeArtifacts = true) => new()
    {
        Id = row.TaskId!, ContextId = row.ContextId,
        Status = new A2A.TaskStatus { State = row.Reply is null ? TaskState.Submitted : TaskState.Completed,
            Timestamp = DateTimeOffset.Parse(row.Updated, System.Globalization.CultureInfo.InvariantCulture) },
        History = historyLength == 0 ? null : [new Message { MessageId = row.MessageId, TaskId = row.TaskId,
            ContextId = row.ContextId, Role = Role.User, Parts = [Part.FromText(row.Body)] }],
        Artifacts = includeArtifacts && row.Reply is not null
            ? [new Artifact { ArtifactId = row.TaskId + "-reply", Name = "reply", Parts = [Part.FromText(row.Reply)] }] : null
    };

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
