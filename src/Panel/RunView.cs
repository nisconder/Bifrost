using System.Security.Cryptography;

namespace HarnessBridge.Panel;

public sealed record TaskLine(string Id,string Title,string Role,string Host,string Owner,string State,string Tone,string Dependencies)
{
    public string Time { get; init; }="";
    public string? Detail { get; init; }
    public string? OwnershipIssue { get; init; }
    public string Label { get; init; }=State;
    public string Name=>Id+"   ·   "+Owner+"   ·   "+Label+"     "+Title;
    public string Glyph=>Tone switch {"red"=>"alert","blue"=>"pulse","green"=>"check","amber"=>"clock",_=>"link"};
}

public sealed record TaskReceipt(DateTimeOffset? Time,long? Event,string Text,string Tone="gray",string? Detail=null)
{
    public string When=>Time?.ToLocalTime().ToString("HH:mm:ss")??(Event is {} seq?"#"+seq:"");
    public string Tooltip=>(Time?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")??"")+(Event is {} n?"   ·   #"+n:"");
}

public sealed record OutputFile(string Path,string Sha256)
{
    public string Name=>System.IO.Path.GetFileName(Path);
    public string Location=>Path+Environment.NewLine+"SHA-256  "+Sha256;
    public string Checksum=>Sha256.Length<16?Sha256:"SHA-256  "+Sha256[..8].ToLowerInvariant()+"…"+Sha256[^6..].ToLowerInvariant();
    private static readonly HashSet<string> Extensions=new(StringComparer.OrdinalIgnoreCase)
        {".html",".htm",".txt",".md",".json",".csv",".pdf",".png",".jpg",".jpeg",".webp",".gif",".svg",".docx",".xlsx",".pptx"};
    public bool CanOpen=>Uri.TryCreate(Path,UriKind.Absolute,out var uri) && uri.IsFile && !uri.IsUnc && Extensions.Contains(System.IO.Path.GetExtension(Path));

    public async Task<bool> MatchesReceiptAsync()
    {
        await using var file=new FileStream(Path,FileMode.Open,FileAccess.Read,FileShare.Read,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);
        return string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(file)),Sha256,StringComparison.OrdinalIgnoreCase);
    }
}
public sealed record DeliveredWork(string TaskId,string Owner,long Event,string Result,string? Review,OutputFile[] Files)
{
    public string? Host { get; init; }
    public string Heading=>TaskId+"   /   "+(Host is null?Owner:RunView.Host(Host));
    public string Version { get; init; }="";
    public string Reference=>Version+"回执 #"+Event;
    public bool IsCurrent=>Review is null;
    public bool? OwnerVerified { get; init; }
    public string Proof=>!IsCurrent?"已退回":OwnerVerified switch {true=>"原负责人已提交",false=>"署名待核对",_=>"未报告署名"};
    public string ProofTone=>!IsCurrent?"gray":OwnerVerified switch {true=>"green",false=>"red",_=>"gray"};
}

// One board snapshot feeds the sidebar, task list, timeline and output inspector.
internal sealed class RunView(PlanProgress p)
{
    internal PlanProgress Status=>p;
    internal readonly List<ChatWork> Work=p.Chat.Work;
    internal readonly string[] TargetHosts=p.Deliveries.Select(d=>d.Host).Union(p.Proposal?.Targets.Select(t=>t.Host)??[]).ToArray();
    // The sidebar needs the summary only. Build task indexes once a run is selected.
    private Dictionary<string,ChatWork> ById=>field??=Work.ToDictionary(w=>w.TaskId);
    private ILookup<string,ChatDelivery>? deliveries;
    private ILookup<string,TaskReview>? reviews;
    internal TaskReview? Review(string id)=>(reviews??=(p.Activity?.Revisions??[])
        .Where(v=>v.Review is not null).ToLookup(v=>v.TaskId,v=>v.Review!))[id].LastOrDefault();
    internal ChatDelivery? Peer(string agent)=>(deliveries??=p.Deliveries.ToLookup(d=>d.Agent))[agent].FirstOrDefault();

