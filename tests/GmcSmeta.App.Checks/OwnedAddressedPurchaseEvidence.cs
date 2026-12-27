using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The existing mounted input runner drives the gestures. This additional
// evidence runs only after a strict fresh owned manifest has been admitted.
internal sealed class OwnedAddressedPurchaseEvidence
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    internal sealed record Edit(long Id,string Field,string Text);
    private readonly EstimateView page;
    private readonly string cs,nonce,trace;
    private readonly SqlSectionIdentity owner;
    private readonly Guid session;
    private SqlWriteFeedCursor floor;
    private readonly IReadOnlySet<string> kinds;
    private readonly SqlLinkedFinancialGraph.Snapshot originalGraph;
    private SqlLinkedFinancialGraph.Snapshot expectedGraph;
    private readonly Dictionary<long,(SqlWriteValue Note,SqlWriteValue Catalog)> originalText,expectedText;
    private readonly HashSet<Guid> operations=[];
    private int traceMarks;

    private object? Field(string name)=>typeof(EstimateView).GetField(name,Private)!.GetValue(page);
    private (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo)=>
        ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Field(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
    private SqlFinancialGraphOriginal Published()
    {
        var mounted=Field("_scopedEstimateFinancial")??throw new InvalidOperationException("Missing native mounted graph.");
        return (SqlFinancialGraphOriginal)mounted.GetType().GetProperty("Original")!.GetValue(mounted)!;
    }
    private static void Need(bool condition,string reason)
    {
        if(!condition)throw new InvalidOperationException("OWNED_ADDRESSED "+reason+"; no replay");
    }
    internal bool Unsafe()=>Field("_scopedUnresolved") is not null||Field("_saveError") is not null||Field("_serverConflict") is true;

    internal OwnedAddressedPurchaseEvidence(EstimateView page,string cs,string nonce,bool mixed)
    {
        this.page=page;this.cs=cs;this.nonce=nonce;
        trace=Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")??"";
        var basis=Published();owner=basis.Identity;session=(Guid)Field("_scopedSession")!;
        Need(StartupTrace.Enabled&&Directory.Exists(trace)&&session!=Guid.Empty&&!Unsafe()&&
            basis.FixtureNonce==nonce&&basis.EstimateCells&&basis.SummaryLink is null&&basis.Graph.HasOtherContract&&
            owner is {Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Schema32Fixture:true}&&
            History(true).Length==0&&History(false).Length==0,"missing exact initial owner");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
        floor=checkpoint.Cursor;kinds=checkpoint.EnabledKinds;
        var current=SqlFinancialGraphOriginal.Capture(conn,tx,owner.ContractId,nonce,estimateCells:true);
        originalGraph=expectedGraph=current.Graph;
        originalText=ReadText(conn,tx);expectedText=new(originalText);
        using(var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx))
            Need(Equals(journal.ExecuteScalar(),0L),"pristine journal required");
        Need(current.Identity==owner&&current.Graph.HasOtherContract&&originalText.Count==2501&&
            !checkpoint.HistoryLost&&!floor.IsPartial&&floor.ProtocolEpoch==owner.ProtocolEpoch&&
            (Field("_scopedCursor") as SqlWriteFeedCursor)?.IsSameCompletedCheckpoint(floor)==true&&
            SqlLinkedFinancialGraph.Same(basis.Graph,current.Graph),"initial native graph and completed checkpoint differ");
        tx.Commit();
        traceMarks=PhaseCount(mixed?"estimate_scoped_addressed_mixed_sparse":"estimate_scoped_addressed_purchase_sparse");
    }

    private Dictionary<long,(SqlWriteValue Note,SqlWriteValue Catalog)> ReadText(SqlConnection conn,SqlTransaction tx)
    {
        using var query=new SqlCommand("""
            SELECT p.id,p.note,p.catalog_item_id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            JOIN dbo.contracts c ON c.id=s.contract_id WHERE c.id=@doc OR c.stage_of=@doc ORDER BY p.id;
            """,conn,tx);
        query.Parameters.Add("@doc",SqlDbType.BigInt).Value=owner.ContractId;
        using var r=query.ExecuteReader();
        var rows=new Dictionary<long,(SqlWriteValue,SqlWriteValue)>();
        while(r.Read())
            Need(rows.TryAdd(SqlInteger.ReadInt64(r,0),(SqlWriteValue.From(r.IsDBNull(1)?null:r.GetValue(1)),
                SqlWriteValue.From(r.IsDBNull(2)?null:r.GetValue(2)))),"duplicate family row");
        Need(!r.NextResult(),"unexpected family result");
        return rows;
    }
    private int PhaseCount(string phase)=>Directory.EnumerateFiles(trace,$"startup-{Environment.ProcessId}-*.csv")
        .Sum(f=>File.ReadLines(f).Count(line=>line.Split(',') is {Length:>=4} parts&&parts[2]==phase));

    internal void Forward(IReadOnlyList<Edit> edits,bool mixed)
    {
        Need(edits.Count==30&&edits.Select(e=>e.Id).Distinct().Count()==30&&
            edits.Count(e=>e.Field=="purchase_price")== (mixed?15:30)&&
            edits.Count(e=>e.Field=="note")== (mixed?15:0)&&
            History(false).Length==0&&History(true).Length==30,"expected thirty distinct accepted inputs");
        Verify(History(true),edits,false);
        Need(PhaseCount(mixed?"estimate_scoped_addressed_mixed_sparse":"estimate_scoped_addressed_purchase_sparse")>traceMarks,
            "actual addressed sparse publication absent");
        traceMarks=PhaseCount("estimate_scoped_addressed_purchase_history_sparse");
        Console.WriteLine($"OWNED_ADDRESSED_FORWARD exact_native=true receipts=30 ct=30 mode={(mixed?"mixed":"clear")} sparse_ack=true");
    }

    internal void HistoryStep(Edit edit,bool undo)
    {
        Need(edit is {Field:"purchase_price",Text:""}&&History(!undo).Length>0&&
            History(true).Length==(undo?29:30)&&History(false).Length==(undo?1:0),"unexpected own history of cleared cell");
        Verify([History(!undo)[^1]],[edit],undo);
        var current=PhaseCount("estimate_scoped_addressed_purchase_history_sparse");
        Need(current>traceMarks,"actual addressed history sparse ACK absent");
        traceMarks=current;
        Console.WriteLine($"OWNED_ADDRESSED_HISTORY {(undo?"UNDO":"REDO")} exact_native=true receipts={operations.Count} own_sparse_ack=true");
    }

    private void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] tickets,
        IReadOnlyList<Edit> edits,bool undo)
    {
        Need(!Unsafe()&&tickets.Length==edits.Count,"unsettled write or receipt count");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var receipts=new List<SqlWriteReceipt>(tickets.Length);
        for(int i=0;i<tickets.Length;i++)
        {
            var (command,result)=tickets[i];var edit=edits[i];
            var receipt=SqlWriteReceipt.RequireConfirmed(session,command.Intent,result);
            var target=new SqlWriteTarget(SqlWriteEntity.Position,edit.Id,edit.Field);
            bool purchase=edit.Field=="purchase_price";
            Need((purchase?command.Adapter is SqlFinancialGraphCommand {IsAddressedPurchase:true}:
                edit.Field=="note"&&command.Adapter is SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true})&&
                receipt.GeneratedIdentity is null&&operations.Add(receipt.OperationId)&&command.Intent.ProtocolEpoch==owner.ProtocolEpoch,
                "unexpected command/receipt identity");
            var changed=receipt.Changes.Where(c=>!c.Before.Equals(c.After)).ToArray();
            Need(changed is [var exact]&&exact.Target==target,"receipt changed another field");
            var before=purchase?expectedGraph.Cells[target]:expectedText[edit.Id].Note;
            var desired=undo?(purchase?originalGraph.Cells[target]:originalText[edit.Id].Note):
                SqlWriteValue.From(purchase?(edit.Text.Length==0?(object?)null:double.Parse(edit.Text,CultureInfo.InvariantCulture)):(object)edit.Text);
            Need(changed[0].Before.Equals(before)&&changed[0].After.Equals(desired),"wrong native receipt before/postimage");
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,command.Intent,result);
            if(purchase)expectedGraph=expectedGraph.ProjectCell(new(target,before,desired));
            else expectedText[edit.Id]=(desired,expectedText[edit.Id].Catalog);
            receipts.Add(receipt);
        }
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,probeCursor:floor,
            probeKinds:kinds,retainedDisplayed:floor);
        Need(!checkpoint.HistoryLost&&checkpoint.EnabledKinds.SetEquals(kinds)&&checkpoint.Window is {} window&&
            window.ProvesCellWrites(floor,receipts,exactFifo:true)&&
            (Field("_scopedCursor") as SqlWriteFeedCursor)?.IsSameCompletedCheckpoint(checkpoint.Cursor)==true,
            "incomplete actual own CT window or mounted cursor");
        var native=SqlFinancialGraphOriginal.Capture(conn,tx,owner.ContractId,nonce,estimateCells:true);
        var mounted=Published();var text=ReadText(conn,tx);
        Need(native.Identity==owner&&mounted.Identity==owner&&SqlLinkedFinancialGraph.Same(expectedGraph,native.Graph)&&
            SqlLinkedFinancialGraph.Same(expectedGraph,mounted.Graph)&&text.Count==expectedText.Count&&
            expectedText.All(p=>text.TryGetValue(p.Key,out var actual)&&actual.Note.Equals(p.Value.Note)&&actual.Catalog.Equals(p.Value.Catalog)),
            "native linked graph, unchanged peers, note or catalog drift");
        using(var journal=new SqlCommand("SELECT operation_id,client_session_id,outcome FROM dbo.gmc_write_operations",conn,tx))
        using(var r=journal.ExecuteReader())
        {
            var ids=new HashSet<Guid>();
            while(r.Read())Need(r.GetGuid(1)==session&&r.GetByte(2)==1&&ids.Add(r.GetGuid(0)),"foreign or failed receipt");
            Need(ids.SetEquals(operations)&&!r.NextResult(),"unexpected durable operation set");
        }
        floor=checkpoint.Cursor;tx.Commit();
    }
}
