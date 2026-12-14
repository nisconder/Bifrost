using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace HarnessBridge;

public sealed record WorkspaceChat(string ConversationId,DateTimeOffset LastSeen,string? Title=null,string? Model=null,string? ReasoningEffort=null);
public sealed record AntigravityDesktopRoute
{
    public string DraftTool => PlanDispatch.DraftTool;
    public string DispatchTool => PlanDispatch.ExecuteTool;
    public string Transport => "desktop_sidecar";
    public string NativeProgram => AntigravitySidecar.ProgramName;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? PlannedOperation { get; init; }
    public string ModelSelection => "inherit_chat";
    public bool CanVerifyModel => false;
    public bool StandaloneCliFallback => false;
}

public sealed record GrokDesktopRoute(string State,string? StandbyChat)
{
    public bool CanStartIdleChat=>false;
    public bool StandaloneCliFallback=>false;
}
public sealed record TargetChoice(ChatTarget Target,string Reason,List<WorkspaceChat> Candidates,string? CreatedTitle=null,string? BusyDraft=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public PiRoute? Pi { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public GrokDesktopRoute? GrokDesktop {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public AntigravityDesktopRoute? AntigravityDesktop => Target.Host=="antigravity"
        ? new() { PlannedOperation=AntigravitySidecar.OperationFor(Target.Dedicated) } : null;
}

internal sealed partial class DispatchCatalog
{
    internal static string Folder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("请让 Codex 传入当前工作目录的绝对路径。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static string FolderKey(string folder) => OperatingSystem.IsWindows() ? folder.ToUpperInvariant() : folder;
    internal static bool IsDedicated(string destination) => destination.StartsWith("new:",StringComparison.Ordinal);
    internal static string DedicatedTitle(string destination) => "Harness-Bridge-"+destination.Substring(4,12);
    internal static string TargetTitle(string route,string folder,string agent,string host,int slot=0) =>
        host=="codex" ? Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))+" · Codex 工程协作"+
            (agent=="codex"?"":" · "+agent)+(slot>0?" "+slot:"") : DedicatedTitle(route);

    private static string Destination(ChatTarget target,string? folder)
    {
        if (!HarnessHost.Describe(target.Host).NativeChatWake) return "mcp:"+target.Host+":"+target.Agent;
        if (target.ConversationId is not null) return target.ConversationId;
        if (!target.Dedicated || folder is null) throw new ArgumentException("自动派工需要 Codex 提供当前工程的绝对路径 workspace。");
        string keyText=FolderKey(folder)+"\0"+target.Agent;
        if (target.Slot>0) keyText+="\0"+target.Slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
        byte[] key=Encoding.UTF8.GetBytes(keyText);
        return "new:"+Convert.ToHexString(SHA256.HashData(key));
    }

    private static string KnownDestination(SqliteTransaction tx,string key) => IsDedicated(key)
        ? (string?)Scalar(tx,"SELECT chat FROM dedicated_chats WHERE destination=$p0",key) ?? key
        : key;

    private static string? Occupied(SqliteTransaction tx,string destination)
    {
        string chat=KnownDestination(tx,destination);
        string? active=(string?)Scalar(tx,"""
            SELECT w.draft FROM wakes w JOIN drafts d ON d.id=w.draft
            WHERE w.chat IN ($p0,$p1) AND d.state='running' AND w.state NOT IN ('complete','abandoned')
            ORDER BY w.rowid LIMIT 1
            """,destination,chat);
        if (active is not null || Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='draft_routes'") is null) return active;
        return (string?)Scalar(tx,"""
            SELECT d.id FROM draft_routes r JOIN drafts d ON d.id=r.draft
            LEFT JOIN dedicated_chats c ON c.destination=r.destination
            WHERE d.state IN ('draft','approved') AND (r.destination=$p0 OR COALESCE(c.chat,r.destination)=$p1)
            ORDER BY d.created LIMIT 1
            """,destination,chat);
    }

    private static bool MalformedDriveUnc(string path)
    {
        if (!OperatingSystem.IsWindows()) return false;
        string raw=path.Replace('/','\\');
        return raw.StartsWith(@"\\",StringComparison.Ordinal) && raw.Length>4 &&
            char.IsAsciiLetter(raw[2]) && raw[3]==':' && raw[4]=='\\';
    }

    private static bool CoversWorkspace(string mounted,string folder)
    {
        if (MalformedDriveUnc(mounted)) return false;
        string relative=Path.GetRelativePath(mounted,folder);
        return !Path.IsPathRooted(relative) && relative!=".." && !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }

    private static bool CanUseWorkspaceChat(SqliteTransaction tx,string folder,string chat,List<WorkspaceChat> candidates,bool liveList)
    {
        if (IsDedicated(chat) || candidates.Any(c=>c.ConversationId==chat)) return true;
        if (liveList) return false;
        // Antigravity hooks report one chat at a time. An unseen chat may still be valid. A report that
        // removed this chat from the workspace index is positive evidence that its old binding is stale.
        var mounts=ReportedFolders(tx,chat);
        return mounts is null || mounts.Any(mounted=>CoversWorkspace(mounted,folder));
    }

    private static TargetChoice Available(SqliteTransaction tx,string folder,TargetChoice choice,List<WorkspaceChat>? live=null)
    {
        bool Stale(string key) => !CanUseWorkspaceChat(tx,folder,KnownDestination(tx,key),choice.Candidates,live is not null);
        var busy=Occupied(tx,Destination(choice.Target,folder));
        if (busy is null && !Stale(Destination(choice.Target,folder))) return choice;
        for (int slot=1;;slot++)
        {
            var alternate=new ChatTarget(choice.Target.Agent,Dedicated:true,Host:choice.Target.Host,Slot:slot);
            var route=Destination(alternate,folder);
            if (Occupied(tx,route) is null && !Stale(route))
                return new(alternate,busy is null?"replaced_workspace_chat":"busy_workspace_chat",choice.Candidates,TargetTitle(route,folder,alternate.Agent,alternate.Host,slot),busy);
        }
    }

    private TargetChoice ResolveTarget(SqliteTransaction tx,string project,string? folder,string agent,bool useSingleObserved,List<WorkspaceChat>? live=null)
    {
        if (folder is null)
        {
            string? legacy=(string?)Scalar(tx,"SELECT chat FROM bindings WHERE project=$p0 AND agent=$p1",project,agent);
            if (legacy is null) throw new ArgumentException("请从当前 Codex 工程取得绝对路径并传入 workspace，即可自动匹配或新建 Antigravity 对话。");
            return new(new(agent,legacy,Host:Peer),"project_binding",[]);
        }
        string key=FolderKey(folder);
        var candidates=live ?? Select(tx,"SELECT chat,seen FROM observed_chats WHERE workspace=$p0 ORDER BY seen DESC,chat",
            r=>new WorkspaceChat(r.GetString(0),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1))),key);
        string? pinned=(string?)Scalar(tx,"SELECT destination FROM workspace_bindings WHERE workspace=$p0 AND agent=$p1",key,agent);
        if (pinned is not null && CanUseWorkspaceChat(tx,folder,KnownDestination(tx,pinned),candidates,live is not null))
        {
            string chat=KnownDestination(tx,pinned);
            string? route=IsDedicated(pinned)?pinned:(string?)Scalar(tx,"SELECT destination FROM dedicated_chats WHERE chat=$p0",chat);
            return Available(tx,folder,new(IsDedicated(chat)?new(agent,null,true,Peer):new(agent,chat,Host:Peer),"workspace_binding",candidates,
                route is null?null:TargetTitle(route,folder,agent,Peer)),live);
        }
        if (useSingleObserved && candidates.Count==1)
            return Available(tx,folder,new(new(agent,candidates[0].ConversationId,Host:Peer),"only_workspace_chat",candidates),live);
        return Available(tx,folder,NewTarget(folder,agent,candidates,Peer),live);
    }

    internal static TargetChoice NewTarget(string folder,string agent,List<WorkspaceChat> candidates,string host="antigravity")
    {
        var dedicated=new ChatTarget(agent,null,true,host);
        return new(dedicated,candidates.Count==0?"no_workspace_chat":"dedicated_worker",candidates,TargetTitle(Destination(dedicated,folder),folder,agent,host));
    }

    internal bool HasWorkspaceIndex() => InTransaction(tx=>Scalar(tx,"SELECT 1 FROM pragma_table_info('drafts') WHERE name='workspace'") is not null,true);
    internal bool WorkspaceBoardFinished(string id) => Board(ReadDraft(id),true).Finished();

    internal TargetChoice Choices(string workspace,string agent,List<WorkspaceChat>? live=null) =>
        InTransaction(tx=>ResolveTarget(tx,"",Folder(workspace),ProjectStore.Name(agent),true,live),true);

    internal void ObserveChat(string chat,IReadOnlyList<string>? workspaces,string? initialPrompt)
    {
        chat=Conversation(chat);
        InTransaction(tx=>
        {
            if (workspaces is not null)
            {
                var folders=workspaces.Select(Folder).DistinctBy(FolderKey).ToArray();
                Execute(tx,"INSERT INTO chat_workspace_reports(chat,paths,seen) VALUES($p0,$p1,$p2) ON CONFLICT(chat) DO UPDATE SET paths=excluded.paths,seen=excluded.seen",
                    chat,System.Text.Json.JsonSerializer.Serialize(folders),Now);
                Execute(tx,"DELETE FROM observed_chats WHERE chat=$p0",chat);
                foreach (string folder in folders)
                    Execute(tx,"INSERT INTO observed_chats(workspace,chat,seen) VALUES($p0,$p1,$p2)",FolderKey(folder),chat,Now);
            }
            // Antigravity's hook can beat agentapi's stdout, or recover a lost creation receipt.
            const string prefix="Harness Bridge dispatch ";
            if (initialPrompt?.StartsWith(prefix,StringComparison.Ordinal)==true && initialPrompt.Length>=prefix.Length+32)
            {
                string ticket=initialPrompt.Substring(prefix.Length,32);
                var job=Select(tx,"SELECT ticket,draft,agent,chat FROM wakes WHERE ticket=$p0 AND attempts>0",
                    r=>new WakeJob(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3)),ticket).SingleOrDefault();
                if (job is not null && IsDedicated(job.Chat) && AntigravitySidecar.MatchesPrompt(job,initialPrompt))
                    LearnCreated(tx,job,chat);
            }
            return true;
        });
    }

    internal string[]? ReportedFolders(string chat) => InTransaction(tx=>ReportedFolders(tx,chat),true);

    private static string[]? ReportedFolders(SqliteTransaction tx,string chat) =>
        Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='chat_workspace_reports'") is not null &&
        Scalar(tx,"SELECT paths FROM chat_workspace_reports WHERE chat=$p0",chat) is string json
            ? System.Text.Json.JsonSerializer.Deserialize<string[]>(json) : null;

    internal void LearnCreated(WakeJob job,string chat) => InTransaction(tx=>LearnCreated(tx,job,Conversation(chat)));

    internal List<WakeJob> UnboundCreations(string? draft=null) => InTransaction(tx=>Select(tx,"""
        SELECT ticket,draft,agent,chat FROM wakes
        WHERE attempts>0 AND chat GLOB 'new:*' AND state!='abandoned' AND ($p0 IS NULL OR draft=$p0)
        """,r=>new WakeJob(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3)),draft),true);

    internal bool BindCreationReceipt(WakeJob job,string chat) => InTransaction(tx=>
    {
        // A workspace hook, stdout or a second sidecar can bind this route while the host files are being read.
        if (!IsDedicated(job.Chat) || Scalar(tx,"""
            SELECT 1 FROM wakes WHERE ticket=$p0 AND draft=$p1 AND agent=$p2 AND chat=$p3 AND attempts>0 AND state!='abandoned'
            """,job.Ticket,job.DraftId,job.Agent,job.Chat) is null ||
            Scalar(tx,"SELECT 1 FROM dedicated_chats WHERE destination=$p0 OR chat=$p1",job.Chat,chat) is not null) return false;
        return LearnCreated(tx,job,Conversation(chat));
    });

    private static bool LearnCreated(SqliteTransaction tx,WakeJob job,string chat)
    {
        string previous=KnownDestination(tx,job.Chat);
        if (previous==chat) return true;
        if (!IsDedicated(previous)) throw new InvalidOperationException("目标对话与已登记的创建回执不一致。");
        Execute(tx,"INSERT INTO dedicated_chats(destination,chat) VALUES($p0,$p1)",job.Chat,chat);
        Execute(tx,"""
            INSERT INTO progress_events(draft,agent,state,detail,at)
            SELECT draft,agent,state,'宿主已返回专用聊天编号。',$p1 FROM wakes WHERE chat=$p0
            """,job.Chat,Now);
        Execute(tx,"UPDATE wakes SET chat=$p1 WHERE chat=$p0",job.Chat,chat);
        return true;
    }
}
