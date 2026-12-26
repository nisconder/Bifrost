using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HarnessBridge;

internal sealed class ProgressPage
{
    private sealed record DetailLine(string Text,string? Url=null);
    private sealed record TaskRowView(string Id,string Assignee,string State,string Timing,string Evidence,List<DetailLine> Details);
    private sealed record PeerView(string Who,string StateLabel,int Attempts,string? ProjectUrl,string? ChatUrl,
        bool IsCodex,string PlannedEffort,string ReportedEffort,string? DesktopIssue,string? AntigravityChat,string PlannedModel,string ReportedModel);
    private sealed record HistoryRowView(string Time,string Summary);
    private sealed record CanonicalState(string DraftId,string? Project,string? Workspace,string State,bool Finished,
        long EventRevision,long CatalogRevision,string Stage,string Headline,string? Problem,string Next,
        string? WorkspaceAccess,string? AntigravityWorkspace,List<PeerView> Peers,List<TaskRowView> Tasks,List<HistoryRowView> History);
    private readonly CanonicalState canonical;
    private readonly string path;
    internal string Fingerprint { get; }
    internal bool FilesPresent => File.Exists(path) && File.Exists(StateScriptPath(path));

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static string H(string? value)=>WebUtility.HtmlEncode(value??"");
    private static string Label(string state)=>state switch
    {
        "queued"=>"排队中","sending"=>"正在投递","sent"=>"已投递","started"=>"已接单","uncertain"=>"回执待确认",
        "complete" or "done"=>"已交付","running"=>"已领取","blocked"=>"被阻塞","settings_blocked"=>"等待匹配设置","awaiting_join"=>"等待加入",
        "start_denied"=>"接单权限被拒",_=>state
    };
    private static string Time(DateTimeOffset t)=>t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");
    internal static string StateScriptPath(string htmlPath)=>Path.ChangeExtension(htmlPath,".state.js");

