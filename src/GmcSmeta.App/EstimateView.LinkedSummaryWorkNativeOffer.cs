using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using RestWitness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record LinkedSummaryWorkNativeOffer(ScopedFinancialBasis Parent,ScopedFinancialBasis Tab,
        RestWitness Witness,SqlWriteChange Change);

    // Freeze the exact already-displayed parent/native-Summary roles on the
    // UI thread before the background optional read. No new editor authority.
    private LinkedSummaryWorkNativeOffer? CaptureLinkedSummaryWorkNativeOffer(ScopedSummaryInlineEdit edit,string input,SqlWriteChange? reserved)
    {
        if(!ScopedSummaryInlineAdmissionCurrent(edit) || _scopedEstimateFinancial is not {} parent || edit.SingleSaleBasis is not {} tab ||
            CaptureLinkedSummaryWorkRole(edit.Row,edit.Field,parent,tab) is not {} role || _estimate is not {} document ||
            _scopedEstimateIdentity is not {} identity || parent.LinkedQuantities is not {} series ||
            document.PositionsInOrder.FirstOrDefault(r=>r.Id==role.Root) is not {} row ||
            series.PlanningWorkWitness(identity,parent.Original,document,parent.Cursor,row,role.Field) is not {} witness || witness.Copy!=role.Copy ||
            SqlServerCostSummary.ValidatePlanningInput(input,out _,out var value) is not null || value is not decimal rate)return null;
        var change=new SqlWriteChange(new(SqlWriteEntity.Position,role.Root,role.Field),role.Before,SqlWriteValue.From((double)rate));
        if(change.Expected.Equals(change.Desired) || reserved is not null && reserved!=change)return null;
        return new(parent,tab,witness,change);
    }

    private static async Task<SqlFinancialGraphCommand?> TryPrepareLinkedSummaryWorkNativeAsync(LinkedSummaryWorkNativeOffer offer,
        string nonce,string connection,string input,Guid session)
    {
        try
        {
            return await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:offer.Tab.Cursor);
                if(checkpoint.HistoryLost || !checkpoint.Cursor.IsSameCompletedCheckpoint(offer.Tab.Cursor) ||
                    !checkpoint.Cursor.IsSameCompletedCheckpoint(offer.Parent.Cursor) || !checkpoint.EnabledKinds.Contains(SqlFinancialGraphCommand.FixtureKind))return null;
                return SqlFinancialGraphCommand.TryPrepareAddressedRestCopyPlanningWork(conn,tx,
                    offer.Parent.Original,offer.Parent.Cursor,offer.Tab.Original,offer.Tab.Cursor,offer.Witness,offer.Change,input,Guid.NewGuid(),session,ct);
            },default);
        }
        catch(SqlException){return null;} // Existing full verified writer remains the fallback after this read-only attempt.
    }
}
