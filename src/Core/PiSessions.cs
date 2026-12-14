using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HarnessBridge;

public sealed record PiConnection(string Workspace, string Chat, Guid Pipe);
public sealed record PiReceipt(string Task,long Signal,DateTimeOffset At,string? Model,string? Effort,string? Issue)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? FirstAt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ReportedWorkspace { get; init; }
}
internal sealed record PiModel(string Id,string[] Efforts)
{
    // A provider ID is an opaque key. Rewriting a character can turn it into a different model.
    internal static string ReceiptId(string? id) =>
        id is {Length:>0 and <=200} && id.Contains('/') && !id.Any(char.IsControl) ? id : "";
}
public sealed record PiRoute(string State, string Chat, DateTimeOffset? LastSeen = null,
    string? Model = null, string? Effort = null, string? Issue = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,PiReceipt>? Receipts { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RefusedTask { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public InferenceSettings? Preferences { get; init; }
    // Model and Effort describe the session, even when it is offline. Only the panel stores a project choice.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ModelSelection => Preferences is null ? null :
        Preferences == InferenceSettings.Inherit ? "choose_in_panel" : "project_preference";
    public string? Workspace { get; init; }
    public string Transport => "pi_extension";
    public bool Online => State is "ready" or "busy";
}

internal sealed record PiNotice(string Origin,string Draft,string Project,string Agent,string Task,long Signal,
    bool Return=false,string? Model=null,string? Effort=null,string? Workspace=null)
{
    public string Key => $"{Origin}/{Draft}/{Agent}/{Task}/{Signal}";
}

// The session lease describes who can accept a turn. Only the project board records claims and results.
internal sealed class PiSessions : SqliteStore
{
    private const string FileName = "pi-sessions.sqlite";
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private const int LiveMs = 15000;
    private const int LaunchMs = 45000;
    private const string Columns = "chat,state,seen,model,effort,issue";

    internal PiSessions(string root, bool readOnly = false) : base(root, FileName, readOnly)
    {
        if (readOnly) return;
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS sessions(
                folder TEXT NOT NULL, chat TEXT NOT NULL, instance TEXT, state TEXT NOT NULL, seen INTEGER NOT NULL,
                model TEXT, effort TEXT, issue TEXT, PRIMARY KEY(folder,chat));
            CREATE TABLE IF NOT EXISTS notices(
                origin TEXT NOT NULL, draft TEXT NOT NULL, agent TEXT NOT NULL, signal INTEGER NOT NULL,
                task TEXT NOT NULL, chat TEXT NOT NULL, at INTEGER NOT NULL, model TEXT, effort TEXT, issue TEXT, workspace TEXT,
                PRIMARY KEY(origin,draft,agent,signal,task));
            CREATE TABLE IF NOT EXISTS read_returns(project TEXT PRIMARY KEY, seq INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS model_lists(folder TEXT NOT NULL, chat TEXT NOT NULL, at INTEGER NOT NULL,
                choices TEXT NOT NULL,PRIMARY KEY(folder,chat));
            CREATE TABLE IF NOT EXISTS preferences(folder TEXT PRIMARY KEY,model TEXT,effort TEXT);
            CREATE TABLE IF NOT EXISTS refusals(origin TEXT NOT NULL,draft TEXT NOT NULL,agent TEXT NOT NULL,
                task TEXT NOT NULL,signal INTEGER NOT NULL,reason TEXT NOT NULL,PRIMARY KEY(origin,draft,agent,task,signal));
            """;
        cmd.ExecuteNonQuery();
        using var tx=db.BeginTransaction();
        if (!HasReportedWorkspace(tx)) Execute(tx,"ALTER TABLE notices ADD COLUMN workspace TEXT");
        tx.Commit();
    }

    private static bool HasReportedWorkspace(SqliteTransaction tx) =>
        Scalar(tx,"SELECT 1 FROM pragma_table_info('notices') WHERE name='workspace'") is not null;

    internal static string ChatId(string id) =>
        Regex.IsMatch(id, @"\A[A-Za-z0-9](?:[A-Za-z0-9._-]{0,198}[A-Za-z0-9])?\z")
            ? id : throw new ArgumentException("无效的 Pi 会话编号。");

    private static string Folder(string folder)
    {
        string full = DispatchCatalog.Folder(folder);
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    internal static string DedicatedId(string root, string folder, string agent)
    {
        byte[] key = Encoding.UTF8.GetBytes(Folder(root) + "\0" + Folder(folder) + "\0" + agent);
        return "bifrost-" + Convert.ToHexStringLower(SHA256.HashData(key))[..24];
    }

    private static PiRoute Decode(SqliteDataReader row)
    {
        string state = row.GetString(1);
        long seen = row.GetInt64(2);
        if (state == "starting" && seen < Now - LaunchMs) state = "launch_timeout";
        if (state is "ready" or "busy" && seen < Now - LiveMs) state = "offline";
        return new(state, row.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(seen),
            row.IsDBNull(3) ? null : row.GetString(3), row.IsDBNull(4) ? null : row.GetString(4),
            row.IsDBNull(5) ? null : row.GetString(5));
    }

    private static List<PiRoute> InFolder(string root, string folder)
    {
        if (!File.Exists(Path.Combine(root, FileName))) return [];
        var reader = new PiSessions(root, true);
        return reader.InTransaction(tx => Scalar(tx, "SELECT 1 FROM sqlite_master WHERE name='sessions'") is null
            ? [] : Select(tx, "SELECT " + Columns + " FROM sessions WHERE folder=$p0 ORDER BY seen DESC", Decode, Folder(folder)), true);
    }

    internal static TargetChoice Target(string root, string folder, string agent, string? requested = null)
    {
        folder = DispatchCatalog.Folder(folder);
        if (!Directory.Exists(folder)) throw new ArgumentException("Pi 需要发起方已打开且存在的工程目录。");
        string dedicated = DedicatedId(root, folder, agent);
        var sessions = InFolder(root, folder);
        var live = sessions.Where(s => s.Online).ToList();
        var selected = sessions.FirstOrDefault(s => s.Chat == (requested ?? dedicated));
        if (requested is not null && requested != dedicated && selected is null)
            throw new ArgumentException("Pi 会话未在此工作目录登记。");
        if (requested is null && selected?.Online!=true && live.Count==1) selected=live[0];
        var route = (selected ?? new PiRoute("offline", dedicated)) with {Workspace=folder,Preferences=Settings(root,folder)};
        var candidates = live.Select(s => new WorkspaceChat(s.Chat, s.LastSeen!.Value, "Pi · " + s.Chat, s.Model, s.Effort)).ToList();
        string reason = route.Online ? "pi_active_session" : selected is null ? "pi_dedicated_session" : "pi_bound_session";
        return new TargetChoice(new ChatTarget(agent, route.Chat, Host: "pi"), reason, candidates,
            route.Chat == dedicated ? Path.GetFileName(folder) + " · Pi" : null) { Pi = route };
    }

    internal static bool Online(string root,string folder,string chat) =>
        InFolder(root,folder).Any(s=>s.Chat==chat && s.Online);

    internal static bool Owns(string root,PiConnection link) => File.Exists(Path.Combine(root,FileName)) &&
        new PiSessions(root,true).InTransaction(tx=>Scalar(tx,"""
            SELECT 1 FROM sessions WHERE folder=$p0 AND chat=$p1 AND instance=$p2 AND seen>=$p3
            """,Folder(link.Workspace),link.Chat,link.Pipe.ToString("N"),Now-LiveMs) is not null,true);

    internal bool Connect(PiConnection link, string model, string effort, bool busy) => InTransaction(tx =>
        Execute(tx, """
            INSERT INTO sessions(folder,chat,instance,state,seen,model,effort)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)
            ON CONFLICT(folder,chat) DO UPDATE SET instance=excluded.instance,state=excluded.state,
                seen=excluded.seen,model=excluded.model,effort=excluded.effort,issue=NULL
            WHERE sessions.instance IS NULL OR sessions.instance=excluded.instance OR sessions.seen<$p7
            """, Folder(link.Workspace), link.Chat, link.Pipe.ToString("N"), busy ? "busy" : "ready", Now, model, effort, Now - LiveMs) == 1);

    internal bool Pulse(PiConnection link, bool busy, string model, string effort) => InTransaction(tx =>
        Execute(tx, """
            UPDATE sessions SET state=$p3,seen=$p4,model=$p5,effort=$p6
            WHERE folder=$p0 AND chat=$p1 AND instance=$p2
            """, Folder(link.Workspace), link.Chat, link.Pipe.ToString("N"), busy ? "busy" : "ready", Now, model, effort) == 1);

    internal void Disconnect(PiConnection link) => InTransaction(tx =>
        Execute(tx, "UPDATE sessions SET instance=NULL,state='offline',seen=$p3 WHERE folder=$p0 AND chat=$p1 AND instance=$p2",
            Folder(link.Workspace), link.Chat, link.Pipe.ToString("N"), Now));

    internal bool ReserveLaunch(string folder, string chat, bool retry) => InTransaction(tx =>
        Execute(tx, """
            INSERT INTO sessions(folder,chat,state,seen) VALUES($p0,$p1,'starting',$p2)
            ON CONFLICT(folder,chat) DO UPDATE SET instance=NULL,state='starting',seen=excluded.seen,issue=NULL
            WHERE sessions.state='offline' OR (sessions.state IN ('ready','busy') AND sessions.seen<$p3)
                OR ($p4=1 AND (sessions.state='error' OR (sessions.state='starting' AND sessions.seen<$p5)))
            """, Folder(folder), chat, Now, Now - LiveMs, retry ? 1 : 0, Now - LaunchMs) == 1);

    internal void LaunchFailed(string folder, string chat, string issue) => InTransaction(tx =>
        Execute(tx, "UPDATE sessions SET state='error',issue=$p2,seen=$p3 WHERE folder=$p0 AND chat=$p1 AND state='starting'",
            Folder(folder), chat, issue, Now));

    internal void RememberModels(PiConnection link,PiModel[] choices)
    {
        var models=choices.Where(m=>m is not null && PiModel.ReceiptId(m.Id).Length>0 &&
                m.Efforts is {Length:>0 and <=20} &&
                m.Efforts.All(e=>e is {Length:>0 and <=32} && e.All(char.IsAsciiLetterOrDigit)))
            .DistinctBy(m=>m.Id).Take(4096).ToList();
        InTransaction(tx=>Execute(tx,"INSERT OR REPLACE INTO model_lists VALUES($p0,$p1,$p2,$p3)",
            Folder(link.Workspace),link.Chat,Now,JsonSerializer.Serialize(models)));
    }

    internal static List<PiModel> Models(string root,string workspace)
    {
        if (!File.Exists(Path.Combine(root,FileName))) return [];
        return new PiSessions(root,true).InTransaction<List<PiModel>>(tx=>
            Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='model_lists'") is not null &&
            Scalar(tx,"SELECT choices FROM model_lists WHERE folder=$p0 ORDER BY at DESC LIMIT 1",Folder(workspace)) is string json
            ? JsonSerializer.Deserialize<List<PiModel>>(json)??[] : [],true);
    }

    internal static InferenceSettings Settings(string root,string workspace)
    {
        if (!File.Exists(Path.Combine(root,FileName))) return InferenceSettings.Inherit;
        return new PiSessions(root,true).InTransaction(tx=>
            Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='preferences'") is null ? InferenceSettings.Inherit :
            Select(tx,"SELECT model,effort FROM preferences WHERE folder=$p0",
                r=>new InferenceSettings(r.IsDBNull(0)?null:r.GetString(0),r.IsDBNull(1)?null:r.GetString(1)),Folder(workspace))
                .SingleOrDefault()??InferenceSettings.Inherit,true);
    }

    internal void SaveSettings(string folder,InferenceSettings value) => InTransaction(tx=>
        value==InferenceSettings.Inherit ? Execute(tx,"DELETE FROM preferences WHERE folder=$p0",Folder(folder)) :
        Execute(tx,"INSERT OR REPLACE INTO preferences VALUES($p0,$p1,$p2)",Folder(folder),value.Model,value.Effort));

    internal void Refused(PiNotice notice,string? reason) => InTransaction(tx=>Execute(tx,
        "INSERT OR REPLACE INTO refusals VALUES($p0,$p1,$p2,$p3,$p4,$p5)",
        notice.Origin,notice.Draft,notice.Agent,notice.Task,notice.Signal,reason switch
        {
            "workspace"=>"Pi 当前工作目录与发起方工程不一致。请从原工程目录接入 Pi，再续办原任务。",
            "effort"=>"所选推理档位当前不可用，Pi 尚未领取。请在原会话核对模型和档位。",
            "model"=>"此 Pi 会话没有可用的指定模型。请检查提供商、模型编号和登录状态。",
            "manual"=>"手动绑定的 Pi 聊天保留当前设置。请在原聊天匹配已确认的模型与档位。",
            _=>"Pi 未能应用指定设置，尚未投递。请核对原会话。"
        }));

    internal bool HasNotice(PiNotice notice) => InTransaction(tx =>
        Scalar(tx, """
            SELECT 1 FROM notices WHERE origin=$p0 AND draft=$p1 AND agent=$p2 AND signal=$p3 AND task=$p4
            UNION ALL SELECT 1 FROM refusals WHERE origin=$p0 AND draft=$p1 AND agent=$p2 AND signal=$p3 AND task=$p4
            """,
            notice.Origin, notice.Draft, notice.Agent, notice.Signal, notice.Task) is not null, true);

    internal static void ObserveReturn(string root,string project,long sequence) =>
        new PiSessions(root).InTransaction(tx=>Execute(tx,"""
            INSERT INTO read_returns(project,seq) VALUES($p0,$p1)
            ON CONFLICT(project) DO UPDATE SET seq=MAX(seq,excluded.seq)
            """,project,sequence));

    internal bool ReturnSeen(string project,long sequence) => InTransaction(tx=>
        Scalar(tx,"SELECT 1 FROM read_returns WHERE project=$p0 AND seq>=$p1",project,sequence) is not null,true);

    internal void Accepted(PiNotice notice, PiConnection link, string model, string effort, string? workspace=null) => InTransaction(tx =>
        Execute(tx, """
            INSERT OR IGNORE INTO notices(origin,draft,agent,signal,task,chat,at,model,effort,workspace)
            VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9)
            """, notice.Origin, notice.Draft, notice.Agent, notice.Signal, notice.Task, link.Chat, Now, model, effort, workspace));

    internal void Interrupted(PiNotice notice, string issue) => InTransaction(tx =>
        Execute(tx, "UPDATE notices SET issue=$p5 WHERE origin=$p0 AND draft=$p1 AND agent=$p2 AND signal=$p3 AND task=$p4",
            notice.Origin, notice.Draft, notice.Agent, notice.Signal, notice.Task, issue));

    internal void Retry(PiNotice notice,string folder,string chat) => InTransaction(tx =>
    {
        Execute(tx,"DELETE FROM refusals WHERE origin=$p0 AND draft=$p1 AND agent=$p2 AND signal=$p3 AND task=$p4",
            notice.Origin,notice.Draft,notice.Agent,notice.Signal,notice.Task);
        return Execute(tx,"""
            DELETE FROM notices WHERE origin=$p0 AND draft=$p1 AND agent=$p2 AND signal=$p3 AND task=$p4 AND chat=$p5
            AND (issue IS NOT NULL OR NOT EXISTS(
                SELECT 1 FROM sessions WHERE folder=$p6 AND chat=$p5
                AND (state='busy' AND seen>=$p7 OR state='starting' AND seen>=$p8)))
            """,notice.Origin,notice.Draft,notice.Agent,notice.Signal,notice.Task,chat,Folder(folder),Now-LiveMs,Now-LaunchMs);
    });

    internal static ChatDelivery Describe(string root,string origin,PlanProposal draft,ChatDelivery delivery,List<WorkStatus>? tasks,ReadySignal? signal)
    {
        var target=draft.Content.Targets.Single(t=>t.Agent==delivery.Agent);
        if (draft.Content.Workspace is not {} folder || target.ConversationId is not {} chat) return delivery;
        var route=InFolder(root,folder).FirstOrDefault(s=>s.Chat==chat) ?? new PiRoute("offline",chat);
        route=route with { Workspace=folder };
        var view=delivery with { ConversationId=chat,Pi=route };
        if (!File.Exists(Path.Combine(root,FileName))) return view;
        var db=new PiSessions(root,true);
        var receipts=db.InTransaction<List<PiReceipt>>(tx=>
        {
            if (Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='notices'") is null) return [];
            // Viewing a pre-upgrade database must not migrate it or invent a workspace receipt.
            string column=HasReportedWorkspace(tx)?"workspace":"NULL";
            return Select(tx,$"""
                SELECT task,signal,at,model,effort,issue,{column} FROM notices
                WHERE origin=$p0 AND draft=$p1 AND agent=$p2 AND chat=$p3 ORDER BY at DESC,rowid DESC
                """,r=>new PiReceipt(r.GetString(0),r.GetInt64(1),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)),
                r.IsDBNull(3)?null:r.GetString(3),r.IsDBNull(4)?null:r.GetString(4),r.IsDBNull(5)?null:r.GetString(5))
                { ReportedWorkspace=r.IsDBNull(6)?null:r.GetString(6) },
                origin,draft.DraftId,delivery.Agent,chat);
        },true);
        var own=tasks?.Where(t=>t.Task.Assignee==delivery.Agent).ToList()??[];
        // Retain the initial handoff for the timeline. A reply, new dependency or rework needs a new receipt.
        var active=own.FirstOrDefault(t=>t.Task.Id==signal?.Task && t.State is "queued" or "running")
            ??own.FirstOrDefault(t=>t.State=="running")??own.FirstOrDefault(t=>t.State=="queued" && t.Timing?.Ready is not null);
        long boundary=signal is not null && signal.Task==active?.Task.Id ? signal.Sequence : active?.Timing?.Ready?.Event??0;
        var ready=own.ToDictionary(t=>t.Task.Id,t=>t.Timing?.Ready?.Event??long.MaxValue);
        var latest=receipts.Where(r=>ready.TryGetValue(r.Task,out var seq) && seq<=r.Signal)
            .GroupBy(r=>r.Task).Where(g=>g.Key!=active?.Task.Id || g.First().Signal>=boundary)
            .ToDictionary(g=>g.Key,g=>g.First() with { FirstAt=g.Skip(1).LastOrDefault()?.At });
        var receipt=active is null?receipts.FirstOrDefault():latest.GetValueOrDefault(active.Task.Id);
        string? refusal=active is null?null:db.InTransaction(tx=>
            Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='refusals'") is null ? null :
            Scalar(tx,"""
                SELECT reason FROM refusals WHERE origin=$p0 AND draft=$p1 AND agent=$p2 AND task=$p3
                AND signal>=$p4 ORDER BY signal DESC LIMIT 1
                """,origin,draft.DraftId,delivery.Agent,active.Task.Id,boundary) as string,true);
        return view with {
            Pi=route with { Receipts=latest, RefusedTask=refusal is null?null:active?.Task.Id },
            State=refusal is not null?"settings_blocked":active?.State=="queued" ? (receipt is null?"awaiting_join":"sent") : view.State,
            SentAt=receipt?.At, ReportedModel=receipt?.Model, ReportedEffort=receipt?.Effort,
            Attempts=receipts.Count, Detail=active is null?null:refusal??receipt?.Issue??route.Issue
        };
    }
}