    private static CanonicalState BuildCanonical(PlanProgress p,bool finished,long eventRevision,long catalogRevision)
    {
        var d=p.Display!;
        var tasks=new List<TaskRowView>();
        var chatWork=p.Chat.Work.ToDictionary(w=>w.TaskId);
        foreach (var task in p.Tasks??[])
        {
            var t=task.Task;
            var receipt=p.OriginalHandoff?.Tasks.FirstOrDefault(o=>o.TaskId==t.Id);
            var pending=(t.DependsOn??[]).Where(id=>p.Tasks!.Any(x=>x.Task.Id==id && x.State!="done")).ToArray();
            string state=task.State=="queued" ? pending.Length>0?"等待 "+string.Join("、",pending):"已就绪，待领取" : Label(task.State);
            long? completion=receipt?.CompletionEvent??task.Timing?.Completed?.Event;
            string? host=receipt?.SubmittedFrom??p.Activity?.Members.FirstOrDefault(m=>m.Name==t.Assignee)?.Host;
            string evidence=completion is {} n?$"事件 {n} · {host??t.Assignee}":"";
            static string Stamp(WorkMoment? moment) => moment is null?"—":(moment.Time?.ToLocalTime().ToString("HH:mm:ss.fff")+" #"+moment.Event).Trim();
            var details=new List<DetailLine>();
            if (chatWork.TryGetValue(t.Id,out var live))
            {
                if (live.State=="阻塞" || (task.State=="queued" && task.Timing?.Claimed is not null && pending.Length==0)) state=live.State;
                if (live.LastAction is {} a) details.Add(new($"{a.At?.ToLocalTime():yyyy-MM-dd HH:mm:ss} · #{a.Event} · {a.Actor} · {a.Detail}"));
                if (live.ChatUrl is {} url) details.Add(new("查看原 Codex 回合的工具日志与 diff",url));
                if (live.Host=="pi" && live.TargetChat is {} piChat)
                {
                    details.Add(new("Pi 会话 "+piChat));
                    if (live.PiWorkspace is {} cwd) details.Add(new("Pi 工作目录 · "+cwd));
                    var receiptPi=p.Deliveries.FirstOrDefault(peer=>peer.Agent==t.Assignee)?.Pi?.Receipts?.GetValueOrDefault(t.Id);
                    if (receiptPi?.FirstAt is {} first) details.Add(new($"Pi 已接收派工 · {first.ToLocalTime():yyyy-MM-dd HH:mm:ss}"));
                    if (live.DeliveryAt is {} at) details.Add(new((receiptPi?.FirstAt is null?"Pi 已接收派工":"Pi 已接收续办通知")+
                        $" · {at.ToLocalTime():yyyy-MM-dd HH:mm:ss}"));
                }
                if (live.Blocker is {} issue) details.Add(new(issue));
                if (live.PreviousBlocker is {} previous) details.Add(new("上一次阻塞 · "+previous));
            }
            void Files(TaskEvidence? version)
            {
                foreach (var f in version?.Files??[])
                {
                    var link=Uri.TryCreate(f.Path,UriKind.Absolute,out var u) && u.IsFile && !u.IsUnc?u.AbsoluteUri:null;
                    details.Add(new(f.Path+" · SHA-256 "+f.Sha256,link));
                }
            }
            foreach (var version in p.Activity?.Revisions.Where(v=>v.TaskId==t.Id && v.Review is not null)??[])
            {
                details.Add(new($"第 {version.Event} 号交付 · {version.Owner} · {version.Result}"));
                Files(version.Evidence);
                details.Add(new("返工反馈 · "+version.Review!.Feedback));
            }
            if (task.Result is {} result) details.Add(new(result));
            Files(task.Evidence);
            tasks.Add(new(t.Id,t.Assignee,state,$"{Stamp(task.Timing?.Ready)} → {Stamp(task.Timing?.Claimed)}",evidence,details));
        }
        var peers=new List<PeerView>();
        foreach (var peer in p.Deliveries)
        {
            string who=peer.Agent==peer.Host?peer.Host:peer.Agent+" · "+peer.Host;
            string? chatReference=peer.Host=="antigravity"
                ? string.Join(" · ",new[]{peer.CreatedTitle is {} title?"派工标题 "+title:null,
                    peer.ConversationId is {} chat?"对话 ID "+chat:null}.OfType<string>()) :
                peer.Pi is {} pi ? $"Pi · {pi.Chat} · {pi.State} · {peer.ReportedModel??pi.Model} / {peer.ReportedEffort??pi.Effort}" : null;
            peers.Add(new(who,peer.StartDenied is null?Label(peer.State):Label(peer.State)+" · 接单权限被拒",peer.Attempts,
                peer.Host=="codex"?p.CodexProjectUrl:null,peer.CodexChatUrl,
                peer.Host=="codex",p.ReasoningEffort??"沿用原聊天",peer.ReportedEffort??"尚未取得",peer.Desktop?.Issue,chatReference,
                p.Model??"沿用原聊天",peer.ReportedModel??"尚未取得"));
        }
        var history=new List<HistoryRowView>();
        foreach (var e in d.History)
            history.Add(new(Time(e.Time),$"{e.Agent} · {Label(e.State)}{(e.Detail is null?"":" · "+e.Detail)}"));
        return new(p.DraftId,p.Project,p.Workspace,p.State,finished,eventRevision,catalogRevision,
            d.Stage,d.Headline,d.Problem,d.Next,d.WorkspaceAccess,d.AntigravityWorkspace,peers,tasks,history);
    }

