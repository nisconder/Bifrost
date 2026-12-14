namespace HarnessBridge.Panel;

// Read only. Opening the app or selecting a row must never start or complete work.
internal sealed class PanelFeed
{
    internal sealed record Readout(List<PanelRun> Runs,PanelRun? Current,PlanProgress? Status,List<ObservedWork> Events,int Total,int Attention);
    private sealed record Entry((int,string,long,long,long) Stamp,PanelRun Row,long At,string Keys);
    private readonly Dictionary<(string,string,string),Entry> cache=[];

    internal static bool Matches(PanelRun row,string term,string filter,string keys="")
    {
        if (filter=="open" && row.Stage=="complete" || filter=="attention" && !row.Attention) return false;
        if(term.Length==0)return true;
        var haystack=string.Join(' ',row.Project,row.Workspace,row.Id,row.Route,row.Label,keys);
        return term.Split(' ',StringSplitOptions.RemoveEmptyEntries).All(s=>haystack.Contains(s,StringComparison.OrdinalIgnoreCase));
    }

    internal Readout Read(ProjectPanel source,string? workspace,PanelRun? selected,string term,string filter,bool force)
    {
        var all=source.Runs(workspace);
        int attention=0;
        var rows=new List<PanelRun>();
        var snapshots=new Dictionary<(string,string),PlanProgress>();
        if (force) cache.Clear();
        foreach(var run in all)
        {
            var key=(source.DataRoot,run.Origin,run.Id);
            var focus=run.Id==selected?.Id && run.Origin==selected.Origin;
            PanelRun row;
            string keys="";
            try
            {
                var stamp=source.ChangeStamp(run);
                // Taking a fresh snapshot is essential for the selected board, open work, and reopened runs.
                if (!focus && cache.TryGetValue(key,out var previous) && stamp==previous.Stamp &&
                    previous.Row.Stage is "complete" or "draft" && Environment.TickCount64-previous.At<12_000)
                {
                    row=previous.Row;
                    keys=previous.Keys;
                }
                else
                {
                    var status=source.Status(run);
                    row=RunView.Describe(run,status);
                    keys=string.Join(' ',status.Chat.Work.Select(t=>t.TaskId+" "+t.Owner+" "+t.TargetChat)
                        .Concat(status.Proposal?.Tasks.Select(t=>t.Id+" "+t.Assignee)??[]));
                    cache[key]=new(stamp,row,Environment.TickCount64,keys);
                    snapshots[(row.Origin,row.Id)]=status;
                }
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                cache.Remove(key);
                row=run with {Stage="error",Tone="red",Label="读取失败",Route=RunView.Host(run.CoordinatorHost),Issue=e.Message,When=RunView.ShortTime(run.Created)};
            }
            if(row.Attention)attention++;
            if(Matches(row,term,filter,keys))rows.Add(row);
        }
        rows=rows.OrderByDescending(r=>r.ObservedAt??r.Created).ToList();
        var pick=rows.FirstOrDefault(r=>r.Id==selected?.Id && r.Origin==selected.Origin)??rows.FirstOrDefault();
        if(pick is null || pick.Issue is not null) return new(rows,pick,null,[],all.Count,attention);
        var current=snapshots.GetValueOrDefault((pick.Origin,pick.Id))??source.Status(pick);
        var timeline=source.Timeline(current);
        return new(rows,pick,current,timeline,all.Count,attention);
    }
}
