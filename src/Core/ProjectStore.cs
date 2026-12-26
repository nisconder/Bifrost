using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace HarnessBridge;

internal sealed partial class ProjectStore : SqliteStore
{
    public ProjectStore(string directory,bool readOnly=false) : base(directory,"project.sqlite",readOnly)
    {
        if (readOnly) return;
        Initialize("""
            CREATE TABLE IF NOT EXISTS members(name TEXT PRIMARY KEY, host TEXT NOT NULL, token TEXT NOT NULL UNIQUE,
                ack INTEGER NOT NULL DEFAULT 0, port INTEGER, instance TEXT, wake_token TEXT);
            CREATE TABLE IF NOT EXISTS planned_hosts(name TEXT PRIMARY KEY,host TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS board_identity(id INTEGER PRIMARY KEY CHECK(id=1),name TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS worker_contact(name TEXT PRIMARY KEY,seen INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS plan(id INTEGER PRIMARY KEY CHECK(id=1), owner TEXT NOT NULL, body TEXT NOT NULL,
                context TEXT NOT NULL, original_tasks TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS tasks(id TEXT PRIMARY KEY, assignee TEXT NOT NULL, instruction TEXT NOT NULL,
                acceptance TEXT NOT NULL, creator TEXT NOT NULL, state TEXT NOT NULL DEFAULT 'queued', result TEXT);
            CREATE INDEX IF NOT EXISTS task_owner ON tasks(assignee,state);
            CREATE TABLE IF NOT EXISTS deps(task TEXT NOT NULL REFERENCES tasks(id), needs TEXT NOT NULL REFERENCES tasks(id),
                initial INTEGER NOT NULL DEFAULT 1,
                PRIMARY KEY(task,needs));
            CREATE TABLE IF NOT EXISTS questions(id TEXT PRIMARY KEY, task TEXT NOT NULL REFERENCES tasks(id),
                asker TEXT NOT NULL, recipient TEXT NOT NULL, question TEXT NOT NULL, answer TEXT);
            CREATE TABLE IF NOT EXISTS events(seq INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, actor TEXT NOT NULL,
                recipient TEXT, task TEXT, reference TEXT, body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS event_clock(seq INTEGER PRIMARY KEY REFERENCES events(seq),at INTEGER NOT NULL);
            CREATE TRIGGER IF NOT EXISTS record_event_time AFTER INSERT ON events BEGIN
                INSERT INTO event_clock(seq,at) VALUES(new.seq,CAST(unixepoch('subsec')*1000 AS INTEGER));
            END;
            CREATE INDEX IF NOT EXISTS events_to ON events(recipient,seq);
            CREATE INDEX IF NOT EXISTS events_by_task ON events(task,seq);
            CREATE UNIQUE INDEX IF NOT EXISTS message_keys ON events(actor,reference) WHERE kind IN ('message','note');
            CREATE TABLE IF NOT EXISTS delivery_evidence(seq INTEGER PRIMARY KEY REFERENCES events(seq),data TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS task_reviews(completion INTEGER PRIMARY KEY REFERENCES events(seq),
                task TEXT NOT NULL REFERENCES tasks(id),request INTEGER NOT NULL UNIQUE REFERENCES events(seq));
            CREATE INDEX IF NOT EXISTS reviews_by_task ON task_reviews(task,request DESC);
            CREATE TABLE IF NOT EXISTS wake_baseline(id INTEGER PRIMARY KEY CHECK(id=1),seq INTEGER NOT NULL);
            INSERT OR IGNORE INTO wake_baseline(id,seq) SELECT 1,COALESCE(MAX(seq),0) FROM events;
            """);
    }

