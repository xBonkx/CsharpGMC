using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal sealed record AgreementDateEditBasis(SqlAgreementDateCommand.Basis Basis,SqlWriteFeedCursor Cursor);

    // Explicit entry from the existing legal date field, not the normal card
    // loader. Reuse its native legal projection in the same Snapshot as the
    // reviewed date witness. A later unrelated journal tick is not a stale
    // legal card, but a changed displayed legal value/member is.
    internal static Task<AgreementDateEditBasis?> PrepareAgreementDateEditorAsync(string connection,string nonce,
        int objectId,AgreementCardSnapshot displayed,SqlWriteFeedCursor? floor,CancellationToken token=default)
    {
        if(!SqlWriteProtocolAdmission.IsFixture32Kind(SqlAgreementDateCommand.FixtureKind) ||
            displayed.RequiresLegalSelection || displayed.SelectedLegal is not { } selected ||
            selected.ObjectId!=objectId || displayed.ScopedCursor is not {IsPartial:false} shown ||
            floor is not {IsPartial:false}) return Task.FromResult<AgreementDateEditBasis?>(null);
        return SqlFeedSnapshot.RunOwnedSchema32Async<AgreementDateEditBasis?>(connection,nonce,(conn,tx,ct)=>
        {
            var basis=SqlFeedSnapshot.RequireRecoveryBasis(shown,floor);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,basis);
            if(cursor.IsPartial || !cursor.IsCompletedContinuationOf(shown) ||
                !cursor.IsCompletedContinuationOf(floor)) return null;
            // Do not fetch the same card twice at the same completed checkpoint.
            // CaptureForCard performs the exact kind and actual native owner proof.
            var fresh=cursor.IsSameCompletedCheckpoint(shown)?displayed:
                ReadAgreementCardCore(conn,objectId,selected.Id,"",tx,cursor,ct);
            if(fresh.RequiresLegalSelection || fresh.SelectedLegal!=selected ||
                !fresh.LegalCards.SequenceEqual(displayed.LegalCards)) return null;
            try
            {
                RequireSameAgreementDocuments(displayed.Documents,fresh.Documents.Select(d=>
                    ((long)d.Document.Id,d.Document.Kind,d.Document.BaseContractId,d.Document.StageOf)).ToHashSet());
            }
            catch(System.Data.DBConcurrencyException){return null;}
            var date=SqlAgreementDateCommand.CaptureForCard(conn,tx,fresh,cursor,ct);
            return date is null?null:new(date,cursor);
        },token);
    }
}
