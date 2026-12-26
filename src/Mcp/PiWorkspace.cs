using System.IO;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HarnessBridge.Mcp;

// A stdio server may run from a tool cache or from the host's installation folder.
// Only use the initiating chat's listed roots or its explicitly supplied workspace.
internal static class PiWorkspace
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string LocalFolder(string value)
    {
        if (!Path.IsPathFullyQualified(value) || !Directory.Exists(value))
            throw new ArgumentException("Pi 需要发起聊天已打开且存在的工程绝对目录。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    // Compatibility with clients that advertise roots (deprecated in MCP 2026-07-28).
#pragma warning disable MCP9005
    private static bool ListsRoots(McpServer server) => server.ClientCapabilities?.Roots is not null;
    private static async Task<IEnumerable<string>> ReadRootsAsync(McpServer server, CancellationToken ct)
    {
        var result = await server.RequestRootsAsync(new(), ct);
        return result.Roots.Select(root => root.Uri);
    }
#pragma warning restore MCP9005

    internal static async Task<string> ResolveAsync(McpServer server, string? requested, CancellationToken ct)
    {
        var folder = requested is null ? null : LocalFolder(requested);
        if (!ListsRoots(server))
            return folder ?? throw new ArgumentException(
                "宿主未提供工程根目录。请将发起聊天当前打开的绝对目录传入 workspace，不要另建目录。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var roots = await ReadRootsAsync(server, timeout.Token);
            var candidates = new HashSet<string>(Paths);
            foreach (var root in roots)
            {
                // A host can expose remote roots alongside a local checkout. Never probe a
                // network share just to discover where this local Pi session should start.
                if (!Uri.TryCreate(root, UriKind.Absolute, out var uri) || !uri.IsFile ||
                    uri.IsUnc || uri.Host.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                    continue;
                if (Path.IsPathFullyQualified(uri.LocalPath) && Directory.Exists(uri.LocalPath))
                    candidates.Add(LocalFolder(uri.LocalPath));
            }
            if (folder is not null && candidates.TryGetValue(folder, out var matched)) return matched;
            if (candidates.Count == 0)
                throw new ArgumentException("发起聊天没有挂载可用的本地工程目录。请先打开工程再派给 Pi。");
            if (folder is null && candidates.Count == 1) return candidates.Single();
            if (folder is null)
                throw new ArgumentException("发起聊天打开了多个目录。请将本次工作的工程根目录传入 workspace。");
            throw new ArgumentException($"Pi 目标目录 {folder} 与发起聊天的工程根目录不一致。请在原目录重新预览，勿改用副本或子目录。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("读取发起聊天的工程目录超时，Pi 尚未启动。请核对工程后重试。");
        }
        catch (McpException ex)
        {
            throw new InvalidOperationException("未能核对发起聊天的工程目录，Pi 尚未启动。", ex);
        }
    }

    internal static Task<T> RunChecked<T>(McpServer server, PlanDispatch dispatch, string? draftId, CancellationToken ct, Func<Task<T>> call) =>
        ProjectTools.Run(async () =>
        {
            if (draftId is not null && dispatch.PiWorkspaceFor(draftId) is { } folder)
                await ResolveAsync(server,folder,ct);
            return await call();
        });
}
