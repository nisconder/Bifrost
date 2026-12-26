using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HarnessBridge.Checks;

internal static class ProjectCheck
{
    private static void Verify(bool ok,string label)
    { if (!ok) throw new InvalidOperationException(label); }

    internal static async Task<JsonElement> Call(McpClient peer,string name,object input,bool expectError=false,CancellationToken ct=default)
    {
        var values = JsonSerializer.SerializeToElement(input).EnumerateObject()
            .ToDictionary(p => p.Name,p => (object?)p.Value.Clone());
        var result = await peer.CallToolAsync(name,values,cancellationToken:ct);
        string raw = string.Concat(result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Verify((result.IsError == true) == expectError,$"{name} unexpected MCP result: {raw}");
        return expectError ? JsonSerializer.SerializeToElement(raw) : JsonSerializer.Deserialize<JsonElement>(raw);
    }

    private static string Text(JsonElement e,string key) => e.GetProperty(key).GetString()!;
    private static JsonElement Assignment(JsonElement e) => e.GetProperty("assignment").GetProperty("work").GetProperty("task");
    private static long Cursor(JsonElement e) => e.GetProperty("cursor").GetInt64();
    private static bool Empty(JsonElement e,string key) => !e.TryGetProperty(key,out var value) || value.ValueKind == JsonValueKind.Null;
    private static bool Event(JsonElement e,string kind,string body) => e.GetProperty("events").EnumerateArray()
        .Any(x => Text(x,"kind") == kind && Text(x,"text") == body);

    private static async Task CheckConcurrentOpen(string root)
    {
        var folder=Directory.CreateDirectory(Path.Combine(root,"concurrent-open")).FullName;
        var options=new SqliteConnectionStringBuilder { DataSource=Path.Combine(folder,"project.sqlite"),Pooling=false };
        using var db=new SqliteConnection(options.ToString());
        db.Open();
        using var sql=db.CreateCommand();
        sql.CommandText="PRAGMA journal_mode=WAL";
        sql.ExecuteNonQuery();
        using var writer=db.BeginTransaction();
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var open=Task.Run(()=>
        {
            started.SetResult();
            return new ProjectStore(folder);
        });
        await started.Task;
        await Task.Delay(420); // Longer than the first SQLite busy timeout, shorter than the provider retry window.
        bool waited=!open.IsCompleted;
        writer.Commit();
        var board=await open.WaitAsync(TimeSpan.FromSeconds(8));
        Verify(waited && board.Snapshot("lead").Revision==0,"board creation did not survive a competing writer");

        board.Join("lead","codex",new(39001,"lead","test"));
        board.Publish("lead","plan","context",[new WorkItem("t","lead","work","ok")]);
        // The original provider reports a missing column on the first task read.
        // Opening an existing project to inspect unrelated records must still work.
        sql.CommandText="DROP INDEX task_owner; ALTER TABLE tasks RENAME COLUMN assignee TO missing";
        sql.ExecuteNonQuery();
        var old=new ProjectStore(folder);
        Verify(!old.Finished(),"missing task owner column lost the unfinished board state");
        try { _=old.Snapshot("lead"); }
        catch (SqliteException e) when (e.SqliteErrorCode==1) { return; }
        throw new InvalidOperationException("invalid task schema was silently accepted");
    }

    private static void CheckPublication(string root)
    {
        var board=new ProjectStore(Path.Combine(root,"publication"));
        const string who="O'Brien #1", lead="协调者", input="依赖 😄", other="上游.$\"名", text="多行 🧪\r\n\\u0000 \0 后半段";
        board.Join(who,"antigravity",new(39000,"peer","test"));
        board.Join(lead,"codex",new(39001,"lead","test"));
        // Forward references, non-ASCII identifiers and order all have to survive publication and replay.
        WorkItem[] tasks=[new("交付",who,text,"check",[other,input,other]),new(input,lead,text,"verify"),new(other,lead,"ok",text)];
        board.Publish(lead,"plan","context",tasks);
        board.Publish(lead,"plan","context",tasks);
        var view=board.Snapshot(who);
        Verify(view.Revision==4 && view.Tasks.Select(t=>t.Task.Id).SequenceEqual(tasks.Select(t=>t.Id)) &&
            view.Tasks[0].Task.Instruction==text && view.Tasks[2].Task.Acceptance==text &&
            view.Tasks[0].Task.DependsOn!.SequenceEqual(new[]{other,input}.Order(StringComparer.Ordinal)),
            "publication damaged task contents, order or dependencies");
        Verify(board.Next(who,null).Assignment is null,"dependent task was published as ready");
        foreach (var id in new[]{input,other})
        {
            Verify(board.Next(lead,null).Assignment!.Work.Task.Id==id,"task claim order changed");
            board.Finish(lead,id,"ok");
        }
        var packet=board.Next(who,null).Assignment!;
        Verify(packet.Work.Task.Id=="交付" && packet.Inputs.Count==2 && packet.Inputs.All(i=>i.State=="done"),"dependency handoff incomplete");
        var followup=new WorkItem("二次核验",who,"verify","ok",[input]);
        board.Assign(lead,followup);
        board.Finish(who,"交付","done");
        board.Next(who,null);
        board.Defer(who,followup.Id,[other,other]);
        var prior=board.Snapshot(lead);
        board.Assign(lead,followup);
        try { board.Assign(lead,followup with { DependsOn=[input,other] }); throw new InvalidOperationException("changed dependency was accepted"); }
        catch (InvalidOperationException e) when (e.Message.Contains("另一条派工")) { }
        Verify(board.Snapshot(lead).Revision==prior.Revision && prior.Tasks.Last().Task.DependsOn!.Length==2,
            "replay conflated planned and deferred dependencies");
    }

    private static void CheckDependencyErrors(string root)
    {
        var board=new ProjectStore(Path.Combine(root,"dependency-check"));
        board.Join("worker","codex",new(39002,"peer","test"));
        WorkItem[] items=[new("start","worker","do","ok"),new("middle","worker","then","ok",["start"]),
            new("end","worker","verify","ok",["middle"]),new("safe","other","ready","ok")];
        var hosts=new Dictionary<string,string>{{"worker","codex"},{"other","pi"}};
        void MustFail<T>(Action call,string message) where T:Exception
        {
            try { call(); }
            catch (T e) when (e.Message.Contains(message)) { return; }
            throw new InvalidOperationException("expected rejection: "+message);
        }
        MustFail<InvalidOperationException>(()=>board.Publish("worker","plan","ctx",items,
            new Dictionary<string,string>{{"other","codex"},{"worker","pi"}}),"已登记成员");
        Verify(board.Snapshot("worker").Plan is null,"conflicting host left a plan");
        board.Publish("worker","plan","ctx",items,hosts);
        MustFail<InvalidOperationException>(()=>board.Publish("worker","other","ctx",items,
            new Dictionary<string,string>{{"other","codex"}}),"已登记成员");
        board.Next("worker",null);
        var before=board.Snapshot("worker").Revision;
        MustFail<ArgumentException>(()=>board.Assign("worker",new("append","worker","do","ok",["safe","absent"])),"补充任务");
        MustFail<ArgumentException>(()=>board.Defer("worker","start",["safe","absent","end"]),"依赖任务不存在");
        MustFail<InvalidOperationException>(()=>board.Defer("worker","start",["safe","end","absent"]),"形成环");
        MustFail<InvalidOperationException>(()=>board.Defer("worker","start",["start"]),"形成环");
        var view=board.Snapshot("worker");
        Verify(view.Revision==before && view.Tasks.Count==4 && view.Tasks[0].Task.DependsOn!.Length==0,
            "failed dependency validation changed the board");
        Verify(board.Defer("worker","start",["safe","safe"])=="queued" &&
            board.Defer("worker","start",["safe"])=="queued" && board.Snapshot("worker").Revision==before+1,
            "replayed dependency created multiple waiting events");
    }

    private static async Task CheckListeners(string root,CancellationToken ct)
    {
        await using var coordinator=new ProjectCoordinator(new("codex","listeners",Path.Combine(root,"listeners"),null));
        async Task<string> Join(string who,string project="work") => (await coordinator.JoinAsync(project,who,ct)).Member;
        string lead=await Join("lead"),a=await Join("a"),b=await Join("b"),other=await Join("a","second");
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first=coordinator.NextAsync(a,null,10,ct);
        var second=coordinator.NextAsync(b,null,10,ct);
        var cancelled=coordinator.NextAsync(a,null,10,cancel.Token);
        var unrelated=coordinator.NextAsync(other,null,10,ct);
        cancel.Cancel();
        try { await cancelled; throw new InvalidOperationException("wait ignored cancellation"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Verify(!first.IsCompleted && !second.IsCompleted && !unrelated.IsCompleted,"pre-publication wake");
        await coordinator.PublishAsync(lead,"plan","context",[new("A","a","build","ok"),new("B","b","test","ok")],ct);
        // An independent poll would only repair a missing wake after three seconds.
        var replies=await Task.WhenAll(first,second).WaitAsync(TimeSpan.FromSeconds(2),ct);
        Verify(replies[0] is {Status:"work",Assignment.Work.Task.Id:"A"} &&
            replies[1] is {Status:"work",Assignment.Work.Task.Id:"B"} && !unrelated.IsCompleted,
            "publication did not wake all remaining readers of its own project");
        await coordinator.PublishAsync(other,"plan","context",[new("C","a","read","ok")],ct);
        Verify((await unrelated.WaitAsync(TimeSpan.FromSeconds(2),ct)).Assignment?.Work.Task.Id=="C","unrelated reader lost its signal");
        Console.WriteLine("PASS cancelled and concurrent work_next readers, two isolated project broadcasts.");
    }

    internal static async Task<int> RunAsync(string root,string exe)
    {
        await CheckConcurrentOpen(root);
        CheckPublication(root);
        CheckDependencyErrors(root);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var ct = limit.Token;
        await CheckListeners(root,ct);
        Task<McpClient> Start(string host) => McpClient.CreateAsync(new StdioClientTransport(new()
            { Name=host,Command=exe,Arguments=["--side",host,"--data",root] }),cancellationToken:ct);
        await using var lead = await Start("codex");
        McpClient builder = await Start("antigravity");
        await using var review = await Start("codex");
        try
        {
            const string project = "发布中文搜索";
            var leadKey = Text(await Call(lead,"project_join",new { project,agent="lead" }),"member");
            var buildKey = Text(await Call(builder,"project_join",new { project,agent="build" }),"member");
            var marker = Guid.NewGuid().ToString("N");
            var facts = "仓库 Search；验收命令 dotnet test；版本 " + marker;
            var tasks = new[]
            {
                new { id="impl",assignee="build",instruction="实现搜索",acceptance="边界测试通过",dependsOn=Array.Empty<string>() },
                new { id="docs",assignee="build",instruction="准备索引文档",acceptance="有使用示例",dependsOn=Array.Empty<string>() },
                new { id="accept",assignee="lead",instruction="交付验收",acceptance="验证实际结果",dependsOn=new[]{"impl"} },
                new { id="review",assignee="verify",instruction="复核搜索",acceptance="给出复核结论",dependsOn=new[]{"impl"} }
            };
            var cyclic = new[] { tasks[0] with { dependsOn=new[]{"accept"} },tasks[2] };
            await Call(lead,"work_assign",new { member=leadKey,task=tasks[0] },true);
            await Call(lead,"project_plan",new { member=leadKey,plan="已定",context=facts,tasks=cyclic },true);
            Verify(Empty(await Call(lead,"project_context",new { member=leadKey }),"plan"),"invalid plan partially persisted");
            var waitForPlan = Call(builder,"work_next",new { member=buildKey,waitSeconds=12 },ct:ct);
            await Task.Delay(300,ct);
            Verify(!waitForPlan.IsCompleted,"worker spun before plan");
            var publication = new { member=leadKey,plan="分工完成搜索交付",context=facts,tasks };
            var published = await Call(lead,"project_plan",publication);
            Verify(published.GetProperty("remoteAcks").GetInt32() >= 1,"actual A2A notification was not acknowledged");
            await Call(lead,"project_plan",publication);
            var initial = await waitForPlan;
            Verify(Text(Assignment(initial),"id") == "impl" && Text(initial.GetProperty("assignment").GetProperty("plan"),"context") == facts,
                "wrong assignment or missing approved context");
            var repeated = await Call(builder,"work_next",new { member=buildKey,waitSeconds=0 });
            Verify(Text(repeated,"status") == "resume" && Text(Assignment(repeated),"id") == "impl","lost claim not resumable");
            await Call(lead,"work_finish",new { member=leadKey,taskId="impl",result="wrong" },true);
            await Call(lead,"project_context",new { member=buildKey },true);
            var note = new { member=buildKey,key="schema-note",text="索引版本 2",taskId="impl" };
            var note1 = await Call(builder,"project_send",note);
            var note2 = await Call(builder,"project_send",note);
            Verify(note1.GetProperty("sequence").GetInt64() == note2.GetProperty("sequence").GetInt64(),"duplicate note");
            await Call(builder,"project_send",new { member=buildKey,key="schema-note",text="冲突" },true);
            var question = new { member=buildKey,taskId="impl",questionId="case",to="lead",question="是否区分大小写？" };
            await Call(builder,"work_block",question);
            await Call(builder,"work_block",question);
            var independent = await Call(builder,"work_next",new { member=buildKey,after=Cursor(initial),waitSeconds=0 });
            Verify(Text(Assignment(independent),"id") == "docs","blocked task stalled independent work");
            await Call(builder,"work_finish",new { member=buildKey,taskId="docs",result="docs/search.md" });
            var reviewKey = Text(await Call(review,"project_join",new { project,agent="verify" }),"member");
            var late = await Call(review,"project_context",new { member=reviewKey });
            Verify(Text(late.GetProperty("sharedNotes")[0],"text") == note.text && Text(late.GetProperty("plan"),"context") == facts,
                "late join lost context");
            await Call(review,"work_answer",new { member=reviewKey,questionId="case",answer="wrong" },true);
            var inbox = await Call(lead,"work_next",new { member=leadKey,waitSeconds=0 });
            Verify(Event(inbox,"question",question.question) && Empty(inbox,"assignment"),
                "wrong recipient or dependency started too early");
            var holding=new {member=leadKey,questionId="case",answer="已记录，等待外部确认",resolved=false};
            await Call(lead,"work_answer",holding);
            await Call(lead,"work_answer",holding);
            var held=await Call(builder,"work_next",new {member=buildKey,waitSeconds=0});
            Verify(Empty(held,"assignment") && held.GetProperty("events").EnumerateArray().Count(e=>Text(e,"kind")=="block_update")==1,
                "a pending answer resumed the task or duplicated a notification");
            var revision = (await Call(builder,"project_context",new { member=buildKey })).GetProperty("revision").GetInt64();
            var watch = Stopwatch.StartNew();
            var sleep = Call(builder,"work_next",new { member=buildKey,after=revision,waitSeconds=12 },ct:ct);
            await Task.Delay(350,ct);
            Verify(!sleep.IsCompleted,"blocked wait returned before answer");
            var answered = await Call(lead,"work_answer",new { member=leadKey,questionId="case",answer="统一使用小写" });
            var resumed = await sleep;
            var elapsed = watch.ElapsedMilliseconds;
            Verify(answered.GetProperty("remoteAcks").GetInt32() >= 1 && Text(Assignment(resumed),"id") == "impl" &&
                Text(resumed.GetProperty("assignment").GetProperty("clarifications")[0],"answer") == "统一使用小写","clarification did not unblock work");

            var subtask = new { member=buildKey,task=new { id="schema",assignee="verify",instruction="确认字段",acceptance="给出字段列表" } };
            await Call(builder,"work_assign",subtask);
            await Call(builder,"work_assign",subtask);
            await Call(builder,"work_defer",new { member=buildKey,taskId="impl",dependsOn=new[]{"schema","review"} },true);
            await Call(builder,"work_defer",new { member=buildKey,taskId="impl",dependsOn=new[]{"schema"} });
            await builder.DisposeAsync();
            await Call(lead,"project_send",new { member=leadKey,key="private",to="build",text="仅发给实现者 " + marker });
            var reviewTask = await Call(review,"work_next",new { member=reviewKey,waitSeconds=0 });
            Verify(Text(Assignment(reviewTask),"id") == "schema" && !Event(reviewTask,"message","仅发给实现者 " + marker),"wrong task or direct message leakage");
            await Call(review,"work_finish",new { member=reviewKey,taskId="schema",result="字段为 title" });
            builder = await Start("antigravity");
            var rejoined = await Call(builder,"project_join",new { project,agent="build" });
            Verify(Text(rejoined,"member") == buildKey,"restart changed identity");
            var afterRestart = await Call(builder,"work_next",new { member=buildKey,waitSeconds=0 });
            var packet = afterRestart.GetProperty("assignment");
            Verify(Text(Assignment(afterRestart),"id") == "impl" && Text(packet.GetProperty("inputs")[0],"result") == "字段为 title" &&
                Event(afterRestart,"message","仅发给实现者 " + marker),"restart lost deferred task, prerequisite result, or offline message");
            var done = new { member=buildKey,taskId="impl",result="搜索测试通过 " + marker };
            await Call(builder,"work_finish",done);
            await Call(builder,"work_finish",done);
            var dependents = await Task.WhenAll(Call(lead,"work_next",new { member=leadKey,after=Cursor(inbox),waitSeconds=0 }),
                Call(review,"work_next",new { member=reviewKey,after=Cursor(reviewTask),waitSeconds=0 }));
            Verify(Text(Assignment(dependents[0]),"id") == "accept" && Text(Assignment(dependents[1]),"id") == "review" &&
                dependents.All(d => Text(d.GetProperty("assignment").GetProperty("inputs")[0],"result") == done.result),"downstream inputs were not routed");
            await Task.WhenAll(Call(lead,"work_finish",new { member=leadKey,taskId="accept",result="交付通过" }),
                Call(review,"work_finish",new { member=reviewKey,taskId="review",result="复核通过" }));
            var final = await Call(lead,"project_context",new { member=leadKey });
            Verify(final.GetProperty("tasks").GetArrayLength() == 5 && final.GetProperty("tasks").EnumerateArray().All(t => Text(t,"state") == "done")
                && final.GetProperty("sharedNotes").GetArrayLength() == 1,"duplicate or incomplete work");
            var terminal = await Call(lead,"work_next",new { member=leadKey,after=final.GetProperty("revision").GetInt64(),waitSeconds=0 });
            Verify(Text(terminal,"status") == "complete","project never terminates");

            string other = Text(await Call(lead,"project_join",new { project="isolated",agent="lead" }),"member");
            watch.Restart();
            var idle = await Call(lead,"work_next",new { member=other,waitSeconds=1 });
            Verify(Text(idle,"status") == "timeout" && Cursor(idle) == 0 && watch.ElapsedMilliseconds >= 850,"timeout or project isolation failed");
            using var cancel = new CancellationTokenSource(350);
            try { await Call(lead,"work_next",new { member=other,waitSeconds=45 },ct:cancel.Token); throw new InvalidOperationException("wait ignored cancellation"); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            Verify((await Call(lead,"project_context",new { member=other })).GetProperty("tasks").GetArrayLength() == 0,"cancellation corrupted state");
            await MissedWakeAsync(root,lead,builder,ct);
            Console.WriteLine($"PASS project stdio: 3 independent agents, actual authenticated A2A wake, 5 completed tasks, DAG validation, dynamic delegation, targeted blockers and messages, offline restart, cursor replay, scoped context, timeout and cancellation. Block/answer round trip with 350 ms deliberate silence: {elapsed} ms.");
            return 0;
        }
        finally { await builder.DisposeAsync(); }
    }

    private static async Task MissedWakeAsync(string root,McpClient lead,McpClient worker,CancellationToken ct)
    {
        const string project = "missed-wake";
        var joined = await Task.WhenAll(Call(lead,"project_join",new { project,agent="lead" }),
            Call(worker,"project_join",new { project,agent="worker" }));
        var leadKey = Text(joined[0],"member");
        var workerKey = Text(joined[1],"member");
        var store = new ProjectStore(Path.Combine(root,"projects",workerKey.Split('.')[0]));
        var routes = store.Routes();
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy=false });
        using var denied = await http.PostAsync($"http://127.0.0.1:{routes[0].Port}/a2a",new StringContent("{}"),ct);
        Verify(denied.StatusCode == HttpStatusCode.Unauthorized,"project endpoint accepted an unauthenticated wake");
        Verify(!denied.Headers.WwwAuthenticate.Any(), "project wake must not challenge the caller like a paired mailbox");
        using var card = JsonDocument.Parse(await http.GetStringAsync($"http://127.0.0.1:{routes[0].Port}/.well-known/agent-card.json",ct));
        Verify(card.RootElement.GetProperty("version").GetString()=="1.0" &&
            card.RootElement.GetProperty("skills")[0].GetProperty("id").GetString()=="wake", "project wake card changed");
        var waiting = Call(worker,"work_next",new { member=workerKey,waitSeconds=10 },ct:ct);
        await Task.Delay(300,ct);
        Verify(!waiting.IsCompleted,"unexpected pre-plan wake");
        // Leave the receiver and its blocking MCP call alive, but make online notification impossible.
        foreach (var route in routes) store.Detach(route.Instance);
        var sent = await Call(lead,"project_plan",new { member=leadKey,plan="测试掉线通知",context="只使用已提交的工作记录",
            tasks=new[]{new { id="recover",assignee="worker",instruction="恢复提交后的工作",acceptance="同一编号" }} });
        Verify(sent.GetProperty("remoteAcks").GetInt32() == 0,"wake unexpectedly delivered");
        var recovered = await waiting;
        Verify(Text(recovered,"status") == "work" && Text(Assignment(recovered),"id") == "recover","committed work was stranded after a lost wake");
        var concurrent = await Task.WhenAll(Call(worker,"work_next",new { member=workerKey,after=0,waitSeconds=0 }),
            Call(worker,"work_next",new { member=workerKey,after=0,waitSeconds=0 }));
        Verify(concurrent.All(r => Text(r,"status") == "resume" && Text(Assignment(r),"id") == "recover" &&
            r.GetProperty("events").EnumerateArray().Count(e => Text(e,"kind") == "claimed") == 1),"concurrent replay duplicated an assignment");
        await Call(worker,"work_finish",new { member=workerKey,taskId="recover",result="已恢复" });
        Console.WriteLine("PASS concurrent first join, rejected unauthenticated A2A, blocked MCP call recovered from a deliberately lost wake, single claim under replay.");
    }
}
