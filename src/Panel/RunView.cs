using System.IO;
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
    public bool CanOpen=>Uri.TryCreate(Path,UriKind.Absolute,out var uri) && uri.IsFile && !uri.IsUnc &&
        new[]{".html",".htm",".txt",".md",".json",".csv",".pdf",".png",".jpg",".jpeg",".webp",".gif",".svg",".docx",".xlsx",".pptx"}
            .Contains(System.IO.Path.GetExtension(Path),StringComparer.OrdinalIgnoreCase);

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

internal static class RunView
{
    internal static string[] TargetHosts(PlanProgress? plan) =>
        plan?.Deliveries.Select(d=>d.Host).Concat(plan.Proposal?.Targets.Select(t=>t.Host)??[]).Distinct().ToArray()??[];

    internal static string Host(string? id)=>id switch {"pi"=>"Pi Agent","grok-build"=>"Grok 桌面","codex"=>"Codex","antigravity"=>"Antigravity",null=>"",_=>id};
    private static Dictionary<string,OwnerSubmission> Submissions(PlanProgress p)=>p.OriginalHandoff is {} handoff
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
    internal static PanelRun Describe(PanelRun run,PlanProgress p)
    {
        var hosts=TargetHosts(p);
        string route=Host(run.CoordinatorHost)+(hosts.Length==0?"":" → "+Host(hosts[0])+(hosts.Length>1?" +"+(hosts.Length-1):""));
        var stage=p.Display?.Stage??p.State;
        var work=p.Chat.Work;
        if (stage is "queued" or "waiting" or "ready" or "sent")
        {
            if (work.Any(t=>t.State=="已领取")) stage="working";
            else if (work.Any(t=>t.State=="待原负责人续办")) stage="ready";
        }
        string label=stage switch
        {
            "draft"=>"待确认","offline"=>"离线","question"=>"待答复","desktop_turn_required"=>"待接入",
            "complete"=>"已交付","error"=>"读取失败","blocked"=>"阻塞","overdue"=>"待检查",
            "working"=>"已领取","approved" or "queued"=>"排队中","waiting" or "ready" or "sent"=>"待领取",_=>"未完成"
        };
        if (stage=="ready" && work.Any(t=>t.State=="待原负责人续办"))label="待续办";
        var owners=Submissions(p);
        int done=work.Count(w=>w.State=="已交付" && (!owners.TryGetValue(w.TaskId,out var owner) || Verified(owner,w.CompletionEvent)));
        if (done<work.Count(w=>w.State=="已交付")){stage="blocked";label="待核对";}
        var last=(p.Activity?.LastActions??[]).Select(a=>a.At)
            .Concat(work.Select(t=>t.DeliveryAt))
            .Concat(p.Deliveries.Select(d=>d.GrokDesktop?.At))
            .Concat(p.Deliveries.Select(d=>d.StartDenied?.At)).Append(run.Created).Max();
        return run with {Stage=stage,Route=route,Label=label,Tone=Tone(stage),When=ShortTime(last),ObservedAt=last,
            Progress=work.Count==0?"":done+"/"+work.Count};
    }

