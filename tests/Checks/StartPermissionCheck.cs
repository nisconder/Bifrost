using System.IO;
using System.Text.Json;

namespace HarnessBridge.Checks;

internal static class StartPermissionCheck
{
    private static void Check(bool ok,string why) { if (!ok) throw new InvalidOperationException(why); }

    internal static async Task Run(string root,CancellationToken ct)
    {
        string data=Path.Combine(root,"start-denials"),profile=Path.Combine(root,"transcript-fixture");
        string chat=Guid.NewGuid().ToString("D"), server=AntigravitySidecar.ConfiguredServerName, other="unrelated_bridge";
        var db=new DispatchCatalog(data);
        var draft=db.SaveDraft("接单回执","lead","派工","核对原作者",
            [new WorkItem("T","builder","实现","交付")],[new ChatTarget("builder",chat)],null,null,root);
        string id=draft.DraftId;
        db.PublishApproved(db.Approve(id,1));
        var job=db.Claim()!;
        db.MarkSend(job,"sent",null);
        var first=db.PendingAntigravityStarts(id).Single();
        var before=db.Status(id,true);
        // A blocked page directory must fail explicit recovery without advancing the saved revision.
        string obstacle=Path.Combine(data,"not-a-directory");
        File.WriteAllText(obstacle,"keep");
        var blockedPath=before with { Display=before.Display! with { Page=Path.Combine(obstacle,"page.html") } };
        try { db.SavePage(blockedPath); throw new InvalidOperationException("explicit page write swallowed an I/O error"); }
        catch (IOException) { }
        using var errors=new StringWriter();
        var previous=Console.Error;
        try
        {
            Console.SetError(errors);
            db.SavePiPage(blockedPath);
            Check(errors.ToString()=="","Pi tried to update an unrelated run");
            db.SavePiPage(blockedPath with {CoordinatorHost="pi"});
            new DispatchCatalog(data,true).SavePiPage(before with {CoordinatorHost="pi"});
        }
        finally { Console.SetError(previous); }
        Check(errors.ToString().Contains("IOException") && errors.ToString().Contains("SqliteException") &&
            File.ReadAllText(obstacle)=="keep","Pi progress failure was not reported or modified another file");
        Check(db.TrySavePage(before),"failed page update advanced its revision");
        db.SavePage(before);
        var at=DateTimeOffset.FromUnixTimeSeconds(first.QueuedAt/1000);
        object Call(string service,string ticket) => new {name="call_mcp_tool",args=new
            {ServerName=JsonSerializer.Serialize(service),ToolName=JsonSerializer.Serialize("work_start"),Arguments=JsonSerializer.Serialize(new {ticket})}};
        string Batch(int step,DateTimeOffset time,params object[] calls) => JsonSerializer.Serialize(new
            {step_index=step,source="MODEL",type="PLANNER_RESPONSE",status="DONE",created_at=time,tool_calls=calls});
        string Done(int step,DateTimeOffset time) => JsonSerializer.Serialize(new
            {step_index=step,source="MODEL",type="GENERIC",status="DONE",created_at=time});
        string Error(int step,DateTimeOffset time,string service,string source="MODEL") => JsonSerializer.Serialize(new
            {step_index=step,source,type="GENERIC",status="ERROR",created_at=time,
                error=$"permission check failed for mcp \"{service}/work_start\": user denied permission for mcp({service}/work_start)\nprivate host text"});
        string Transcript(string cid) => Path.Combine(Directory.CreateDirectory(Path.Combine(profile,".gemini","antigravity","brain",
            cid,".system_generated","logs")).FullName,"transcript.jsonl");
        string file=Transcript(chat);
        File.WriteAllLines(Transcript(Guid.NewGuid().ToString("D")),[Batch(1,at,Call(server,job.Ticket)),Error(2,at,server)]);
        File.WriteAllLines(file,[
            Error(1,at,server),
            Batch(2,at.AddMinutes(-2),Call(server,job.Ticket)),Error(3,at,server),
            Batch(4,at,Call(server,"wrong")),Error(5,at,server),
            Batch(6,at,Call(other,job.Ticket)),Error(7,at,server),
            Batch(8,at,Call(server,job.Ticket),Call(server,"wrong")),Error(9,at,server),
            Batch(10,at,Call(server,job.Ticket)),Error(11,at,other),Error(12,at,server),
            Batch(13,at,Call(server,job.Ticket)),Error(14,at,server,"USER"),
            Batch(15,at,Call(server,job.Ticket)),"partially written record",Error(17,at,server),
            Batch(18,at,Call(server,job.Ticket),new {name="call_mcp_tool",
                args=new {ServerName=server,ToolName="work_start",Arguments="{truncated"}}),Error(19,at,server),
            // A result in a different batch cannot be attributed to the ticket even at the same timestamp.
            Batch(20,at,Call(server,job.Ticket)),Batch(21,at,Call(other,job.Ticket)),Error(22,at,server)
        ]);
        var recovery=AntigravitySidecar.RecoverStartDenials(data,id,profile);
        Check(recovery==(0,0),"unrelated, old, ambiguous or user-authored failure attributed to the worker");
        File.AppendAllLines(file,[Batch(21,at,Call(other,job.Ticket),Call(server,job.Ticket)),Error(22,at,other),Error(23,at,server)]);
        using (var stop=CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var monitor=AntigravitySidecar.MonitorProgressAsync(data,stop.Token,profile);
            try
            {
                while (!File.ReadAllText(before.Display!.Page).Contains("mcp("+server+"/work_start)"))
                {
                    if (monitor.IsCompleted) await monitor;
                    await Task.Delay(40,ct);
                }
            }
            finally
            {
                stop.Cancel();
                try { await monitor; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
        var blocked=db.Status(id,true);
        var delivery=blocked.Deliveries.Single();
        Check(delivery is {State:"sent",Attempts:1,StartDenied.HostStep:23} && delivery.ConversationId==chat &&
            blocked is {SidecarOnline:false,Display.Stage:"blocked"} && blocked.Tasks!.Single().State=="queued" &&
            blocked.Display!.EventRevision==before.Display.EventRevision && blocked.Display.CatalogRevision==before.Display.CatalogRevision+1,
            "permission diagnostic claimed work, changed transport or was masked by a stopped service");
        string state=File.ReadAllText(ProgressPage.StateScriptPath(blocked.Display!.Page));
        Check(state.Contains("\"finished\":false") && !state.Contains("private host text") && !db.TrySavePage(before) &&
            AntigravitySidecar.RecoverStartDenials(data,id,profile)==(0,1),"stale writer or duplicate recovery damaged the progress page");

        // Two attempts by the same chat while the monitor is offline, without resending the dispatch.
        var repeatedAt=at.AddSeconds(6);
        var focus=new {name="update_focus"};
        File.AppendAllLines(file,[
            Batch(24,at,Call(server,job.Ticket)),Error(25,at,server),
            Batch(26,repeatedAt,focus,Call(server,job.Ticket)),Done(27,repeatedAt),Error(28,repeatedAt,server),
            Batch(29,repeatedAt,Call(server,"wrong")),Error(30,repeatedAt,server)
        ]);
        Check(AntigravitySidecar.RecoverStartDenials(data,id,profile)==(2,1),
            "later denials of the same dispatch were lost during offline recovery");
        var latest=db.Status(id,true);
        Check(latest.Deliveries.Single() is {State:"sent",Attempts:1,StartDenied.HostStep:28} &&
            latest.Deliveries.Single().StartDenied!.At==repeatedAt && latest.Tasks!.Single().State=="queued" &&
            latest.Display!.History.Count(e=>e.State=="start_denied")==3 &&
            latest.Display.EventRevision==before.Display.EventRevision && latest.Display.CatalogRevision==blocked.Display.CatalogRevision+2 &&
            latest.Display.Problem!.Contains("本次请求已结束") && File.ReadAllText(latest.Display.Page).Contains("第 28 步"),
            "a terminal refusal should show its latest receipt without advancing the task board");
        Check(!db.RecordStartDenial(first,delivery.StartDenied!) && !db.TrySavePage(blocked) &&
            AntigravitySidecar.RecoverStartDenials(data,id,profile)==(0,1),
            "an older observer replaced or duplicated the latest same-dispatch receipt");
        db.Retry(id,"builder");
        Check(db.Status(id,true).Deliveries.Single().StartDenied is null,"old denial remained after explicit retry");
        var retry=db.Claim()!;
        db.MarkSend(retry,"sent",null);
        Check(retry.Ticket==job.Ticket && retry.Chat==chat && !db.RecordStartDenial(first,delivery.StartDenied!) &&
            AntigravitySidecar.RecoverStartDenials(data,id,profile)==(0,0),"retry reused an earlier permission refusal");
        var second=db.PendingAntigravityStarts(id).Single();
        var later=DateTimeOffset.FromUnixTimeMilliseconds(second.QueuedAt).AddSeconds(1);
        File.AppendAllLines(file,[Batch(40,later,Call(server,job.Ticket)),Error(41,later,server)]);
        Check(AntigravitySidecar.RecoverStartDenials(data,id,profile)==(1,1) &&
            db.Status(id,true).Deliveries.Single() is {Attempts:2,StartDenied.HostStep:41},"new attempt did not get its own host receipt");
        db.Started(retry);
        Check(!db.RecordStartDenial(second,delivery.StartDenied!) && db.Status(id,true).Deliveries.Single() is {State:"started",StartDenied:null},
            "a late reader obscured the real claim");
        Console.WriteLine("PASS native start-denial monitor, offline batch recovery, repeated in-chat calls, stale observers and same-ticket dispatch retries.");
    }
}
