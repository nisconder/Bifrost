namespace HarnessBridge;

public sealed record InferenceSettings(string? Model,string? Effort)
{
    public static readonly InferenceSettings Inherit = new(null,null);

    internal static string? NormalizeModel(string value)
    {
        string model=value.Trim();
        if (model=="inherit") return null;
        RejectInputIf(model.Length is 0 or >200 || model.Any(char.IsControl), "模型标识需为 1 至 200 个可显示字符。");
        return model;
    }
}

// The two databases keep their original table and key names. Only a panel choice persists.
internal sealed class InferenceTable(string table,string key)
{
    internal InferenceSettings Load(SqliteTransaction tx,string folder) => !SqliteStore.HasSchema(tx,table)
        ? InferenceSettings.Inherit : SqliteStore.Select(tx,$"SELECT model,effort FROM {table} WHERE {key}=$p0",
            r=>new InferenceSettings(SqliteStore.Optional(r,0),SqliteStore.Optional(r,1)),
            DispatchCatalog.FolderKey(DispatchCatalog.Folder(folder))).SingleOrDefault(InferenceSettings.Inherit);

    internal int Save(SqliteTransaction tx,string folderKey,InferenceSettings value) => value==InferenceSettings.Inherit
        ? SqliteStore.Execute(tx,$"DELETE FROM {table} WHERE {key}=$p0",folderKey)
        : SqliteStore.Execute(tx,$"INSERT OR REPLACE INTO {table}({key},model,effort) VALUES($p0,$p1,$p2)",folderKey,value.Model,value.Effort);
}

public sealed record CodexModelChoice(string Id,string Model,string Name,string[] Efforts,bool IsDefault)
{
    public bool Matches(string? value) => value==Id || value==Model;
}

public sealed record PanelRun(string Origin,string Id,string Project,string? Workspace,int Revision,DateTimeOffset Created)
{
    public string CoordinatorHost { get; init; }=Origin;
    internal bool Published { get; init; }
    internal string CatalogState { get; init; }="";
    public string Stage { get; init; }="";
    public string Route { get; init; }="";
    public string Label { get; init; }="";
    public string Tone { get; init; }="";
    public string When { get; init; }="";
    public DateTimeOffset? ObservedAt { get; init; }
    public string Progress { get; init; }="";
    public string? Issue { get; init; }
    public bool Attention => Stage is "blocked" or "error" or "question" or "offline" or "overdue" or "desktop_turn_required";
    public string Caption => $"{(CoordinatorHost=="pi"?"Pi Agent":Origin=="codex"?"Codex":"Antigravity")} 发起  ·  {Created.ToLocalTime():MM-dd HH:mm}";
}

public sealed class ProjectPanel(string dataRoot)
{
    public string DataRoot { get; } = Path.GetFullPath(dataRoot);
    public static string DefaultRoot => ProjectCoordinator.DefaultRoot;

    public List<string> Workspaces() => DispatchCatalog.Readers(DataRoot).SelectMany(db => db.PanelFolders())
        .Where(Path.IsPathFullyQualified).Select(folder=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)))
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public List<PanelRun> Runs(string? workspace=null) => DispatchCatalog.Readers(DataRoot)
        .SelectMany(db => db.PanelRuns(workspace)).OrderByDescending(run => run.Created)
        .ThenBy(run => run.Id,StringComparer.Ordinal).ToList();

    public PlanProgress Status(PanelRun run) => new DispatchCatalog(DataRoot,true,run.Origin).Status(run.Id,true);

    // The index cannot prove that a finished project has no new assignments. Include WAL changes in the cache key.
    public (int Revision,string State,long Main,long Wal,long Size) ChangeStamp(PanelRun run)
    {
        var project=run.Published ? run.Project : "HB-"+run.Id;
        var path=Path.Combine(ProjectCoordinator.BoardPath(DataRoot,project),"project.sqlite");
        var file=new FileInfo(path);
        var wal=new FileInfo(path+"-wal");
        return (run.Revision,run.CatalogState,file.LastWriteTimeUtc.Ticks,wal.LastWriteTimeUtc.Ticks,wal.Exists?wal.Length:0);
    }

    public string BoardDirectory(PlanProgress progress)=>
        ProjectCoordinator.BoardPath(DataRoot,progress.RunProject);

    // Keep tool arguments, private messages and task source out of the panel's activity stream.
    public List<ObservedWork> Timeline(PlanProgress progress)
    {
        if (progress.Tasks is not {Count:>0} || progress.Coordinator is not {} lead) return [];
        return new ProjectStore(BoardDirectory(progress),true).PanelEvents(lead);
    }

    public string Details(PanelRun run)
    {
        var catalog=new DispatchCatalog(DataRoot,origin:run.Origin);
        var progress=catalog.Status(run.Id);
        catalog.SavePage(progress);
        return progress.Display!.Page;
    }

    public InferenceSettings Settings(string workspace) =>
        DispatchCatalog.Readers(DataRoot,"antigravity").SingleOrDefault()?.WorkspaceSettings(workspace) ?? InferenceSettings.Inherit;

    public InferenceSettings PiSettings(string workspace) => PiSessions.Settings(DataRoot,workspace);
    public List<CodexModelChoice> PiModels(string workspace) => PiSessions.Models(DataRoot,workspace)
        .Select(m=>new CodexModelChoice(m.Id,m.Id,m.Id,m.Efforts,false)).ToList();
    public void SavePi(string workspace,InferenceSettings settings)
    {
        RejectInputIf(settings!=InferenceSettings.Inherit && !PiModels(workspace).Any(m=>
            (settings.Model is null || m.Model==settings.Model) && (settings.Effort is null || m.Efforts.Contains(settings.Effort))),
            "请从本工程最近一次 Pi 会话提供的模型和推理档位中选择。");
        new PiSessions(DataRoot).SaveSettings(workspace,settings);
    }

    public void Save(string workspace,InferenceSettings settings,PanelRun? pending=null)
    {
        RejectInputIf(pending is not null && (pending.Origin!="antigravity" || !CodexAppServer.SameFolder(pending.Workspace,workspace)),
            "此草案不属于所选 Codex 工作工程。");
        var clean=new InferenceSettings(settings.Model is null?null:InferenceSettings.NormalizeModel(settings.Model),
            settings.Effort is null?null:DispatchCatalog.NormalizeEffort(settings.Effort));
        new DispatchCatalog(DataRoot,origin:"antigravity").SaveSettings(workspace,clean,pending);
        DispatchSignal.Notify(DataRoot,DispatchChannel.Progress);
    }

    public static async Task<List<CodexModelChoice>> ModelsAsync(string workspace,CancellationToken ct)
    {
        using var client=await CodexAppServer.OpenAsync(ct,workspace);
        return await client.ModelsAsync(null,false,ct);
    }
}

