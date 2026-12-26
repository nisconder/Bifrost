namespace HarnessBridge;

public sealed record HarnessHost(string Id, bool ProjectTools, bool PlanCoordinator, bool NativeChatWake, bool PairMailbox)
{
    public Guid CoreModuleId => typeof(HarnessHost).Module.ModuleVersionId;
    [JsonIgnore(Condition=WhenWritingNull)]
    public string? DataRoot { get; init; }
    [JsonIgnore(Condition=WhenWritingNull)]
    public AntigravityDesktopRoute? AntigravityDesktop => Id=="codex" ? new() : null;
    [JsonIgnore(Condition=WhenWritingNull)]
    public string? PiSession { get; init; }
    public string PiTransport => "pi_extension";
    public static HarnessHost For(LaunchOptions options)
    {
        var host=Describe(options.Side);
        return host.Id=="pi" && options.Pi is {} pi
            ? host with { PlanCoordinator=true,NativeChatWake=true,PiSession=pi.Chat } : host;
    }

    // Drain both pipes before either can block the command. Cancellation must end the process before waiting on its pipes.
    internal static async Task<(string Output,string Error)> CaptureAsync(Process child,CancellationToken ct,bool killTree)
    {
        var output=child.StandardOutput.ReadToEndAsync(ct);
        var error=child.StandardError.ReadToEndAsync(ct);
        try { await child.WaitForExitAsync(ct); }
        finally
        {
            try { if (!child.HasExited) child.Kill(killTree); }
            catch (InvalidOperationException) when (child.HasExited) { }
        }
        var streams=await Task.WhenAll(output,error);
        return (streams[0],streams[1]);
    }

    internal static string? FindOnPath(params string[] names) =>
        (from entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
         let folder = entry.Trim().Trim('"')
         where Path.IsPathFullyQualified(folder)
         from name in names
         select Path.Combine(folder,name)).FirstOrDefault(File.Exists);

    public static HarnessHost Describe(string? id)
    {
        RejectInputIf(string.IsNullOrEmpty(id) || id.Length > 64 || !char.IsAsciiLetterLower(id[0])
            || id.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-'), "宿主标识应以小写字母开头，可含小写字母、数字或连字符，最长 64 字符。");
        bool desktop = id is "codex" or "antigravity";
        return new(id, true, desktop, desktop, desktop);
    }
}