    internal ProgressPage(PlanProgress progress, bool finished, long eventRevision, long catalogRevision)
    {
        path = progress.Display!.Page;
        canonical = BuildCanonical(progress, finished, eventRevision, catalogRevision);
        Fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical, JsonOptions)));
    }

    internal void Write(long generation)
    {
        var now = DateTimeOffset.Now;
        var snapshot = new {
            canonical.DraftId, canonical.Project, canonical.Workspace, canonical.State, canonical.Finished,
            generation, canonical.EventRevision, canonical.CatalogRevision, Fingerprint, UpdatedAtMs = now.ToUnixTimeMilliseconds(),
            UpdatedAtText = Time(now), canonical.Stage, canonical.Headline, canonical.Problem, canonical.Next,
            canonical.WorkspaceAccess, canonical.AntigravityWorkspace, canonical.Peers, canonical.Tasks, canonical.History
        };

        var rows=new StringBuilder();
        foreach (var row in canonical.Tasks)
        {
            rows.Append($"<tr><th scope='row'>{H(row.Id)}</th><td>{H(row.Assignee)}</td><td>{H(row.State)}</td><td>{H(row.Timing)}</td><td>{H(row.Evidence)}");
            if (row.Details.Count>0)
            {
                rows.Append($"<details data-task='{H(row.Id)}'><summary>动作与交付详情</summary>");
                foreach (var line in row.Details)
                    rows.Append(line.Url is null?$"<p>{H(line.Text)}</p>":$"<p><a href='{H(line.Url)}'>{H(line.Text)}</a></p>");
                rows.Append("</details>");
            }
            rows.Append("</td></tr>");
        }

        var peers=new StringBuilder();
        foreach (var peer in canonical.Peers)
        {
            peers.Append($"<p><b>{H(peer.Who)}</b> · {H(peer.StateLabel)} · 投递尝试 {peer.Attempts} 次");
            if (peer.ProjectUrl is {} projectUrl) peers.Append($" · <a href='{H(projectUrl)}'>打开 Codex 工程</a>");
            if (peer.ChatUrl is {} chatUrl) peers.Append($" · <a href='{H(chatUrl)}'>查看原 Codex 聊天</a>");
            peers.Append("</p>");
            if (peer.AntigravityChat is {Length:>0} reference) peers.Append($"<p class='path'>{H(reference)}</p>");
            if (peer.IsCodex) peers.Append($"<p>Codex 模型 · 计划 {H(peer.PlannedModel)} · 宿主回执 {H(peer.ReportedModel)}</p><p>Codex 思考深度 · 计划 {H(peer.PlannedEffort)} · 宿主回执 {H(peer.ReportedEffort)}</p>");
            if (peer.DesktopIssue is {} issue) peers.Append($"<p class='problem'>{H(issue)}</p>");
        }

        var events=new StringBuilder();
        foreach (var e in canonical.History)
            events.Append($"<li><time>{H(e.Time)}</time><span>{H(e.Summary)}</span></li>");

        var problem=canonical.Problem is null?"":$"<p id='problem' class='problem'>{H(canonical.Problem)}</p>";
        string refreshNote=canonical.Finished?" · 按事件实时刷新（无脚本兜底：每 15 秒检查追加任务）":" · 按事件实时刷新（无脚本兜底：每 6 秒自动刷新）";
        int noscriptRefresh=canonical.Finished?15:6;
        string stateFileName=Path.GetFileName(StateScriptPath(path));
        string stateJson=JsonSerializer.Serialize(snapshot,JsonOptions).Replace("<","\\u003c",StringComparison.Ordinal);
        string stateScript="window.__hbProgress&&window.__hbProgress("+stateJson+");\n";
        string stateFileJson=JsonSerializer.Serialize(stateFileName,JsonOptions);

        string html=$$"""
            <!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><noscript><meta http-equiv='refresh' content='{{noscriptRefresh}}'></noscript>
            <title>{{H(canonical.Project)}} · 派工进度</title>
            <style>
            :root{color-scheme:light;--ink:#152d3d;--sub:#4a6070;--line:#cedbe0;--sea:#006f66;--issue:#973c20}*{box-sizing:border-box}
            body{margin:0;background:#eef4f6;color:var(--ink);font:16px/1.55 "Inter","Microsoft YaHei UI",sans-serif}main{max-width:920px;margin:28px auto;padding:clamp(18px,4vw,46px);background:white;border-top:6px solid var(--sea)}
            h1,h2,p{margin:0}h1{font-size:clamp(27px,5vw,44px);line-height:1.15;overflow-wrap:anywhere}h2{font-size:19px;margin-bottom:12px}.path,time,th{font-family:"IBM Plex Mono",Consolas,"Microsoft YaHei UI",monospace}
            .path{color:var(--sub);word-break:break-all;margin-top:8px;font-size:13px}.state{margin:28px 0 16px;padding:16px 20px;background:#e5f4f0;border-left:5px solid var(--sea)}.state h2{font-size:clamp(19px,3vw,28px);margin:0 0 5px}
            .problem{font-weight:600;color:var(--issue);overflow-wrap:anywhere}.blocked,.offline,.overdue,.question{border-color:var(--issue);background:#fcf0e9}
            section{margin:24px 0}.scroll{overflow-x:auto}table{width:100%;border-collapse:collapse;text-align:left}th,td{border-bottom:1px solid var(--line);padding:9px;vertical-align:top}
            thead{background:#f2f6f7}th{font-weight:600}time,footer{color:var(--sub);font-size:13px}ol{padding:0;list-style:none}li{display:grid;grid-template-columns:210px 1fr;gap:12px;padding:7px 0;border-top:1px solid var(--line)}a{color:#005d75}a:focus-visible{outline:3px solid var(--sea)}
            #stale{color:var(--issue);font-weight:700}footer{border-top:1px solid var(--line);padding-top:13px}@media(max-width:620px){main{margin:0}li{grid-template-columns:1fr;gap:2px}th,td{padding:7px 5px} }
            </style><main id="app" data-hb-generation="{{generation}}" data-hb-event-rev="{{canonical.EventRevision}}" data-hb-catalog-rev="{{canonical.CatalogRevision}}" data-hb-fingerprint="{{H(Fingerprint)}}" data-hb-stage="{{H(canonical.Stage)}}" data-hb-state="{{H(canonical.State)}}"><h1>{{H(canonical.Project)}}</h1><p class="path">{{H(canonical.Workspace)}}</p>
            <div id="stage-box" class="state {{H(canonical.Stage)}}"><h2 id="headline">{{H(canonical.Headline)}}</h2>{{problem}}<p id="next-text">{{H(canonical.Next)}}</p></div>
            <p id="stale" role="status"></p><div id="peers">{{peers}}</div><p id="workspace-access">{{H(canonical.WorkspaceAccess)}}</p>
            <p id="agy-workspace">{{H(canonical.AntigravityWorkspace)}}</p>
            <section><h2>任务与交付</h2><div class="scroll"><table><thead><tr><th>任务</th><th>负责人</th><th>最近确认的状态</th><th>解锁 → 首次领取</th><th>交付回执</th></tr></thead><tbody id="tasks-body">{{rows}}</tbody></table></div></section>
            <section id="timeline-section"{{(events.Length==0?" hidden":"")}}><h2>最近的投递记录</h2><ol id="timeline-list">{{events}}</ol></section><footer>最近更新 <time id="updated-time">{{H(Time(now))}}</time> · 修订 #<span id="rev-num">{{canonical.EventRevision}}</span><span id="refresh-note">{{refreshNote}}</span></footer></main>
            <script>
            (function(){
              const stateFile={{stateFileJson}}, byId=id=>document.getElementById(id);
              const app=byId('app'), stage=byId('stage-box'), tasks=byId('tasks-body'), peers=byId('peers');
              let current={{stateJson}}, seq=0, pending=false, timer;
              const text=(id,value)=>byId(id).textContent=value??'';
              function add(parent,tag,value,attrs={}){
                const el=Object.assign(document.createElement(tag),attrs);
                el.textContent=value??'';
                parent.append(el);
                return el;
              }
              const safeHref=url=>typeof url==='string' && /^(codex|https?):\/\//.test(url);
              function showPeer(p){
                const title=add(peers,'p');
                add(title,'b',p.who);
                title.append(' · '+p.stateLabel+' · 投递尝试 '+p.attempts+' 次');
                for(const [href,label] of [[p.projectUrl,'打开 Codex 工程'],[p.chatUrl,'查看原 Codex 聊天']]){
                  if(!safeHref(href))continue;
                  title.append(' · ');
                  add(title,'a',label,{href});
                }
                if(p.antigravityChat)add(peers,'p',p.antigravityChat,{className:'path'});
                if(p.isCodex){
                  add(peers,'p','Codex 模型 · 计划 '+p.plannedModel+' · 宿主回执 '+p.reportedModel);
                  add(peers,'p','Codex 思考深度 · 计划 '+p.plannedEffort+' · 宿主回执 '+p.reportedEffort);
                }
                if(p.desktopIssue)add(peers,'p',p.desktopIssue,{className:'problem'});
              }
              function showTasks(rows){
                const open=new Set(Array.from(tasks.querySelectorAll('details[open]'),el=>el.dataset.task));
                tasks.replaceChildren();
                for(const row of rows){
                  const tr=add(tasks,'tr');
                  add(tr,'th',row.id,{scope:'row'});
                  for(const value of [row.assignee,row.state,row.timing])add(tr,'td',value);
                  const cell=add(tr,'td',row.evidence);
                  if(!row.details?.length)continue;
                  const details=add(cell,'details','',{open:open.has(row.id)});
                  details.dataset.task=row.id;
                  add(details,'summary','动作与交付详情');
                  for(const {text,url} of row.details){
                    const line=add(details,'p');
                    if(safeHref(url)||typeof url==='string' && /^file:\/\/\/[A-Za-z]:\//i.test(url))add(line,'a',text,{href:url});
                    else line.textContent=text;
                  }
                }
              }
              function checkStaleBanner(){
                text('stale',!current.finished && Date.now()-current.updatedAtMs>45000
                  ?'超过 45 秒未收到服务更新。这里显示最后确认的状态，当前进度待核实。':'');
              }
              window.__hbProgress=next=>{
                if(!next || next.draftId!==current.draftId)return;
                for(const key of ['generation','eventRevision','catalogRevision']){
                  if(next[key]<current[key])return;
                  if(next[key]!==current[key])break;
                }
                const unchanged=next.fingerprint===current.fingerprint && next.generation===current.generation;
                current=next;
                text('updated-time',next.updatedAtText);
                checkStaleBanner();
                if(unchanged)return;
                Object.assign(app.dataset,{hbGeneration:next.generation,hbEventRev:next.eventRevision,
                  hbCatalogRev:next.catalogRevision,hbFingerprint:next.fingerprint||'',hbStage:next.stage||'',hbState:next.state||''});
                stage.className='state '+(next.stage||'');
                text('headline',next.headline);
                const problem=byId('problem');
                if(!next.problem)problem?.remove();
                else if(problem)problem.textContent=next.problem;
                else byId('next-text').before(add(stage,'p',next.problem,{id:'problem',className:'problem'}));
                text('next-text',next.next);
                peers.replaceChildren();
                (next.peers||[]).forEach(showPeer);
                text('workspace-access',next.workspaceAccess);
                text('agy-workspace',next.antigravityWorkspace);
                showTasks(next.tasks||[]);
                const timeline=byId('timeline-list');
                timeline.replaceChildren();
                byId('timeline-section').hidden=!next.history?.length;
                for(const item of next.history||[]){
                  const li=add(timeline,'li');
                  add(li,'time',item.time);
                  add(li,'span',item.summary);
                }
                text('rev-num',next.eventRevision);
                text('refresh-note',next.finished?' · 按事件实时刷新（无脚本兜底：每 15 秒检查追加任务）':' · 按事件实时刷新（无脚本兜底：每 6 秒自动刷新）');
              };
              function poll(){
                clearTimeout(timer);
                if(pending)return;
                pending=true;
                const script=document.createElement('script');
                script.src=stateFile+'?r='+(++seq)+'&t='+Date.now();
                script.onload=script.onerror=()=>{
                  pending=false;
                  script.remove();
                  checkStaleBanner();
                  schedule();
                };
                document.head.append(script);
              }
              function schedule(){timer=setTimeout(poll,document.hidden?1500:300);}
              document.addEventListener('visibilitychange',()=>{if(!document.hidden)poll();});
              window.addEventListener('focus',poll);
              checkStaleBanner();
              schedule();
            })();
            </script></html>
            """;

        string dir=Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        AtomicWrite(StateScriptPath(path), stateScript, canonical.DraftId);
        AtomicWrite(path, html, canonical.DraftId);
    }

    private static void AtomicWrite(string destination,string content,string draftId)
    {
        string dir=Path.GetDirectoryName(destination)!;
        string temporary=Path.Combine(dir,"."+draftId+"-"+Guid.NewGuid().ToString("N")+".tmp");
        try { File.WriteAllText(temporary,content,new UTF8Encoding(false)); File.Move(temporary,destination,true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