    internal static List<TaskLine> Tasks(PlanProgress p,string origin)
    {
        var work=p.Chat.Work.ToDictionary(w=>w.TaskId);
        var ready=(p.Tasks??[]).ToDictionary(t=>t.Task.Id,t=>t.Timing?.Ready?.Time);
        var owners=Submissions(p);
        var planned=(p.Division?.Tasks??[]).ToDictionary(t=>t.Id);
        var tasks=p.Tasks?.Select(w=>w.Task)??p.Proposal?.Tasks??[];
        return tasks.Select(t=>
        {
            var state=work.GetValueOrDefault(t.Id);
            var delivery=p.Deliveries.FirstOrDefault(d=>d.Agent==t.Assignee);
            string? host=state?.Host??delivery?.Host??p.Proposal?.Targets.FirstOrDefault(a=>a.Agent==t.Assignee)?.Host;
            host??=t.Assignee==(p.Coordinator??p.Proposal?.Coordinator)?p.CoordinatorHost??origin:null;
            string? title=planned.GetValueOrDefault(t.Id)?.Deliverable;
            if(string.IsNullOrWhiteSpace(title))title=t.Instruction.Split(['\r','\n','。'],StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??t.Id;
            var status=state?.State??"待确认";
            var receipt=owners.GetValueOrDefault(t.Id);
            bool mismatch=status=="已交付" && receipt is not null && !Verified(receipt,state?.CompletionEvent);
            var ownership=mismatch && receipt is not null?
                $"计划由 {Host(receipt.ExpectedHost)}（{receipt.Owner}）交付，回执来自 {Host(receipt.SubmittedFrom??"未知宿主")}（{receipt.SubmittedBy??"未署名"}）。":null;
            if(mismatch)status="阻塞";
            var delivered=state?.DeliveryAt is {} when && (ready.GetValueOrDefault(t.Id) is not {} since || when>=since)
                ?state.DeliveryAt:null;
            var label=status switch
            {
                "阻塞" when mismatch=>"署名待核对",
                "待原负责人续办"=>"待续办",
                "待领取" when delivered is not null && state?.DeliveryState=="sent"=>"已投递 · 待领",
                _=>status
            };
            var review=p.Activity?.Revisions.LastOrDefault(r=>r.TaskId==t.Id && r.Review is not null)?.Review;
            if (review is not null && status=="待领取")label="退回待修";
            if (review is not null && status=="已领取")label="返工中";
            string? detail=mismatch?"回执与原负责人或宿主不匹配":status=="等待依赖"?"等待 "+string.Join("、",t.DependsOn??[]):
                status=="待领取" && review is not null?"原任务已退回，等待修订":
                state?.LastAction?.Kind=="question" && status=="阻塞"?"已提问，等待答复":state?.Blocker??state?.LastAction?.Kind switch
            {
                "native_action"=>state.LastAction.Detail,"completed"=>"提交回执 #"+state.CompletionEvent,
                "answer"=>"已答复，等待续办","assigned"=>"已分配","claimed"=>"已领取",_=>null
            };
            var time=state?.LastAction?.At;
            if (delivered is {} sent && (time is null || sent>time) && status!="已交付") time=sent;
            if (delivery?.GrokDesktop is {} observation && (time is null || observation.At>time) &&
                status=="待领取" && (ready.GetValueOrDefault(t.Id) is not {} start || observation.At>=start))
            {
                time=observation.At;
                detail=DesktopAction(observation);
            }
            return new TaskLine(t.Id,title,t.Assignee,host??"",host is null?t.Assignee:Host(host),status,Tone(status),string.Join("、",t.DependsOn??[]))
                { Time=ShortTime(time),Detail=detail,Label=label,OwnershipIssue=ownership };
        }).ToList();
    }

    internal static List<DeliveredWork> Outputs(PlanProgress p)
    {
        var items=new Dictionary<(string,long),DeliveredWork>();
        static OutputFile[] Files(TaskEvidence? evidence)=>(evidence?.Files??[]).Select(f=>new OutputFile(f.Path,f.Sha256)).ToArray();
        foreach (var version in p.Activity?.Revisions??[])
            items[(version.TaskId,version.Event)]=new(version.TaskId,version.Owner,version.Event,version.Result,version.Review?.Feedback,Files(version.Evidence));
        foreach (var task in p.Tasks??[])
            if (task.State=="done" && task.Timing?.Completed is {} completion && !items.ContainsKey((task.Task.Id,completion.Event)))
                items[(task.Task.Id,completion.Event)]=new(task.Task.Id,task.Task.Assignee,completion.Event,task.Result??"",null,Files(task.Evidence));
        var work=p.Chat.Work.ToDictionary(w=>w.TaskId);
        var owners=Submissions(p);
        return items.Values.GroupBy(item=>item.TaskId).OrderByDescending(g=>g.Max(v=>v.Event)).SelectMany(g=>g.OrderBy(i=>i.Event).Select((i,j)=>i with
        {
            Host=i.IsCurrent?owners.GetValueOrDefault(i.TaskId)?.SubmittedFrom??work.GetValueOrDefault(i.TaskId)?.Host:work.GetValueOrDefault(i.TaskId)?.Host,
            OwnerVerified=i.IsCurrent && owners.TryGetValue(i.TaskId,out var receipt)?Verified(receipt,i.Event):null,
            Version=g.Count()>1||!i.IsCurrent?"v"+(j+1)+"   ·   ":""
        }).Reverse()).ToList();
    }
    private static string DesktopAction(GrokDesktopObservation seen)=>
        seen.Stage=="prepared"?"已登记 Grok 桌面接单请求":seen.Description;

    internal static List<TaskReceipt> Receipts(PlanProgress p,TaskLine row,IEnumerable<ObservedWork>? history=null)
    {
        var task=p.Tasks?.FirstOrDefault(t=>t.Task.Id==row.Id);
        var peer=p.Deliveries.FirstOrDefault(d=>d.Agent==row.Role);
        var receipts=new List<TaskReceipt>();
        void Add(WorkMoment? m,string text,string tone)
        {
            if(m is not null) receipts.Add(new(m.Time,m.Event,text,tone));
        }
        Add(task?.Timing?.Ready,"任务已就绪","gray");
        Add(task?.Timing?.Claimed,row.Owner+" 已领取任务","blue");
        if(row.OwnershipIssue is not null)Add(task?.Timing?.Completed,"交付署名待核对","red");
        else Add(task?.Timing?.Completed,row.Owner+" 已提交交付回执","green");
        if (peer?.Pi is {} pi)
        {
            if (pi.Receipts?.GetValueOrDefault(row.Id) is {} receipt)
            {
                if (receipt.FirstAt is {} first) receipts.Add(new(first,null,"Pi 已收到派工","blue"));
                receipts.Add(new(receipt.At,null,receipt.FirstAt is null?"Pi 已收到派工":"Pi 已收到续办通知","blue"));
            }
        }
        else if (peer?.SentAt is {} sent && (task?.Timing?.Ready?.Time is not {} start || sent>=start))
            receipts.Add(new(sent,null,"已投递到目标聊天","blue"));
        if (peer?.GrokDesktop is {} seen && (task?.Timing?.Ready?.Time is not {} ready || seen.At>=ready))
            receipts.Add(new(seen.At,null,DesktopAction(seen)));
        if (peer?.StartDenied is {} denied) receipts.Add(new(denied.At,null,"宿主拒绝接单请求","red",denied.Server+"/work_start"));
        string Name(string id)=>id==row.Role?row.Owner:id==p.Coordinator?Host(p.CoordinatorHost??id):Host(p.Deliveries.FirstOrDefault(d=>d.Agent==id)?.Host??id);
        foreach(var action in (history??[]).Concat(p.Activity?.LastActions??[]).Where(a=>a.TaskId==row.Id))
        {
            if(receipts.Any(r=>r.Event==action.Event))continue;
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
        return receipts.OrderByDescending(e=>e.Time).ThenByDescending(e=>e.Event).ToList();
    }
    internal static TaskLine? Focus(IEnumerable<TaskLine> rows)=>rows.OrderBy(r=>r.State switch
        {"阻塞"=>0,"已领取"=>1,"待原负责人续办"=>2,"待领取"=>3,"待确认"=>4,"等待依赖"=>5,_=>6}).FirstOrDefault();

    internal static (string Out,string Back,string Tone) Route(PlanProgress p,string host,List<TaskLine> rows)
    {
        var jobs=rows.Where(t=>t.Host==host && t.Role!=p.Coordinator).ToList();
        // A previous delivery to the same chat cannot acknowledge a newly appended task.
        var focus=Focus(jobs);
        var peer=p.Deliveries.FirstOrDefault(d=>d.Agent==focus?.Role);
        var timing=p.Tasks?.FirstOrDefault(t=>t.Task.Id==focus?.Id)?.Timing;
        var row=p.Chat.Work.FirstOrDefault(w=>w.TaskId==focus?.Id);
        bool claimed=focus?.State is "已领取" or "已交付" || focus?.State=="阻塞" && timing?.Claimed is not null;
        bool sentHere=row?.DeliveryAt is {} at && (timing?.Ready is null || at>=timing.Ready.Time);
        string sent=p.State=="draft"?"待确认":focus?.State=="等待依赖"?"等待依赖":claimed?"已领取":
            p.Display?.Stage=="desktop_turn_required"?"待接入":
            focus?.State=="待原负责人续办"?"待续办":sentHere?"已投递":peer?.State=="sending"?"投递中":"待投递";
        var back=jobs.Count>0 && jobs.All(t=>t.State=="已交付")?"已回传":
            jobs.Any(t=>t.State=="阻塞")?"等待处理":jobs.Any(t=>t.State=="待原负责人续办")?"待续办":
            jobs.Any(t=>t.State=="已领取")?"等待回传":p.State=="draft"?"未开始":"待回传";
        return (sent,back,back=="已回传"?"green":back=="等待处理"?"red":claimed?"blue":"gray");
    }
}
