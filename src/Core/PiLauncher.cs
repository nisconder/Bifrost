using System.Diagnostics;
using System.Text.Json;

namespace HarnessBridge;

// The launcher only accepts the user's Pi installation. A project cannot supply an executable.
internal static class PiLauncher
{
    internal sealed record Settings(string Command,string Data,bool AutoLaunch=false,string[]? Workspaces=null);
    private static string Profile => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Extension => Path.Combine(Profile,".pi","agent","extensions","bifrost");
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);

    internal static Settings? Installed(string root)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string file=Path.Combine(Extension,"bridge.json");
        if (!File.Exists(file) || !File.Exists(Path.Combine(Extension,"index.ts"))) return null;
        try
        {
            var cfg=JsonSerializer.Deserialize<Settings>(File.ReadAllText(file),Json);
            return cfg is {AutoLaunch:true} && Path.IsPathFullyQualified(cfg.Data) && CodexAppServer.SameFolder(cfg.Data,root) ? cfg : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { return null; }
    }

    internal static ProcessStartInfo Terminal(string workspace,string chat)
    {
        string terminal=Path.Combine(Local,"Microsoft","WindowsApps","wt.exe");
        string launcher=Path.Combine(Profile,".pi","agent","bin","pi-launcher.js");
        string node=Path.Combine(Local,"pi-node","current","node.exe");
        if (!File.Exists(node)) node=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"nodejs","node.exe");
        if (!File.Exists(terminal) || !File.Exists(launcher) || !File.Exists(node))
            throw new FileNotFoundException("未找到 Windows Terminal 或 Pi 官方安装程序。");
        return TerminalCommand(workspace,chat,terminal,node,launcher);
    }

    internal static ProcessStartInfo TerminalCommand(string workspace,string chat,string terminal,string node,string launcher)
    {
        workspace=DispatchCatalog.Folder(workspace);
        if (!Directory.Exists(workspace)) throw new DirectoryNotFoundException("发起聊天的工程目录已不存在。");
        if (workspace.Contains(';') || workspace.Contains('"') || workspace.Any(char.IsControl))
            throw new ArgumentException("Windows Terminal 不支持该工程路径。请从工程目录启动 Pi。");
        // An existing Terminal process can ignore its caller's cwd. Pin the tab as well.
        var start=new ProcessStartInfo(terminal){UseShellExecute=false,WorkingDirectory=workspace};
        foreach (string argument in new[]{"-w","new","new-tab","-d",workspace,node,launcher,
                "--no-approve","--session-id",PiSessions.ChatId(chat)})
            start.ArgumentList.Add(argument);
        if (chat.StartsWith("bifrost-",StringComparison.Ordinal))
        {
            start.ArgumentList.Add("--name");
            string project=Path.GetFileName(Path.TrimEndingDirectorySeparator(workspace));
            start.ArgumentList.Add(string.IsNullOrEmpty(project)?"Bifrost · Pi":"Bifrost · Pi · "+project);
        }
        return start;
    }

    internal static void Start(string root,string folder,string agent,string chat,bool retry)
    {
        var cfg=Installed(root);
        if (cfg is null) return;
        if (chat!=PiSessions.DedicatedId(root,folder,agent) &&
            cfg.Workspaces?.Any(w=>CodexAppServer.SameFolder(w,folder))!=true) return;
        var store=new PiSessions(root);
        if (!store.ReserveLaunch(folder,chat,retry)) return;
        try
        {
            if (!Directory.Exists(folder) || !File.Exists(cfg.Command))
                throw new FileNotFoundException("请确认工程目录与 Pi 扩展配置的 Bifrost 适配器仍然存在。");
            using var process=Process.Start(Terminal(folder,chat));
            if (process is null) throw new InvalidOperationException("Windows Terminal 未能启动。");
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            store.LaunchFailed(folder,chat,e.Message);
        }
    }
}

internal sealed partial class DispatchCatalog
{
    internal bool HasPiParticipant(string id) => InTransaction(tx=>Scalar(tx,"""
        SELECT 1 FROM drafts d,json_each(d.spec,'$.Targets') t
        WHERE d.id=$p0 AND d.state IN ('running','complete') AND
        (json_extract(t.value,'$.Host')='pi' OR json_extract(d.spec,'$.CoordinatorHost')='pi') LIMIT 1
        """,id) is not null,true);

    internal void SavePiPage(PlanProgress progress)
    {
        if (progress.CoordinatorHost!="pi" && progress.Deliveries.All(d=>d.Pi is null)) return;
        try { SavePage(progress); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        { Console.Error.WriteLine("未能更新 Pi 工程进度页："+e.GetType().Name); }
    }

    internal void PiChanged(string id,bool wake=true)
    {
        try
        {
            var draft=ReadDraft(id);
            if (draft.Content.PiCoordinatorSession is null && draft.Content.Targets.All(t=>t.Host!="pi")) return;
            if (wake) WakePi(draft);
            SavePiPage(Status(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // The board mutation has already committed. A notification failure must not turn it into a failed work_finish.
            Console.Error.WriteLine("Pi 任务已记入任务板，通知待恢复："+e.GetType().Name);
        }
    }

    internal void WakePi(PlanProposal draft,string? only=null,bool retry=false)
    {
        if (draft.State!="running" || draft.Content.Workspace is not {} folder) return;
        foreach (var target in draft.Content.Targets.Where(t=>t.Host=="pi" && (only is null || t.Agent==only)))
        {
            if (target.ConversationId is not {} chat || PiWork(draft,target.Agent) is not {} notice) continue;
            var store=new PiSessions(root);
            if (retry) store.Retry(notice,folder,chat);
            if (store.HasNotice(notice)) continue;
            PiLauncher.Start(root,folder,target.Agent,chat,retry);
            DispatchSignal.Notify(root,DispatchChannel.Pi);
        }
    }
}
