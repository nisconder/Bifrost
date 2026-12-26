using Microsoft.Data.Sqlite;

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
    private const string ProjectMatch = """
        ((COALESCE(json_extract(spec,'$.PublishedBoard'),0)=0 AND ('HB-' || id)=$p0)
          OR (json_extract(spec,'$.PublishedBoard')=1 AND json_extract(spec,'$.Project')=$p0))
        """;

    internal PlanProgress? ProgressForProject(string project,string coordinator) =>
        InTransaction(tx => (string?)Scalar(tx, $"""
            SELECT id FROM drafts WHERE json_extract(spec,'$.Coordinator')=$p1 AND {ProjectMatch}
            ORDER BY created DESC LIMIT 1
            """,project,coordinator),true) is {} id ? Status(id,readOnly:true) : null;

    // Called after the assignment transaction commits. Name matching also covers adopted project boards.
    internal static void AssignmentCommitted(string dataRoot,string? project)
    {
        if (project is null) return;
        foreach (var reader in Readers(dataRoot))
        {
            var id = reader.InTransaction(tx => (string?)Scalar(tx,
                $"SELECT id FROM drafts WHERE state IN ('complete','running') AND {ProjectMatch} LIMIT 1",project),true);
            if (id is null) continue;
            var catalog=new DispatchCatalog(dataRoot,origin:reader.Origin);
            var draft=catalog.ReadDraft(id);
            catalog.ReopenPending(draft,catalog.Board(draft,true));
            if (draft.Content.PiCoordinatorSession is not null || draft.Content.Targets.Any(t=>t.Host=="pi"))
                catalog.PiChanged(id);
        }
    }

    private void ReopenPending(PlanProposal draft,ProjectStore board)
    {
        bool needsCheck=draft.State=="complete" || InTransaction(tx=>
            Scalar(tx,"SELECT 1 FROM wakes WHERE draft=$p0 AND state='complete' LIMIT 1",draft.DraftId) is not null,true);
        if (!needsCheck || board.Finished()) return;
        InTransaction(tx=>
        {
            // Read the board while serializing catalog transitions. Assignment never holds its board write lock here.
            var owners=board.UnfinishedOwners();
            if (owners.Count==0) return false;
            int reopened=Execute(tx,"UPDATE drafts SET state='running' WHERE id=$p0 AND state='complete'",draft.DraftId);
            if (reopened!=0)
            {
                Execute(tx,"INSERT INTO progress_pages(draft,final) VALUES($p0,0) ON CONFLICT(draft) DO UPDATE SET final=0",draft.DraftId);
                Execute(tx,"DELETE FROM final_return_due WHERE draft=$p0",draft.DraftId);
                // Older builds kept unsatisfied notification rows after completing the previous round.
                CloseContinuations(tx,draft.DraftId);
            }
            foreach (var owner in owners)
            {
                // Reuse the original ticket, chat, permissions and continuation history. A live reader can claim normally.
                Execute(tx,"""
                    UPDATE wakes SET state=CASE WHEN chat LIKE 'mcp:%' THEN 'awaiting_join' WHEN attempts>0 THEN 'started' ELSE 'queued' END,
                        touched=$p2,detail=NULL WHERE draft=$p0 AND agent=$p1 AND state='complete'
                    AND (chat LIKE 'mcp:pi:%' OR NOT EXISTS(SELECT 1 FROM wakes other JOIN drafts d ON d.id=other.draft
                        WHERE other.draft!=wakes.draft AND other.chat=wakes.chat AND d.state='running'
                        AND other.state IN ('sending','sent','started','uncertain')))
                    """,draft.DraftId,owner,Now);
            }
            return true;
        });
    }

    // Older adapters and a process exiting between the board and catalog commits cannot send the eager notification.
    // Walk a bounded batch using read-only board connections, then wait before sweeping historical runs again.
    private void AuditClosed()
    {
        if (Now<nextClosedAudit) return;
        const int batchSize=16;
        var batch=InTransaction(tx=>Select(tx,"SELECT rowid,id FROM drafts WHERE state='complete' AND rowid>$p0 ORDER BY rowid LIMIT $p1",
            r=>(Row:r.GetInt64(0),Id:r.GetString(1)),closedCursor,batchSize),true);
        foreach (var entry in batch)
        {
            var draft=ReadDraft(entry.Id);
            if (draft.State!="complete") continue;
            try { ReopenPending(draft,Board(draft,true)); }
            catch (SqliteException e) when (e.SqliteErrorCode is 5 or 6 or 14)
            { Console.Error.WriteLine($"暂时无法复查历史工程 {entry.Id}，SQLite {e.SqliteErrorCode}。"); }
        }
        closedCursor=batch.Count==batchSize?batch[^1].Row:0;
        nextClosedAudit=Now+(closedCursor==0?30_000:1000);
    }
}
