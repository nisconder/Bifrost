using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace HarnessBridge;

public sealed record GrokDesktopObservation(string Stage,string? Chat,DateTimeOffset At)
{
    public string Description => Stage switch
    {
        "prepared" => "已为此票登记下一条工程桌面聊天，等待宿主创建聊天",
        "workspace" => "宿主已打开工程，等待桌面聊天创建",
        "session" => "桌面聊天已创建，已返回工程上下文，等待领取",
        "offered" => "已向桌面 stop 钩子返回续办消息，等待领取",
        "joined" => "桌面聊天已加入原工程",
        "ended" => "已收到桌面聊天结束事件",
        _ => Stage
    };
}

// A person can designate the next interactive desktop chat for one confirmed project.
// Lifecycle receipts describe the host. Only the project board records a claim or delivery.
public static class GrokDesktopIntake
{
    private const string FileName="grok-desktop-intake.sqlite";
    private sealed record Entry(string Origin,string Draft,string Project,string Agent,string? Chat,string Stage,long At,string? Generation)
    {
        internal GrokDesktopObservation Observation => new(Stage.StartsWith("retired/",StringComparison.Ordinal)?Stage[8..]:Stage,
            Chat,DateTimeOffset.FromUnixTimeMilliseconds(At));
    }
    private sealed class Store(string root,bool readOnly=false) : SqliteStore(root,FileName,readOnly)
    {
        private const string Columns="origin,draft,project,agent,chat,stage,at,generation";
        private static Entry Decode(SqliteDataReader r)=>new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),
            r.IsDBNull(4)?null:r.GetString(4),r.GetString(5),r.GetInt64(6),r.IsDBNull(7)?null:r.GetString(7));
        private static long Now=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        internal void Arm(string folder,string server,string agent,string origin,PlanProgress p,string? previous) => InTransaction(tx=>
        {
            Execute(tx,"""
                CREATE TABLE IF NOT EXISTS intake(folder TEXT NOT NULL,server TEXT NOT NULL,agent TEXT NOT NULL,
                origin TEXT NOT NULL,draft TEXT NOT NULL,project TEXT NOT NULL,chat TEXT,stage TEXT NOT NULL,at INTEGER NOT NULL,generation TEXT,
                PRIMARY KEY(origin,draft,agent))
                """);
            var existing=Scalar(tx,"SELECT stage FROM intake WHERE origin=$p0 AND draft=$p1 AND agent=$p2",origin,p.DraftId,agent) as string;
            if (existing=="ended") return Execute(tx,"UPDATE intake SET stage='prepared',chat=NULL,generation=NULL,at=$p3 WHERE origin=$p0 AND draft=$p1 AND agent=$p2",origin,p.DraftId,agent,Now);
            if (existing is not null && !existing.StartsWith("retired/",StringComparison.Ordinal)) return 0;
            var active=Scalar(tx,"SELECT draft FROM intake WHERE folder=$p0 AND server=$p1 AND agent=$p2 AND stage NOT LIKE 'retired%'",folder,server,agent) as string;
            if (active!=previous) throw new InvalidOperationException("工程的接单目标刚刚发生变化，请刷新。");
            if (active is not null) Execute(tx,"UPDATE intake SET stage='retired/'||stage WHERE folder=$p0 AND server=$p1 AND agent=$p2 AND draft=$p3",folder,server,agent,active);
            return Execute(tx,"INSERT INTO intake(folder,server,agent,origin,draft,project,stage,at) VALUES($p0,$p1,$p2,$p3,$p4,$p5,'prepared',$p6) ON CONFLICT(origin,draft,agent) DO UPDATE SET stage='prepared',chat=NULL,generation=NULL,at=excluded.at",
                folder,server,agent,origin,p.DraftId,p.RunProject,Now);
        });

        private static bool Exists(SqliteTransaction tx)=>Scalar(tx,"SELECT 1 FROM sqlite_master WHERE name='intake'") is not null;
        internal Entry? Current(string folder,string server,string agent)=>InTransaction(tx=>Exists(tx)?
            Select(tx,"SELECT "+Columns+" FROM intake WHERE folder=$p0 AND server=$p1 AND agent=$p2 AND stage NOT LIKE 'retired%'",Decode,folder,server,agent).SingleOrDefault():null,true);
        internal List<Entry> ForRun(string origin,string draft)=>InTransaction(tx=>
            Exists(tx)?Select(tx,"SELECT "+Columns+" FROM intake WHERE origin=$p0 AND draft=$p1",Decode,origin,draft):[],true);

        internal bool Observe(Entry row,string stage,string? chat=null,string? generation=null)=>InTransaction(tx=>
            Execute(tx,"""
                UPDATE intake SET stage=$p3,at=$p4,chat=COALESCE(chat,$p5),generation=COALESCE(generation,$p6)
                WHERE origin=$p0 AND draft=$p1 AND agent=$p2 AND stage=$p7 AND (chat IS NULL OR chat=$p5)
                """,row.Origin,row.Draft,row.Agent,stage,Now,chat,generation,row.Stage)==1);
    }

    private static string Key(string folder)=>OperatingSystem.IsWindows()?Path.GetFullPath(folder).ToUpperInvariant():Path.GetFullPath(folder);
    private static bool Ready(PlanProgress p,string agent)=>p.State=="running" && p.Deliveries.Any(d=>d.Agent==agent && d.Host=="grok-build") &&
        p.Tasks?.Any(t=>t.Task.Assignee==agent && t.State=="queued" &&
            (t.Task.DependsOn??[]).All(id=>p.Tasks.Any(dep=>dep.Task.Id==id && dep.State=="done")))==true;

    public static void Prepare(string root,string origin,string draft,string agent)
    {
        var run=new DispatchCatalog(root,true,origin).Status(draft,true);
        if (run.Workspace is not {} folder || !Ready(run,agent))
            throw new InvalidOperationException("原任务需要已确认、依赖已就绪且仍待 Grok 领取。");
        string server=GrokHookInstall.ProjectServer(folder,root),key=Key(folder);
        var store=new Store(root);
        var prior=File.Exists(Path.Combine(root,FileName))?store.Current(key,server,agent):null;
        if (prior is not null && (prior.Origin!=origin || prior.Draft!=draft) &&
            Ready(new DispatchCatalog(root,true,prior.Origin).Status(prior.Draft,true),agent))
            throw new InvalidOperationException("这个工程已有一张待桌面聊天领取的原票。");
        store.Arm(key,server,agent,origin,run,prior?.Draft);
    }

    internal static Dictionary<string,GrokDesktopObservation> ForRun(string root,string origin,string id)=>
        File.Exists(Path.Combine(root,FileName))?new Store(root,true).ForRun(origin,id).ToDictionary(e=>e.Agent,e=>e.Observation):[];

    internal static string? Observe(string root,string folder,string server,string agent,JsonElement input,string kind,string? chat,string? joinedProject=null)
    {
        if (!File.Exists(Path.Combine(root,FileName))) return null;
        var store=new Store(root);
        if (store.Current(Key(folder),server,agent) is not {} row) return null;
        if (kind=="workspaceOpen")
        {
            if (row.Stage=="prepared") store.Observe(row,"workspace");
            return null;
        }
        if (string.IsNullOrWhiteSpace(chat) || chat.Length>200 || row.Chat is not null && row.Chat!=chat) return null;
        if (kind=="afterMCPExecution")
        {
            if (joinedProject==row.Project && row.Stage!="joined") store.Observe(row,"joined",chat);
            return null;
        }
        if (kind=="sessionEnd")
        {
            if (row.Chat==chat) store.Observe(row,"ended",chat);
            return null;
        }
        if (kind is not ("sessionStart" or "stop") || !Ready(new DispatchCatalog(root,true,row.Origin).Status(row.Draft,true),agent)) return null;
        string prompt=$"本工程的 Bifrost 桌面派工已经确认。用 {server}.project_join 加入 {JsonSerializer.Serialize(row.Project)}，agent 为 {JsonSerializer.Serialize(agent)}。用返回的 member 调用同一服务的 work_next，按领取到的任务号完成工作，并通过 work_finish 交付。";
        if (kind=="sessionStart")
        {
            if (!input.TryGetProperty("is_background_agent",out var bg) || bg.ValueKind!=JsonValueKind.False ||
                CodexAppServer.StringField(input,"composer_mode") is "ask" or "edit") return null;
            if (row.Stage=="session" && row.Chat==chat) return prompt;
            return row.Stage is ("prepared" or "workspace") && store.Observe(row,"session",chat)?prompt:null;
        }
        if (row.Chat!=chat || CodexAppServer.StringField(input,"status")!="completed" ||
            CodexAppServer.StringField(input,"generation_id") is not {Length:>0 and <=200} gen) return null;
        if (row.Stage=="offered" && row.Generation==gen) return prompt;
        return row.Stage=="session" && store.Observe(row,"offered",chat,gen)?prompt:null;
    }
}
