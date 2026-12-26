namespace HarnessBridge;

internal sealed partial class DispatchCatalog
{
    private long closedCursor;
    private long nextClosedAudit;

    internal Action<string> NativeReporter(PlanProposal draft,string agent)
    {
        ProjectStore? board=null;
        return summary=>
        {
            try
            {
                board??=Board(draft);
                if (board.RecordNativeAction(agent,draft.Content.Coordinator,summary))
                    DispatchSignal.Notify(root,DispatchChannel.Progress);
            }
            catch (SqliteException e) when (e.SqliteErrorCode is 5 or 6 or 14)
            { Console.Error.WriteLine("宿主动作暂未记入进度，SQLite "+e.SqliteErrorCode); }
        };
    }

    // A published board keeps its original name. Managed drafts use the generated HB- identifier.
    private const string BoardProject="CASE WHEN json_extract(d.spec,'$.PublishedBoard') THEN json_extract(d.spec,'$.Project') ELSE 'HB-'||d.id END";
    private const string AdoptedProject="json_extract(spec,'$.PublishedBoard')=1 AND json_extract(spec,'$.Project')=$p0";
    private const string ProjectMatch = $"""
        ((id=substr($p0,4) AND ('HB-'||id)=$p0 AND COALESCE(json_extract(spec,'$.PublishedBoard'),0)=0)
          OR ({AdoptedProject}))
        """;

    internal PlanProgress? ProgressForProject(string project,string coordinator) =>
        ReadText($"""
            SELECT id FROM drafts WHERE json_extract(spec,'$.Coordinator')=$p1 AND {ProjectMatch}
            ORDER BY created DESC LIMIT 1
            """,project,coordinator) is {} id ? Status(id,readOnly:true) : null;

    // Called after the assignment transaction commits. Name matching also covers adopted project boards.
    internal static void AssignmentCommitted(string dataRoot,string? project)
    {
        if (project is null) return;
        foreach (var reader in Readers(dataRoot))
        {
            var draft=reader.ReadRows($"{ExecutedDrafts} AND {ProjectMatch} LIMIT 1",Proposal,project).SingleOrDefault();
            if (draft is null) continue;
            var catalog=new DispatchCatalog(dataRoot,origin:reader.Origin);
            catalog.ReopenPending(draft,catalog.Board(draft,true));
            if (draft.Content.IncludesPi) catalog.PiChanged(draft.DraftId);
        }
    }

    private void ReopenPending(PlanProposal draft,ProjectStore board)
    {
        bool needsCheck=draft.State=="complete" || ReadExists("SELECT 1 FROM wakes WHERE draft=$p0 AND state='complete' LIMIT 1",draft.DraftId);
        if (!needsCheck || board.Finished()) return;
        Write(tx=>
        {
            // Read the board while serializing catalog transitions. Assignment never holds its board write lock here.
            var owners=board.UnfinishedOwners();
            if (owners.Count==0) return;
            int reopened=Execute(tx,"UPDATE drafts SET state='running' WHERE id=$p0 AND state='complete'",draft.DraftId);
            if (reopened!=0)
            {
                Execute(tx,"INSERT INTO progress_pages(draft,final) VALUES($p0,0) ON CONFLICT(draft) DO UPDATE SET final=0",draft.DraftId);
                Execute(tx,"DELETE FROM final_return_due WHERE draft=$p0",draft.DraftId);
                // Older builds kept unsatisfied notification rows after completing the previous round.
                CloseContinuations(tx,draft.DraftId);
            }
            // Reuse the original ticket, chat, permissions and continuation history. A live reader can claim normally.
            ExecuteRows(tx,"""
                UPDATE wakes SET state=CASE WHEN chat LIKE 'mcp:%' THEN 'awaiting_join' WHEN attempts>0 THEN 'started' ELSE 'queued' END,
                    touched=$p2,detail=NULL WHERE draft=$p0 AND agent=$p1 AND state='complete'
                AND (chat LIKE 'mcp:pi:%' OR NOT EXISTS(SELECT 1 FROM wakes other JOIN drafts d ON d.id=other.draft
                    WHERE other.draft!=wakes.draft AND other.chat=wakes.chat AND d.state='running'
                    AND other.state IN ('sending','sent','started','uncertain')))
                """,owners.Select(owner=>new object[]{draft.DraftId,owner,Now}));
        });
    }

    // Older adapters and a process exiting between the board and catalog commits cannot send the eager notification.
    // Walk a bounded batch using read-only board connections, then wait before sweeping historical runs again.
    private void AuditClosed()
    {
        if (Now<nextClosedAudit) return;
        const int batchSize=16;
        var batch=ReadRows("SELECT id,revision,state,spec,rowid FROM drafts WHERE state='complete' AND rowid>$p0 ORDER BY rowid LIMIT $p1",
            r=>(Row:r.GetInt64(4),Draft:Proposal(r)),closedCursor,batchSize);
        foreach (var (_,draft) in batch)
        {
            try { ReopenPending(draft,Board(draft,true)); }
            catch (SqliteException e) when (e.SqliteErrorCode is 5 or 6 or 14)
            { Console.Error.WriteLine($"暂时无法复查历史工程 {draft.DraftId}，SQLite {e.SqliteErrorCode}。"); }
        }
        closedCursor=batch.Count==batchSize?batch[^1].Row:0;
        nextClosedAudit=Now+(closedCursor==0?30_000:1000);
    }
}