internal sealed partial class DispatchCatalog
{
    internal List<string> PanelFolders()=>ReadRows(
        "SELECT DISTINCT json_extract(spec,'$.Workspace') AS folder FROM drafts WHERE folder IS NOT NULL AND folder!=''",r=>r.GetString(0));

    internal List<PanelRun> PanelRuns(string? workspace) => Read(tx=>
    {
        const string columns="SELECT id,json_extract(spec,'$.Project'),json_extract(spec,'$.Workspace'),revision,created,json_extract(spec,'$.CoordinatorHost'),state,COALESCE(json_extract(spec,'$.PublishedBoard'),0) FROM drafts ";
        bool indexed=workspace is not null && HasColumn(tx,"drafts","workspace");
        string filter=workspace is null ? "" : indexed?"WHERE workspace=$p0 ":"WHERE json_extract(spec,'$.Workspace')=$p0 COLLATE NOCASE ";
        string sql=columns+filter+"ORDER BY created DESC,rowid DESC"+(workspace is null?" LIMIT 100":"");
        return Select(tx,sql,r=>new PanelRun(Origin,r.GetString(0),r.GetString(1),Optional(r,2),
            r.GetInt32(3),Timestamp(r,4)) { CoordinatorHost=Optional(r,5)??Origin,
                CatalogState=r.GetString(6), Published=r.GetBoolean(7) },
            workspace is null?[]:[indexed?FolderKey(Folder(workspace)):Folder(workspace)]);
    });

    private static readonly InferenceTable CodexPreferences=new("workspace_inference","workspace");
    internal InferenceSettings WorkspaceSettings(string folder) => Read(tx=>CodexPreferences.Load(tx,folder));

    internal void SaveSettings(string workspace,InferenceSettings settings,PanelRun? pending) => Write(tx=>
    {
        string folder=Folder(workspace);
        if (pending is not null)
        {
            var draft=ReadDraft(tx,pending.Id);
            RejectStateIf(draft.State!="draft" || draft.Revision!=pending.Revision || !CodexAppServer.SameFolder(draft.Content.Workspace,folder)
                || !draft.Content.Targets.Any(t=>t.Host=="codex"), "草案已变化。请重新选择本次运行，核对最新版本再保存。");
            if (draft.Content.Model!=settings.Model || draft.Content.ReasoningEffort!=settings.Effort)
                Execute(tx,"UPDATE drafts SET spec=$p1,revision=revision+1 WHERE id=$p0",draft.DraftId,
                    JsonSerializer.Serialize(draft.Content with { Model=settings.Model,ReasoningEffort=settings.Effort }));
        }
        return CodexPreferences.Save(tx,FolderKey(folder),settings);
    });
}

internal sealed partial class ProjectStore
{
    internal List<ObservedWork> PanelEvents(string lead) => Read(tx=>
    {
        if (!HasSchema(tx,"event_clock")) return [];
        return Select(tx,"""
            WITH activity AS (
              SELECT e.task,e.actor,e.kind,e.seq,c.at,
                CASE WHEN e.kind IN ('native_action','question','answer','block_update') THEN substr(e.body,1,220) ELSE '' END AS detail,
                ROW_NUMBER() OVER (PARTITION BY e.task,e.kind='native_action' ORDER BY e.seq DESC) AS n
              FROM events e JOIN event_clock c ON c.seq=e.seq WHERE e.task IS NOT NULL
                AND (e.kind IN ('claimed','assigned','completed','previous_delivery','waiting') OR
                    (e.kind IN ('native_action','question','answer','block_update') AND
                      (e.recipient=$p0 OR e.actor=$p0 OR e.recipient IS NULL)))
            )
            SELECT task,actor,kind,seq,at,detail FROM activity WHERE n<=16 ORDER BY seq DESC
            """,ReadAction,lead);
    });
}
