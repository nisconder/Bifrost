namespace HarnessBridge.Panel;

// Read only. Opening the app or selecting a row must never start or complete work.
internal sealed class PanelFeed
{
    internal sealed record Readout(List<PanelRun> Runs,PanelRun? Current,RunView? View,List<ObservedWork> Events,int Total,int Attention);
    private sealed record Entry((int,string,long,long,long) Stamp,PanelRun Row,long At,string Keys);
    private readonly Dictionary<(string,string,string),Entry> cache=[];

    internal Readout Read(ProjectPanel source,string? workspace,PanelRun? selected,string term,string filter,bool force)
    {
        var all=source.Runs(workspace);
        var words=term.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        var rows=new List<PanelRun>();
        int attention=0;
        PanelRun? pick=null;
        RunView? current=null;
        bool Focused(PanelRun r)=>r.Id==selected?.Id && r.Origin==selected.Origin;
        static DateTimeOffset Recent(PanelRun r)=>r.ObservedAt??r.Created;

        if (force) cache.Clear();
        foreach (var run in all)
        {
            var key=(source.DataRoot,run.Origin,run.Id);
            Entry? entry;
            RunView? view=null;
            try
            {
                var stamp=source.ChangeStamp(run);
                // Always refresh the selected board, open work, and reopened runs.
                if (Focused(run) || !cache.TryGetValue(key,out entry) || entry.Stamp!=stamp ||
                    entry.Row.Stage is not ("complete" or "draft") || Environment.TickCount64-entry.At>=12_000)
                {
                    view=new(source.Status(run));
                    var search=string.Join(' ',view.Work.Values.Select(t=>t.TaskId+" "+t.Owner+" "+t.TargetChat)
                        .Concat(view.Status.Proposal?.Tasks.Select(t=>t.Id+" "+t.Assignee)??[]));
                    entry=cache[key]=new(stamp,view.Describe(run),Environment.TickCount64,search);
                }
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                cache.Remove(key);
                entry=new(default,run with {Stage="error",Tone="red",Label="读取失败",Route=RunView.Host(run.CoordinatorHost),
                    Issue=e.Message,When=RunView.ShortTime(run.Created)},0,"");
            }
            var row=entry.Row;
            if (row.Attention) attention++;
            if (filter=="open" && row.Stage=="complete" || filter=="attention" && !row.Attention) continue;
            if (words.Length>0)
            {
                var text=string.Join(' ',row.Project,row.Workspace,row.Id,row.Route,row.Label,entry.Keys);
                if (!words.All(s=>text.Contains(s,StringComparison.OrdinalIgnoreCase))) continue;
            }
            rows.Add(row);
            // Keep one full snapshot. Stable order breaks timestamp ties, and a visible selection always wins.
            if (pick is null || Focused(row) || !Focused(pick) && Recent(row)>Recent(pick)) (pick,current)=(row,view);
        }
        rows=rows.OrderByDescending(Recent).ToList();
        if (pick is null || pick.Issue is not null) return new(rows,pick,null,[],all.Count,attention);
        current??=new(source.Status(pick));
        return new(rows,pick,current,source.Timeline(current.Status),all.Count,attention);
    }
}
