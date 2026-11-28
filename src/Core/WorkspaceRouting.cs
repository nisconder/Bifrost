using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace HarnessBridge;

public sealed record WorkspaceChat(string ConversationId,DateTimeOffset LastSeen,string? Title=null,string? Model=null,string? ReasoningEffort=null);
public sealed record TargetChoice(ChatTarget Target,string Reason,List<WorkspaceChat> Candidates,string? CreatedTitle=null,string? BusyDraft=null);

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

    private static TargetChoice Available(SqliteTransaction tx,string folder,TargetChoice choice,List<WorkspaceChat>? live=null)
    {
        bool Stale(string key) => live is not null && KnownDestination(tx,key) is { } chat && !IsDedicated(chat) &&
            !live.Any(c=>c.ConversationId==chat);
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
        if (pinned is not null && (live is null || IsDedicated(KnownDestination(tx,pinned)) ||
            candidates.Any(c=>c.ConversationId==KnownDestination(tx,pinned))))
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
                if (job is not null && IsDedicated(job.Chat) &&
                    (initialPrompt==AntigravitySidecar.Prompt(job) || initialPrompt==AntigravitySidecar.Prompt(job,legacy:true)))
                    LearnCreated(tx,job,chat);
            }
            return true;
        });
    }

    internal string[]? ReportedFolders(string chat) => InTransaction(tx=>
        Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='chat_workspace_reports'") is not null &&
        Scalar(tx,"SELECT paths FROM chat_workspace_reports WHERE chat=$p0",chat) is string json
            ? System.Text.Json.JsonSerializer.Deserialize<string[]>(json) : null,true);

    internal void LearnCreated(WakeJob job,string chat) => InTransaction(tx=>LearnCreated(tx,job,Conversation(chat)));

    private static bool LearnCreated(SqliteTransaction tx,WakeJob job,string chat)
    {
        string previous=KnownDestination(tx,job.Chat);
        if (previous==chat) return true;
        if (!IsDedicated(previous)) throw new InvalidOperationException("目标对话与已登记的创建回执不一致。");
        Execute(tx,"INSERT INTO dedicated_chats(destination,chat) VALUES($p0,$p1)",job.Chat,chat);
        Execute(tx,"UPDATE wakes SET chat=$p1 WHERE chat=$p0",job.Chat,chat);
        return true;
    }
}
