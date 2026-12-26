namespace HarnessBridge;

internal sealed partial class ProjectStore : SqliteStore
{
    internal const string FileName="project.sqlite";
    internal static ProjectStore OpenPublished(string directory,string missing) =>
        File.Exists(Path.Combine(directory,FileName)) ? new(directory,true) : throw new ArgumentException(missing);

    public ProjectStore(string directory,bool readOnly=false) : base(directory,FileName,readOnly)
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

    internal static string Name(string? value) =>
        value is {Length: >0 and <=120} && value.Trim()==value && !value.Any(char.IsControl)
            ? value.Normalize() : throw new ArgumentException("项目、成员和任务标识需要 1 至 120 个字符，首尾不能有空白。");

    private static string? OptionalName(string? name) => name is null ? null : Name(name);

    internal static string Body(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length<=100_000
        ? value : throw new ArgumentException("请提供非空文本，每项最多十万个字符。");

    // Prepare normalized input before acquiring the write lock, including on retries.
    private T WriteValidated<TInput,T>(TInput input,Func<SqliteTransaction,TInput,T> change) => Write(tx=>change(tx,input));

    private static long Event(SqliteTransaction tx, string kind, string from, string? to, string? task,
        string? reference, string body, string? evidence = null)
    {
        long seq = (long)Scalar(tx, """
            INSERT INTO events(kind,actor,recipient,task,reference,body) VALUES($p0,$p1,$p2,$p3,$p4,$p5) RETURNING seq
            """, kind, from, to, task, reference, body)!;
        if (evidence is not null) Execute(tx,"INSERT INTO delivery_evidence(seq,data) VALUES($p0,$p1)",seq,evidence);
        return seq;
    }

    internal string Join(string name, string host, ProjectRoute route,string? project=null) => Write(tx =>
    {
        RejectStateIf(HasRow(tx,"SELECT 1 FROM planned_hosts WHERE name=$p0 AND host!=$p1",name,host), "这个成员已在批准的分工中绑定到其他宿主。");
        Execute(tx, "INSERT INTO members(name,host,token) VALUES($p0,$p1,$p2) ON CONFLICT(name) DO NOTHING",
            name, host, RandomNumberGenerator.GetHexString(48));
        string token = (string?)Scalar(tx, "SELECT token FROM members WHERE name=$p0 AND host=$p1", name, host)
            ?? throw new InvalidOperationException("该成员名已由另一个宿主使用。请给这个聊天选择独立成员名。");
        if (project is not null) Execute(tx,"INSERT OR IGNORE INTO board_identity(id,name) VALUES(1,$p0)",project);
        Attach(tx, name, route);
        Contact(tx,name);
        return token;
    });

    internal (string Agent,string? Project) Identify(string token,string host) =>
        ReadRows("SELECT name,(SELECT name FROM board_identity WHERE id=1) FROM members WHERE token=$p0 AND host=$p1",
            r=>(r.GetString(0),Optional(r,1)),token,host).SingleOrDefault() is (not null,_) member ? member :
            throw new ArgumentException("此成员句柄与当前项目或宿主不匹配。");

    internal bool HasMember(string agent,string host) => MemberHost(agent) is {} registered && registered==host;
    internal string? MemberHost(string name)=>ReadText("SELECT host FROM members WHERE name=$p0",name);
    private static void Contact(SqliteTransaction tx,string name)=>Execute(tx,"INSERT INTO worker_contact(name,seen) VALUES($p0,$p1) ON CONFLICT(name) DO UPDATE SET seen=excluded.seen",name,Now);
    internal bool HasLiveReader(string name,long idleSince=0)=>Read(tx=>HasRow(tx,
        "SELECT 1 FROM worker_contact WHERE name=$p0 AND seen>=$p1 AND seen>$p2",name,
        Now-10_000,idleSince));

    private static int Attach(SqliteTransaction tx, string name, ProjectRoute route) => Execute(tx,
        "UPDATE members SET port=$p1,instance=$p2,wake_token=$p3 WHERE name=$p0", name, route.Port, route.Instance, route.Token);
    internal void Attach(string name, ProjectRoute route) => Write(tx => Attach(tx,name,route));
    internal void Detach(string instance) => Write(
        "UPDATE members SET port=NULL,instance=NULL,wake_token=NULL WHERE instance=$p0",instance);
    internal List<ProjectRoute> Routes() => ReadRows("SELECT DISTINCT port,instance,wake_token FROM members WHERE port IS NOT NULL",
            r => new ProjectRoute(r.GetInt32(0),r.GetString(1),r.GetString(2)));

    private static ProjectPlan? Plan(SqliteTransaction tx) => Select(tx, "SELECT owner,body,context FROM plan WHERE id=1",
        r => new ProjectPlan(r.GetString(0),r.GetString(1),r.GetString(2))).SingleOrDefault();
    private const string NoPlan="请先发布已经确定的计划。";
    private static ProjectPlan RequirePlan(SqliteTransaction tx) => Plan(tx) ?? throw new InvalidOperationException(NoPlan);

    internal string? RegisteredName() => ReadText("SELECT name FROM board_identity WHERE id=1");
    internal string BoardName() => RegisteredName() ?? throw new InvalidOperationException("请在本聊天用原 project 和 agent 恢复 project_join 后重试。");
    internal List<string> UnfinishedOwners() => ReadRows("SELECT DISTINCT assignee FROM tasks WHERE state!='done'",r=>r.GetString(0));

    internal (ProjectPlan Plan,WorkItem[] Tasks) PublishedBy(string host) => Read(tx=>
    {
        var plan=RequirePlan(tx);
        RejectStateIf(!HasRow(tx,"SELECT 1 FROM members WHERE name=$p0 AND host=$p1",plan.Owner,host), "只能从原计划负责人的宿主恢复已发布项目的派工。");
        var original=(string)Scalar(tx,"SELECT original_tasks FROM plan WHERE id=1")!;
        return (plan,JsonSerializer.Deserialize<WorkItem[]>(original)!);
    });

    private static WorkItem Normalize(WorkItem? item)
    {
        RejectInputIf(item is null, "任务不能为空。");
        var deps = (item.DependsOn ?? []).Select(Name).Distinct().Order(StringComparer.Ordinal).ToArray();
        return new(Name(item.Id),Name(item.Assignee),Body(item.Instruction),Body(item.Acceptance),deps);
    }

    // Insert all vertices before their edges so a plan may refer to later tasks. The array order is the claim order.
    private static void InsertTasks(SqliteTransaction tx,string actor,params WorkItem[] tasks)
    {
        ExecuteRows(tx,"""
            INSERT INTO tasks(id,assignee,instruction,acceptance,creator) VALUES($p0,$p1,$p2,$p3,$p4);
            INSERT INTO events(kind,actor,recipient,task,body) VALUES('assigned',$p4,$p1,$p0,$p2)
            """,tasks.Select(t=>new object[]{t.Id,t.Assignee,t.Instruction,t.Acceptance,actor}));
        ExecuteRows(tx,"INSERT INTO deps(task,needs) VALUES($p0,$p1)",
            tasks.SelectMany(t=>t.DependsOn!.Select(need=>new object[]{t.Id,need})));
    }

    internal static WorkItem[] ValidateTasks(WorkItem[] tasks,HashSet<string>? peerInputs=null)
    {
        RejectInputIf(tasks is null || tasks.Length == 0, "已定计划至少需要一项工作。");
        var normalized = Array.ConvertAll(tasks,Normalize);
        var remaining=normalized.ToDictionary(t=>t.Id,t=>t.DependsOn!.Length);
        var followers=normalized.SelectMany(t=>t.DependsOn!.Select(id=>(id,t))).ToLookup(edge=>edge.id,edge=>edge.t);
        var ready=new Queue<WorkItem>(normalized.Where(t=>remaining[t.Id]==0));
        while (ready.TryDequeue(out var input))
        {
            remaining.Remove(input.Id);
            foreach (var next in followers[input.Id])
            {
                // A cross-owner handoff also reaches every downstream task, including indirect integrations.
                if (peerInputs!=null && (input.Assignee!=next.Assignee || peerInputs.Contains(input.Id))) peerInputs.Add(next.Id);
                if (--remaining[next.Id]==0) ready.Enqueue(next);
            }
        }
        RejectInputIf(remaining.Count!=0, "任务依赖不存在或形成了环。");
        return normalized;
    }

    internal string Publish(string actor,string plan,string context,WorkItem[] tasks,IReadOnlyDictionary<string,string>? hosts=null) =>
        PublishValidated(new(actor,Body(plan),Body(context)),ValidateTasks(tasks),hosts);

    internal string PublishValidated(ProjectPlan plan,WorkItem[] tasks,IReadOnlyDictionary<string,string>? hosts=null) =>
        WriteValidated(JsonSerializer.Serialize(tasks),(tx,original) =>
        {
            if (hosts is not null) Query(tx,"""
                INSERT OR IGNORE INTO planned_hosts(name,host) VALUES($p0,$p1);
                SELECT 1 FROM members WHERE name=$p0 AND host!=$p1 UNION ALL SELECT 1 FROM planned_hosts WHERE name=$p0 AND host!=$p1
                """,cmd=>cmd.ExecuteScalar() is null ? true : throw new InvalidOperationException("已登记成员的宿主与获批分工不一致。"),
                hosts.Select(h=>new object[]{h.Key,h.Value}));
            if (Execute(tx,"INSERT INTO plan(id,owner,body,context,original_tasks) VALUES(1,$p0,$p1,$p2,$p3) ON CONFLICT(id) DO NOTHING",
                plan.Owner,plan.Plan,plan.Context,original)==1)
            {
                Event(tx,"plan",plan.Owner,null,null,null,plan.Plan);
                InsertTasks(tx,plan.Owner,tasks);
            }
            else RejectStateIf(Plan(tx)!=plan || (string?)Scalar(tx,"SELECT original_tasks FROM plan WHERE id=1")!=original,
                "该项目已有已定计划。可发布补充任务或共享变更说明。");
            return "published";
        });

    internal string Assign(string actor, WorkItem task) => WriteValidated(Normalize(task),(tx,item) =>
    {
        var exists=Scalar(tx,"SELECT EXISTS(SELECT 1 FROM tasks WHERE id=$p0) FROM plan WHERE id=1",item.Id);
        RejectStateIf(exists is null, NoPlan);
        if (exists is 1L)
        {
            var previous=TaskRows(tx,"WHERE id=$p0",item.Id,initial:true).Single();
            RejectStateIf(previous.CreatedBy!=actor || (previous.Task with { DependsOn=item.DependsOn })!=item ||
                !previous.Task.DependsOn!.SequenceEqual(item.DependsOn!), "此任务标识已用于另一条派工。");
            return item.Id;
        }
        RejectInputIf(item.DependsOn!.Length>0 && HasRow(tx,"SELECT 1 FROM json_each($p0) WHERE value NOT IN (SELECT id FROM tasks)",
            JsonSerializer.Serialize(item.DependsOn)), "补充任务的依赖必须是已有任务。");
        InsertTasks(tx,actor,item);
        return item.Id;
    });

    internal string? CoordinatedProject(string actor)=>ReadText(
        "SELECT b.name FROM board_identity b JOIN plan p ON b.id=p.id WHERE p.owner=$p0",actor);
}