    // Picker order, captions and artwork all refer to the same bundled hosts.
    internal static readonly Dictionary<string,(string Name,string Asset,double Scale)> Hosts=new()
    {
        ["codex"]=("Codex","codex.png",1),
        ["antigravity"]=("Antigravity","antigravity.png",1),
        ["pi"]=("Pi Agent","pi.svg",.67),
        ["grok-build"]=("Grok 桌面","grok.svg",.72)
    };
    internal static string Host(string? id)=>Hosts.TryGetValue(id??"",out var host)?host.Name:id??"";
    private readonly Dictionary<string,OwnerSubmission> owners=p.OriginalHandoff is {} handoff
        ?handoff.Tasks.Concat(handoff.AdditionalSubmissions).ToDictionary(t=>t.TaskId):[];
    private static bool Verified(OwnerSubmission receipt,long? submitted)=>receipt.State=="done" &&
        submitted is not null && receipt.CompletionEvent==submitted && receipt.Owner==receipt.SubmittedBy &&
        receipt.ExpectedHost==receipt.SubmittedFrom;
    internal static string Tone(string state)=>state switch
    {
        "阻塞" or "blocked" or "question" or "error" or "offline" or "desktop_turn_required"=>"red",
        "待领取" or "待原负责人续办" or "waiting" or "overdue" or "queued" or "ready" or "sent"=>"amber",
        "已领取" or "working" or "running"=>"blue","已交付" or "complete"=>"green",_=>"gray"
    };
    internal static string ShortTime(DateTimeOffset? at)=>at?.ToLocalTime().ToString(
        at.Value.LocalDateTime.Date==DateTime.Today?"HH:mm":"MM-dd")??"";
    internal PanelRun Describe(PanelRun run)
    {
        var hosts=TargetHosts;
        string route=Host(run.CoordinatorHost)+(hosts.Length==0?"":" → "+Host(hosts[0])+(hosts.Length>1?" +"+(hosts.Length-1):""));
        var stage=p.Display?.Stage??p.State;
        bool resume=Work.Any(t=>t.State=="待原负责人续办");
        if (stage is "queued" or "waiting" or "ready" or "sent")
            stage=Work.Any(t=>t.State=="已领取")?"working":resume?"ready":stage;
        string label=stage switch
        {
            "draft"=>"待确认","offline"=>"离线","question"=>"待答复","desktop_turn_required"=>"待接入",
            "complete"=>"已交付","error"=>"读取失败","blocked"=>"阻塞","overdue"=>"待检查","ready" when resume=>"待续办",
            "working"=>"已领取","approved" or "queued"=>"排队中","waiting" or "ready" or "sent"=>"待领取",_=>"未完成"
        };
        int done=Work.Count(w=>w.State=="已交付" && (!owners.TryGetValue(w.TaskId,out var owner) || Verified(owner,w.CompletionEvent)));
        if (done<Work.Count(w=>w.State=="已交付")){stage="blocked";label="待核对";}
        var last=(p.Activity?.LastActions??[]).Select(a=>a.At)
            .Concat(Work.Select(t=>t.DeliveryAt))
            .Concat(p.Deliveries.Select(d=>d.GrokDesktop?.At))
            .Concat(p.Deliveries.Select(d=>d.StartDenied?.At)).Append(run.Created).Max();
        return run with {Stage=stage,Route=route,Label=label,Tone=Tone(stage),When=ShortTime(last),ObservedAt=last,
            Progress=Work.Count==0?"":done+"/"+Work.Count};
    }