    internal static string Name(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 120 || value.Trim() != value || value.Any(char.IsControl))
            throw new ArgumentException("项目、成员和任务标识需要 1 至 120 个字符，首尾不能有空白。");
        return value.Normalize();
    }

    internal static string Body(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 100_000)
            throw new ArgumentException("请提供非空文本，每项最多十万个字符。");
        return value;
    }

    private static long Event(SqliteTransaction tx, string kind, string from, string? to, string? task,
        string? reference, string body, string? evidence = null)
    {
        long seq = (long)Scalar(tx, """
            INSERT INTO events(kind,actor,recipient,task,reference,body) VALUES($p0,$p1,$p2,$p3,$p4,$p5) RETURNING seq
            """, kind, from, to, task, reference, body)!;
        if (evidence is not null) Execute(tx,"INSERT INTO delivery_evidence(seq,data) VALUES($p0,$p1)",seq,evidence);
        return seq;
    }

    internal string Join(string name, string host, ProjectRoute route,string? project=null) => InTransaction(tx =>
    {
        if (Scalar(tx,"SELECT 1 FROM planned_hosts WHERE name=$p0 AND host!=$p1",name,host) is not null)
            throw new InvalidOperationException("这个成员已在批准的分工中绑定到其他宿主。");
        Execute(tx, "INSERT INTO members(name,host,token) VALUES($p0,$p1,$p2) ON CONFLICT(name) DO NOTHING",
            name, host, Convert.ToHexString(RandomNumberGenerator.GetBytes(24)));
        string token = (string?)Scalar(tx, "SELECT token FROM members WHERE name=$p0 AND host=$p1", name, host)
            ?? throw new InvalidOperationException("该成员名已由另一个宿主使用。请给这个聊天选择独立成员名。");
        if (project is not null) Execute(tx,"INSERT OR IGNORE INTO board_identity(id,name) VALUES(1,$p0)",project);
        Attach(tx, name, route);
        Contact(tx,name);
        return token;
    });

    internal string Identify(string token, string host) => InTransaction(tx =>
        (string?)Scalar(tx, "SELECT name FROM members WHERE token=$p0 AND host=$p1", token, host)
        ?? throw new ArgumentException("此成员句柄与当前项目或宿主不匹配。"), true);

    internal bool HasMember(string agent,string host) => InTransaction(tx =>
        Scalar(tx,"SELECT 1 FROM members WHERE name=$p0 AND host=$p1",agent,host) is not null,true);
    internal string? MemberHost(string name)=>InTransaction(tx=>(string?)Scalar(tx,"SELECT host FROM members WHERE name=$p0",name),true);
    private static void Contact(SqliteTransaction tx,string name)=>Execute(tx,"INSERT INTO worker_contact(name,seen) VALUES($p0,$p1) ON CONFLICT(name) DO UPDATE SET seen=excluded.seen",name,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    internal bool HasLiveReader(string name,long idleSince=0)=>InTransaction(tx=>Scalar(tx,
        "SELECT 1 FROM worker_contact WHERE name=$p0 AND seen>=$p1 AND seen>$p2",name,
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-10_000,idleSince) is not null,true);

    private static void Attach(SqliteTransaction tx, string name, ProjectRoute route) => Execute(tx,
        "UPDATE members SET port=$p1,instance=$p2,wake_token=$p3 WHERE name=$p0", name, route.Port, route.Instance, route.Token);
    internal void Attach(string name, ProjectRoute route) => InTransaction(tx => { Attach(tx,name,route); return true; });
    internal void Detach(string instance) => InTransaction(tx => Execute(tx,
        "UPDATE members SET port=NULL,instance=NULL,wake_token=NULL WHERE instance=$p0",instance));
    internal List<ProjectRoute> Routes() => InTransaction(tx =>
        Select(tx, "SELECT DISTINCT port,instance,wake_token FROM members WHERE port IS NOT NULL",
            r => new ProjectRoute(r.GetInt32(0),r.GetString(1),r.GetString(2))), true);

    private static ProjectPlan? Plan(SqliteTransaction tx) => Select(tx, "SELECT owner,body,context FROM plan WHERE id=1",
        r => new ProjectPlan(r.GetString(0),r.GetString(1),r.GetString(2))).SingleOrDefault();
    private static ProjectPlan RequirePlan(SqliteTransaction tx) => Plan(tx) ?? throw new InvalidOperationException("请先发布已经确定的计划。");

    internal string? RegisteredName() => InTransaction(tx=>(string?)Scalar(tx,"SELECT name FROM board_identity WHERE id=1"),true);
    internal string BoardName() => RegisteredName() ?? throw new InvalidOperationException("请在本聊天用原 project 和 agent 恢复 project_join 后重试。");
    internal List<string> UnfinishedOwners() => InTransaction(tx=>Select(tx,"SELECT DISTINCT assignee FROM tasks WHERE state!='done'",r=>r.GetString(0)),true);

    internal (ProjectPlan Plan,WorkItem[] Tasks) PublishedBy(string host) => InTransaction(tx=>
    {
        var plan=RequirePlan(tx);
        if (Scalar(tx,"SELECT 1 FROM members WHERE name=$p0 AND host=$p1",plan.Owner,host) is null)
            throw new InvalidOperationException("只能从原计划负责人的宿主恢复已发布项目的派工。");
        var original=(string)Scalar(tx,"SELECT original_tasks FROM plan WHERE id=1")!;
        return (plan,JsonSerializer.Deserialize<WorkItem[]>(original)!);
    },true);

    private static WorkItem Normalize(WorkItem? item)
    {
        if (item is null) throw new ArgumentException("任务不能为空。");
        var deps = (item.DependsOn ?? []).Select(Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new(Name(item.Id),Name(item.Assignee),Body(item.Instruction),Body(item.Acceptance),deps);
    }

    private static void InsertTask(SqliteTransaction tx, WorkItem item, string creator)
        => Execute(tx, "INSERT INTO tasks(id,assignee,instruction,acceptance,creator) VALUES($p0,$p1,$p2,$p3,$p4)",
            item.Id,item.Assignee,item.Instruction,item.Acceptance,creator);

    private static void LinkTask(SqliteTransaction tx, WorkItem item, string creator)
    {
        foreach (string need in item.DependsOn!)
            Execute(tx,"INSERT INTO deps(task,needs) VALUES($p0,$p1)",item.Id,need);
        Event(tx,"assigned",creator,item.Assignee,item.Id,null,item.Instruction);
    }

    internal static WorkItem[] ValidateTasks(WorkItem[] tasks)
    {
        if (tasks is null || tasks.Length == 0) throw new ArgumentException("已定计划至少需要一项工作。");
        var normalized = tasks.Select(Normalize).ToArray();
        var byId = normalized.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var remaining = byId.ToDictionary(p => p.Key, p => p.Value.DependsOn!.Length);
        var followers = normalized.SelectMany(t => t.DependsOn!.Select(d => (Need:d, Child:t.Id))).ToLookup(p => p.Need);
        var ready = new Queue<string>(remaining.Where(p => p.Value == 0).Select(p => p.Key));
        int visited = 0;
        while (ready.TryDequeue(out string? id))
        {
            visited++;
            foreach (var (_, child) in followers[id]) if (--remaining[child] == 0) ready.Enqueue(child);
        }
        if (visited != normalized.Length) throw new ArgumentException("任务依赖不存在或形成了环。");
        return normalized;
    }

    internal string Publish(string actor, string plan, string context, WorkItem[] tasks,IReadOnlyDictionary<string,string>? hosts=null)
    {
        Body(plan); Body(context);
        var normalized = ValidateTasks(tasks);
        string original = JsonSerializer.Serialize(normalized);
        return InTransaction(tx =>
        {
            if (hosts is not null) foreach (var (name,host) in hosts)
            {
                if (Scalar(tx,"SELECT 1 FROM members WHERE name=$p0 AND host!=$p1 UNION ALL SELECT 1 FROM planned_hosts WHERE name=$p0 AND host!=$p1",name,host) is not null)
                    throw new InvalidOperationException("已登记成员的宿主与获批分工不一致。");
                Execute(tx,"INSERT OR IGNORE INTO planned_hosts(name,host) VALUES($p0,$p1)",name,host);
            }
            if (Plan(tx) is { } previous)
            {
                if (previous != new ProjectPlan(actor,plan,context) ||
                    (string?)Scalar(tx,"SELECT original_tasks FROM plan WHERE id=1") != original)
                    throw new InvalidOperationException("该项目已有已定计划。可发布补充任务或共享变更说明。");
                return "published";
            }
            Execute(tx,"INSERT INTO plan(id,owner,body,context,original_tasks) VALUES(1,$p0,$p1,$p2,$p3)",actor,plan,context,original);
            Event(tx,"plan",actor,null,null,null,plan);
            foreach (var item in normalized) InsertTask(tx,item,actor);
            foreach (var item in normalized) LinkTask(tx,item,actor);
            return "published";
        });
    }

    internal string Assign(string actor, WorkItem task)
    {
        var item = Normalize(task);
        return InTransaction(tx =>
        {
            RequirePlan(tx);
            var previous = Status(tx,item.Id);
            if (previous is not null)
            {
                var existing = previous.Task;
                if (previous.CreatedBy != actor || existing.Assignee != item.Assignee || existing.Instruction != item.Instruction ||
                    existing.Acceptance != item.Acceptance || !Select(tx,"SELECT needs FROM deps WHERE task=$p0 AND initial=1 ORDER BY needs",
                        r => r.GetString(0),item.Id).SequenceEqual(item.DependsOn!))
                    throw new InvalidOperationException("此任务标识已用于另一条派工。");
                return item.Id;
            }
            foreach (string need in item.DependsOn!)
                if (Scalar(tx,"SELECT 1 FROM tasks WHERE id=$p0",need) is null)
                    throw new ArgumentException("补充任务的依赖必须是已有任务。");
            InsertTask(tx,item,actor);
            LinkTask(tx,item,actor);
            return item.Id;
        });
    }

    internal string? CoordinatedProject(string actor)=>InTransaction(tx=>(string?)Scalar(tx,
        "SELECT b.name FROM board_identity b JOIN plan p ON b.id=p.id WHERE p.owner=$p0",actor),true);
}
