namespace HarnessBridge;

public sealed record HarnessHost(string Id, bool ProjectTools, bool PlanCoordinator, bool NativeChatWake, bool PairMailbox)
{
    public Guid CoreModuleId => typeof(HarnessHost).Module.ModuleVersionId;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? DataRoot { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public AntigravityDesktopRoute? AntigravityDesktop => Id=="codex" ? new() : null;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? PiSession { get; init; }
    public string PiTransport => "pi_extension";
    public static HarnessHost For(LaunchOptions options)
    {
        var host=Describe(options.Side);
        return host.Id=="pi" && options.Pi is {} pi
            ? host with { PlanCoordinator=true,NativeChatWake=true,PiSession=pi.Chat } : host;
    }

    internal static string? FindOnPath(params string[] names) =>
        (from entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
         let folder = entry.Trim().Trim('"')
         where Path.IsPathFullyQualified(folder)
         from name in names
         select Path.Combine(folder,name)).FirstOrDefault(File.Exists);

    public static HarnessHost Describe(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64 || !char.IsAsciiLetterLower(id[0])
            || id.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-'))
            throw new ArgumentException("宿主标识应以小写字母开头，可含小写字母、数字或连字符，最长 64 字符。");
        bool desktop = id is "codex" or "antigravity";
        return new(id, true, desktop, desktop, desktop);
    }
}