    internal readonly record struct TaskContext(WorkItem Task,PlannedTask? Plan,ChatWork? Detail,ChatDelivery? Peer,WorkTiming? Timing,TaskLine Line);
    internal Dictionary<string,TaskContext> Rows=>field??=new(Work.Count);
    internal List<TaskLine> Tasks(string origin)
    {
        var planned=p.Division?.Tasks.ToDictionary(t=>t.Id);
        var targets=p.Proposal?.Targets.ToLookup(a=>a.Agent,a=>a.Host);
        var tasks=p.Tasks?.Select(w=>(w.Task,w.Timing)) ?? p.Proposal?.Tasks.Select(t=>(t,(WorkTiming?)null)) ?? [];
        return tasks.Select(item=>
        {
            var (t,timing)=item;
            var state=ById.GetValueOrDefault(t.Id);
            var ready=timing?.Ready?.Time;
            var delivery=Peer(t.Assignee);
            string? host=state?.Host??delivery?.Host??targets?[t.Assignee].FirstOrDefault();
            host??=t.Assignee==(p.Coordinator??p.Proposal?.Coordinator)?p.CoordinatorHost??origin:null;
            var plan=planned?.GetValueOrDefault(t.Id);
            string? title=plan?.Deliverable;
            if(string.IsNullOrWhiteSpace(title))title=t.Instruction.Split(['\r','\n','。'],StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??t.Id;
            var status=state?.State??"待确认";
            var receipt=owners.GetValueOrDefault(t.Id);
            bool mismatch=status=="已交付" && receipt is not null && !Verified(receipt,state?.CompletionEvent);
            var ownership=mismatch && receipt is not null?
                $"计划由 {Host(receipt.ExpectedHost)}（{receipt.Owner}）交付，回执来自 {Host(receipt.SubmittedFrom??"未知宿主")}（{receipt.SubmittedBy??"未署名"}）。":null;
            if(mismatch)status="阻塞";
            var delivered=state?.DeliveryAt<ready?null:state?.DeliveryAt;
            var review=Review(t.Id);
            var label=status switch
            {
                "阻塞" when mismatch=>"署名待核对",
                "待原负责人续办"=>"待续办",
                "待领取" when review is not null=>"退回待修",
                "已领取" when review is not null=>"返工中",
                "待领取" when delivered is not null && state?.DeliveryState=="sent"=>"已投递 · 待领",
                _=>status
            };
            string depends=string.Join("、",t.DependsOn??[]);
            string? detail=mismatch?"回执与原负责人或宿主不匹配":status=="等待依赖"?"等待 "+depends:
                status=="待领取" && review is not null?"原任务已退回，等待修订":
                state?.LastAction?.Kind=="question" && status=="阻塞"?"已提问，等待答复":state?.Blocker??state?.LastAction?.Kind switch
            {
                "native_action"=>state.LastAction.Detail,"completed"=>"提交回执 #"+state.CompletionEvent,
                "answer"=>"已答复，等待续办","assigned"=>"已分配","claimed"=>"已领取",_=>null
            };
            var time=state?.LastAction?.At;
            if (delivered is {} sent && (time is null || sent>time) && status!="已交付") time=sent;
            if (delivery?.GrokDesktop is {} observation && (time is null || observation.At>time) &&
                status=="待领取" && (ready is null || observation.At>=ready))
            {
                time=observation.At;
                detail=DesktopAction(observation);
            }
            var line=new TaskLine(t.Id,title,t.Assignee,host??"",host is null?t.Assignee:Host(host),status,Tone(status),depends)
                { Time=ShortTime(time),Detail=detail,Label=label,OwnershipIssue=ownership };
            Rows[t.Id]=new(t,plan,state,delivery,timing,line);
            return line;
        }).ToList();
    }

    internal List<DeliveredWork> Outputs()
    {
        var items=new Dictionary<(string,long),DeliveredWork>();
        static OutputFile[] Files(TaskEvidence? evidence)=>(evidence?.Files??[]).Select(f=>new OutputFile(f.Path,f.Sha256)).ToArray();
        foreach (var version in p.Activity?.Revisions??[])
            items[(version.TaskId,version.Event)]=new(version.TaskId,version.Owner,version.Event,version.Result,version.Review?.Feedback,Files(version.Evidence));
        foreach (var task in p.Tasks??[])
            if (task.State=="done" && task.Timing?.Completed is {} completion && !items.ContainsKey((task.Task.Id,completion.Event)))
                items[(task.Task.Id,completion.Event)]=new(task.Task.Id,task.Task.Assignee,completion.Event,task.Result??"",null,Files(task.Evidence));
        return items.Values.OrderByDescending(i=>i.Event).GroupBy(i=>i.TaskId).SelectMany(g=>g.Select((i,j)=>i with
        {
            Host=(i.IsCurrent?owners.GetValueOrDefault(i.TaskId)?.SubmittedFrom:null)??ById.GetValueOrDefault(i.TaskId)?.Host,
            OwnerVerified=i.IsCurrent && owners.TryGetValue(i.TaskId,out var receipt)?Verified(receipt,i.Event):null,
            Version=g.Count()>1||!i.IsCurrent?"v"+(g.Count()-j)+"   ·   ":""
        })).ToList();
    }
    private static string DesktopAction(GrokDesktopObservation seen)=>
        seen.Stage=="prepared"?"已登记 Grok 桌面接单请求":seen.Description;

    internal IOrderedEnumerable<TaskReceipt> Receipts(TaskLine row,IEnumerable<ObservedWork> actions)
    {
        var (_,_,_,peer,timing,_)=Rows[row.Id];
        var receipts=new List<TaskReceipt>();
        if (timing?.Ready is {} ready) receipts.Add(new(ready.Time,ready.Event,"任务已就绪"));
        if (timing?.Claimed is {} claim) receipts.Add(new(claim.Time,claim.Event,row.Owner+" 已领取任务","blue"));
        if (timing?.Completed is {} done) receipts.Add(row.OwnershipIssue is null
            ? new(done.Time,done.Event,row.Owner+" 已提交交付回执","green") : new(done.Time,done.Event,"交付署名待核对","red"));
        if (peer?.Pi?.Receipts?.GetValueOrDefault(row.Id) is {} receipt)
        {
            if (receipt.FirstAt is {} first) receipts.Add(new(first,null,"Pi 已收到派工","blue"));
            receipts.Add(new(receipt.At,null,receipt.FirstAt is null?"Pi 已收到派工":"Pi 已收到续办通知","blue"));
        }
        if (peer is {Pi:null, SentAt:{} sent} && (timing?.Ready?.Time is not {} start || sent>=start))
            receipts.Add(new(sent,null,"已投递到目标聊天","blue"));
        if (peer?.GrokDesktop is {} seen && (timing?.Ready?.Time is not {} since || seen.At>=since))
            receipts.Add(new(seen.At,null,DesktopAction(seen)));
        if (peer?.StartDenied is {} denied) receipts.Add(new(denied.At,null,"宿主拒绝接单请求","red",denied.Server+"/work_start"));
        string Name(string id)=>id==row.Role?row.Owner:id==p.Coordinator?Host(p.CoordinatorHost??id):Host(Peer(id)?.Host??id);
        var seenEvents=receipts.Select(r=>r.Event).ToHashSet();
        foreach(var action in actions)
        {
            if(!seenEvents.Add(action.Event))continue;
            string who=Name(action.Actor);
            var entry=action.Kind switch
            {
                "assigned"=>("已分配给 "+row.Owner,"gray",null),
                "claimed"=>(who+" 已继续处理","blue",null),
                "completed"=>(who+" 提交了结果","green",null),
                "previous_delivery"=>(who+" 提交了上一版","gray",null),
                "question"=>(who+" 提出问题","amber",action.Detail),
                "answer"=>(who+" 已答复","blue",action.Detail),
                "waiting"=>("等待上游任务","amber",null),
                "block_update"=>(who+" 更新了阻塞说明","amber",action.Detail),
                "native_action"=>(action.Detail,"blue",null),
                _=>((string.IsNullOrWhiteSpace(action.Detail)?action.Kind:action.Detail),"gray",null)
            };
            receipts.Add(new(action.At,action.Event,entry.Item1,entry.Item2,entry.Item3));
        }
        return receipts.OrderByDescending(e=>e.Time).ThenByDescending(e=>e.Event);
    }
    internal static TaskLine? Focus(IEnumerable<TaskLine> rows)=>rows.OrderBy(r=>r.State switch
        {"阻塞"=>0,"已领取"=>1,"待原负责人续办"=>2,"待领取"=>3,"待确认"=>4,"等待依赖"=>5,_=>6}).FirstOrDefault();

    internal (string Out,string Back,string Tone) Route(string host,List<TaskLine> rows)
    {
        var jobs=rows.Where(t=>t.Host==host && t.Role!=p.Coordinator).ToList();
        // A previous delivery to the same chat cannot acknowledge a newly appended task.
        var focus=Focus(jobs);
        var context=focus is null ? default : Rows[focus.Id];
        var timing=context.Timing;
        bool claimed=focus?.State is "已领取" or "已交付" || focus?.State=="阻塞" && timing?.Claimed is not null;
        bool sentHere=context.Detail?.DeliveryAt is {} at && (timing?.Ready is null || at>=timing.Ready.Time);
        string sent=p.State=="draft"?"待确认":focus?.State=="等待依赖"?"等待依赖":claimed?"已领取":
            p.Display?.Stage=="desktop_turn_required"?"待接入":
            focus?.State=="待原负责人续办"?"待续办":sentHere?"已投递":context.Peer?.State=="sending"?"投递中":"待投递";
        var back=jobs.Count>0 && jobs.All(t=>t.State=="已交付")?"已回传":
            jobs.Any(t=>t.State=="阻塞")?"等待处理":jobs.Any(t=>t.State=="待原负责人续办")?"待续办":
            jobs.Any(t=>t.State=="已领取")?"等待回传":p.State=="draft"?"未开始":"待回传";
        return (sent,back,back=="已回传"?"green":back=="等待处理"?"red":claimed?"blue":"gray");
    }
}
