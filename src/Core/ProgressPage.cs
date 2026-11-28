using System.Net;
using System.Text;

namespace HarnessBridge;

internal static class ProgressPage
{
    private static string H(string? value)=>WebUtility.HtmlEncode(value??"");
    private static string Label(string state)=>state switch
    {
        "queued"=>"排队中","sending"=>"正在投递","sent"=>"已投递","started"=>"已接单","uncertain"=>"回执待确认",
        "complete" or "done"=>"已交付","running"=>"已领取","blocked"=>"被阻塞","awaiting_join"=>"等待加入",_=>state
    };
    private static string Time(DateTimeOffset t)=>t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");

    internal static void Write(PlanProgress p)
    {
        var d=p.Display!;
        var now=DateTimeOffset.Now;
        var rows=new StringBuilder();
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
            rows.Append($"<tr><th scope='row'>{H(t.Id)}</th><td>{H(t.Assignee)}</td><td>{H(state)}</td><td>{H(Stamp(task.Timing?.Ready))} → {H(Stamp(task.Timing?.Claimed))}</td><td>{H(evidence)}</td></tr>");
        }
        var peers=new StringBuilder();
        foreach (var peer in p.Deliveries)
        {
            string who=peer.Agent==peer.Host?peer.Host:peer.Agent+" · "+peer.Host;
            peers.Append($"<p><b>{H(who)}</b> · {H(Label(peer.State))} · 投递尝试 {peer.Attempts} 次");
            if (peer.Host=="codex" && p.CodexProjectUrl is {} projectUrl) peers.Append($" · <a href='{H(projectUrl)}'>打开 Codex 工程</a>");
            if (peer.CodexChatUrl is {} chatUrl) peers.Append($" · <a href='{H(chatUrl)}'>查看原 Codex 聊天</a>");
            peers.Append("</p>");
            if (peer.Host=="codex") peers.Append($"<p>Codex 思考深度 · 计划 {H(p.ReasoningEffort??"沿用原聊天")} · 宿主回执 {H(peer.ReportedEffort??"尚未取得")}</p>");
            if (peer.Desktop?.Issue is {} issue) peers.Append($"<p class='problem'>{H(issue)}</p>");
        }
        var events=new StringBuilder();
        foreach (var e in d.History)
            events.Append($"<li><time>{H(Time(e.Time))}</time><span>{H(e.Agent)} · {H(Label(e.State))}{(e.Detail is null?"":" · "+H(e.Detail))}</span></li>");
        var problem=d.Problem is null?"":$"<p class='problem'>{H(d.Problem)}</p>";
        var timeline=events.Length==0?"":"<section><h2>最近的投递记录</h2><ol>"+events+"</ol></section>";
        bool finished=p.State=="complete";
        int refreshSeconds=finished?15:6;
        string html=$$"""
            <!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta http-equiv='refresh' content='{{refreshSeconds}}'>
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
            </style><main><h1>{{H(p.Project)}}</h1><p class="path">{{H(p.Workspace)}}</p>
            <div class="state {{H(d.Stage)}}"><h2>{{H(d.Headline)}}</h2>{{problem}}<p>{{H(d.Next)}}</p></div>
            <p id="stale" role="status"></p>{{peers}}{{(d.WorkspaceAccess is null?"":"<p>"+H(d.WorkspaceAccess)+"</p>")}}
            {{(d.AntigravityWorkspace is null?"":"<p>"+H(d.AntigravityWorkspace)+"</p>")}}
            <section><h2>任务与交付</h2><div class="scroll"><table><thead><tr><th>任务</th><th>负责人</th><th>最近确认的状态</th><th>解锁 → 首次领取</th><th>交付回执</th></tr></thead><tbody>{{rows}}</tbody></table></div></section>
            {{timeline}}<footer>最近更新 <time>{{H(Time(now))}}</time>{{(finished?" · 每 15 秒检查追加任务":" · 每 6 秒自动刷新")}}</footer></main>
            <script>if ({{(finished?"false":"true")}} && Date.now()-{{now.ToUnixTimeMilliseconds()}}>45000)
            document.getElementById('stale').textContent='超过 45 秒未收到服务更新。这里显示最后确认的状态，当前进度待核实。';</script></html>
            """;
        string dir=Path.GetDirectoryName(d.Page)!;
        Directory.CreateDirectory(dir);
        string temporary=Path.Combine(dir,"."+p.DraftId+"-"+Guid.NewGuid().ToString("N")+".tmp");
        try { File.WriteAllText(temporary,html,new UTF8Encoding(false)); File.Move(temporary,d.Page,true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
