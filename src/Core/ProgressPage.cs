using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HarnessBridge;

internal static class ProgressPage
{
    private sealed record DetailLine(string Text,string? Url=null);
    private sealed record TaskRowView(string Id,string Assignee,string State,string Timing,string Evidence,List<DetailLine> Details);
    private sealed record PeerView(string Who,string StateLabel,int Attempts,string? ProjectUrl,string? ChatUrl,
        bool IsCodex,string PlannedEffort,string ReportedEffort,string? DesktopIssue,string? AntigravityChat,string PlannedModel,string ReportedModel);
    private sealed record HistoryRowView(string Time,string Summary);
    private sealed record CanonicalState(string DraftId,string? Project,string? Workspace,string State,bool Finished,
        long EventRevision,long CatalogRevision,string Stage,string Headline,string? Problem,string Next,
        string? WorkspaceAccess,string? AntigravityWorkspace,List<PeerView> Peers,List<TaskRowView> Tasks,List<HistoryRowView> History);
    private sealed record LiveSnapshot(string DraftId,string? Project,string? Workspace,string State,bool Finished,
        long Generation,long EventRevision,long CatalogRevision,string Fingerprint,long UpdatedAtMs,string UpdatedAtText,
        string Stage,string Headline,string? Problem,string Next,string? WorkspaceAccess,string? AntigravityWorkspace,
        List<PeerView> Peers,List<TaskRowView> Tasks,List<HistoryRowView> History);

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

    internal static string Fingerprint(PlanProgress p,bool finished,long eventRevision,long catalogRevision)
    {
        var canonical=BuildCanonical(p,finished,eventRevision,catalogRevision);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(canonical,JsonOptions);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal static void Write(PlanProgress p)
    {
        bool finished=DispatchCatalog.IsEffectivelyComplete(p);
        long eventRev=p.Display?.EventRevision??0;
        long catalogRev=p.Display?.CatalogRevision??0;
        Write(p,1,eventRev,catalogRev,Fingerprint(p,finished,eventRev,catalogRev),finished);
    }

    internal static void Write(PlanProgress p,long generation,long eventRevision,long catalogRevision,string fingerprint,bool finished)
    {
        var d=p.Display!;
        var now=DateTimeOffset.Now;
        var canonical=BuildCanonical(p,finished,eventRevision,catalogRevision);
        var snapshot=new LiveSnapshot(canonical.DraftId,canonical.Project,canonical.Workspace,canonical.State,canonical.Finished,
            generation,eventRevision,catalogRevision,fingerprint,now.ToUnixTimeMilliseconds(),Time(now),
            canonical.Stage,canonical.Headline,canonical.Problem,canonical.Next,canonical.WorkspaceAccess,canonical.AntigravityWorkspace,
            canonical.Peers,canonical.Tasks,canonical.History);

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
        string refreshNote=finished?" · 按事件实时刷新（无脚本兜底：每 15 秒检查追加任务）":" · 按事件实时刷新（无脚本兜底：每 6 秒自动刷新）";
        int noscriptRefresh=finished?15:6;
        string stateFileName=Path.GetFileName(StateScriptPath(d.Page));
        string stateJson=JsonSerializer.Serialize(snapshot,JsonOptions).Replace("<","\\u003c",StringComparison.Ordinal);
        string stateScript="window.__hbProgress&&window.__hbProgress("+stateJson+");\n";
        string stateFileJson=JsonSerializer.Serialize(stateFileName,JsonOptions);

        string html=$$"""
            <!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><noscript><meta http-equiv='refresh' content='{{noscriptRefresh}}'></noscript>
            <title>{{H(p.Project)}} · 派工进度</title>
            <style>
            :root{color-scheme:light;--ink:#152d3d;--sub:#4a6070;--line:#cedbe0;--sea:#006f66;--issue:#973c20}*{box-sizing:border-box}
            body{margin:0;background:#eef4f6;color:var(--ink);font:16px/1.55 "Inter","Microsoft YaHei UI",sans-serif}main{max-width:920px;margin:28px auto;padding:clamp(18px,4vw,46px);background:white;border-top:6px solid var(--sea)}
            h1,h2,p{margin:0}h1{font-size:clamp(27px,5vw,44px);line-height:1.15;overflow-wrap:anywhere}h2{font-size:19px;margin-bottom:12px}.path,time,th{font-family:"IBM Plex Mono",Consolas,"Microsoft YaHei UI",monospace}
            .path{color:var(--sub);word-break:break-all;margin-top:8px;font-size:13px}.state{margin:28px 0 16px;padding:16px 20px;background:#e5f4f0;border-left:5px solid var(--sea)}.state h2{font-size:clamp(19px,3vw,28px);margin:0 0 5px}
            .problem{font-weight:600;color:var(--issue);overflow-wrap:anywhere}.blocked,.offline,.overdue,.question{border-color:var(--issue);background:#fcf0e9}
            section{margin:24px 0}.scroll{overflow-x:auto}table{width:100%;border-collapse:collapse;text-align:left}th,td{border-bottom:1px solid var(--line);padding:9px;vertical-align:top}
            thead{background:#f2f6f7}th{font-weight:600}time,footer{color:var(--sub);font-size:13px}ol{padding:0;list-style:none}li{display:grid;grid-template-columns:210px 1fr;gap:12px;padding:7px 0;border-top:1px solid var(--line)}a{color:#005d75}a:focus-visible{outline:3px solid var(--sea)}
            #stale{color:var(--issue);font-weight:700}footer{border-top:1px solid var(--line);padding-top:13px}@media(max-width:620px){main{margin:0}li{grid-template-columns:1fr;gap:2px}th,td{padding:7px 5px} }
            </style><main id="app" data-hb-generation="{{generation}}" data-hb-event-rev="{{eventRevision}}" data-hb-catalog-rev="{{catalogRevision}}" data-hb-fingerprint="{{H(fingerprint)}}" data-hb-stage="{{H(canonical.Stage)}}" data-hb-state="{{H(canonical.State)}}"><h1>{{H(p.Project)}}</h1><p class="path">{{H(p.Workspace)}}</p>
            <div id="stage-box" class="state {{H(canonical.Stage)}}"><h2 id="headline">{{H(canonical.Headline)}}</h2>{{problem}}<p id="next-text">{{H(canonical.Next)}}</p></div>
            <p id="stale" role="status"></p><div id="peers">{{peers}}</div><p id="workspace-access">{{H(canonical.WorkspaceAccess)}}</p>
            <p id="agy-workspace">{{H(canonical.AntigravityWorkspace)}}</p>
            <section><h2>任务与交付</h2><div class="scroll"><table><thead><tr><th>任务</th><th>负责人</th><th>最近确认的状态</th><th>解锁 → 首次领取</th><th>交付回执</th></tr></thead><tbody id="tasks-body">{{rows}}</tbody></table></div></section>
            <section id="timeline-section"{{(events.Length==0?" hidden":"")}}><h2>最近的投递记录</h2><ol id="timeline-list">{{events}}</ol></section><footer>最近更新 <time id="updated-time">{{H(Time(now))}}</time> · 修订 #<span id="rev-num">{{eventRevision}}</span><span id="refresh-note">{{refreshNote}}</span></footer></main>
            <script>
            (function(){
              var stateFile={{stateFileJson}};
              var current={{stateJson}};
              var seq=0,pending=null;
              var app=document.getElementById('app');
              var stageBox=document.getElementById('stage-box');
              var headline=document.getElementById('headline');
              var nextText=document.getElementById('next-text');
              var staleEl=document.getElementById('stale');
              var peersEl=document.getElementById('peers');
              var accessEl=document.getElementById('workspace-access');
              var agyEl=document.getElementById('agy-workspace');
              var tasksBody=document.getElementById('tasks-body');
              var timelineSec=document.getElementById('timeline-section');
              var timelineList=document.getElementById('timeline-list');
              var updatedEl=document.getElementById('updated-time');
              var revEl=document.getElementById('rev-num');
              var noteEl=document.getElementById('refresh-note');
              function safeHref(u){return typeof u==='string'&&(u.indexOf('codex://')===0||u.indexOf('https://')===0||u.indexOf('http://')===0);}
              function isStale(next){
                if(!next||next.draftId!==current.draftId)return true;
                if(next.generation<current.generation)return true;
                if(next.generation===current.generation){
                  if(next.eventRevision<current.eventRevision)return true;
                  if(next.eventRevision===current.eventRevision&&next.catalogRevision<current.catalogRevision)return true;
                }
                return false;
              }
              function checkStaleBanner(){
                if(!current.finished&&Date.now()-current.updatedAtMs>45000){
                  staleEl.textContent='超过 45 秒未收到服务更新。这里显示最后确认的状态，当前进度待核实。';
                }else{staleEl.textContent='';}
              }
              function render(next){
                if(isStale(next))return;
                var unchanged=next.fingerprint===current.fingerprint&&next.generation===current.generation;
                current=next;
                updatedEl.textContent=next.updatedAtText||'';
                checkStaleBanner();
                if(unchanged)return;
                app.setAttribute('data-hb-generation',String(next.generation));
                app.setAttribute('data-hb-event-rev',String(next.eventRevision));
                app.setAttribute('data-hb-catalog-rev',String(next.catalogRevision));
                app.setAttribute('data-hb-fingerprint',next.fingerprint||'');
                app.setAttribute('data-hb-stage',next.stage||'');
                app.setAttribute('data-hb-state',next.state||'');
                stageBox.className='state '+(next.stage||'');
                headline.textContent=next.headline||'';
                var prob=document.getElementById('problem');
                if(next.problem){
                  if(!prob){prob=document.createElement('p');prob.id='problem';prob.className='problem';stageBox.insertBefore(prob,nextText);}
                  prob.textContent=next.problem;
                }else if(prob){prob.remove();}
                nextText.textContent=next.next||'';
                peersEl.textContent='';
                (next.peers||[]).forEach(function(peer){
                  var p=document.createElement('p');
                  var b=document.createElement('b');b.textContent=peer.who;p.appendChild(b);
                  p.appendChild(document.createTextNode(' · '+peer.stateLabel+' · 投递尝试 '+peer.attempts+' 次'));
                  if(safeHref(peer.projectUrl)){p.appendChild(document.createTextNode(' · '));var a1=document.createElement('a');a1.href=peer.projectUrl;a1.textContent='打开 Codex 工程';p.appendChild(a1);}
                  if(safeHref(peer.chatUrl)){p.appendChild(document.createTextNode(' · '));var a2=document.createElement('a');a2.href=peer.chatUrl;a2.textContent='查看原 Codex 聊天';p.appendChild(a2);}
                  peersEl.appendChild(p);
                  if(peer.antigravityChat){var chat=document.createElement('p');chat.className='path';chat.textContent=peer.antigravityChat;peersEl.appendChild(chat);}
                  if(peer.isCodex){var pm=document.createElement('p');pm.textContent='Codex 模型 · 计划 '+peer.plannedModel+' · 宿主回执 '+peer.reportedModel;peersEl.appendChild(pm);var pe=document.createElement('p');pe.textContent='Codex 思考深度 · 计划 '+peer.plannedEffort+' · 宿主回执 '+peer.reportedEffort;peersEl.appendChild(pe);}
                  if(peer.desktopIssue){var pi=document.createElement('p');pi.className='problem';pi.textContent=peer.desktopIssue;peersEl.appendChild(pi);}
                });
                accessEl.textContent=next.workspaceAccess||'';
                agyEl.textContent=next.antigravityWorkspace||'';
                var expanded=new Set(Array.from(tasksBody.querySelectorAll('details[open]')).map(function(el){return el.dataset.task;}));
                tasksBody.textContent='';
                (next.tasks||[]).forEach(function(row){
                  var tr=document.createElement('tr');
                  var th=document.createElement('th');th.setAttribute('scope','row');th.textContent=row.id;tr.appendChild(th);
                  [row.assignee,row.state,row.timing,row.evidence].forEach(function(v){var td=document.createElement('td');td.textContent=v||'';tr.appendChild(td);});
                  if(row.details && row.details.length){
                    var detail=document.createElement('details');detail.dataset.task=row.id;detail.open=expanded.has(row.id);
                    var label=document.createElement('summary');label.textContent='动作与交付详情';detail.appendChild(label);
                    row.details.forEach(function(line){
                      var entry=document.createElement('p');
                      if(safeHref(line.url)||typeof line.url==='string' && /^file:\/\/\/[A-Za-z]:\//i.test(line.url)){
                        var link=document.createElement('a');link.href=line.url;link.textContent=line.text;entry.appendChild(link);
                      }else{entry.textContent=line.text;}
                      detail.appendChild(entry);
                    });
                    tr.lastElementChild.appendChild(detail);
                  }
                  tasksBody.appendChild(tr);
                });
                timelineList.textContent='';
                var hist=next.history||[];
                timelineSec.hidden=hist.length===0;
                hist.forEach(function(item){
                  var li=document.createElement('li');
                  var tm=document.createElement('time');tm.textContent=item.time;li.appendChild(tm);
                  var sp=document.createElement('span');sp.textContent=item.summary;li.appendChild(sp);
                  timelineList.appendChild(li);
                });
                revEl.textContent=String(next.eventRevision);
                noteEl.textContent=next.finished?' · 按事件实时刷新（无脚本兜底：每 15 秒检查追加任务）':' · 按事件实时刷新（无脚本兜底：每 6 秒自动刷新）';
              }
              window.__hbProgress=render;
              function poll(){
                if(pending)return;
                var s=document.createElement('script');
                s.async=true;
                s.src=stateFile+'?r='+(++seq)+'&t='+Date.now();
                pending=s;
                var done=function(){if(pending===s)pending=null;s.remove();schedule();};
                s.onload=done;s.onerror=function(){checkStaleBanner();done();};
                document.head.appendChild(s);
              }
              var timer=null;
              function schedule(){
                if(timer)clearTimeout(timer);
                timer=setTimeout(poll,document.hidden?1500:300);
              }
              document.addEventListener('visibilitychange',function(){if(!document.hidden){if(timer)clearTimeout(timer);poll();} });
              window.addEventListener('focus',function(){if(timer)clearTimeout(timer);poll();});
              checkStaleBanner();
              schedule();
            })();
            </script></html>
            """;

        string dir=Path.GetDirectoryName(d.Page)!;
        Directory.CreateDirectory(dir);
        AtomicWrite(StateScriptPath(d.Page), stateScript, p.DraftId);
        AtomicWrite(d.Page, html, p.DraftId);
    }

    private static void AtomicWrite(string destination,string content,string draftId)
    {
        string dir=Path.GetDirectoryName(destination)!;
        string temporary=Path.Combine(dir,"."+draftId+"-"+Guid.NewGuid().ToString("N")+".tmp");
        try { File.WriteAllText(temporary,content,new UTF8Encoding(false)); File.Move(temporary,destination,true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
