using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Freeze the actual mounted group writer only once. The existing cost
    // captures retain each view's native role and projection options. No
    // physical scalar or displayed/group membership is inferred here.
    private AddressedCostRead? CaptureAddressedGroupRead(CellReadback? captured,ScopedFinancialBasis? parent,SqlWriteFeedCursor? floor)
    {
        if(captured is not {SummaryGroupWork:true,MaterialsScalarGroupWork:false,GroupSource:{} group} read ||
            parent is not {FinancialRoots:not null} || floor is not {IsPartial:false} ||
            _scopedCellBurst is not {Running:false,GroupLane:{} lane,Arrival:null} burst ||
            lane.Mode!=group.Mode || group.Mode!=_visibleEstimateMode || group.Mode is not ("materials" or "summary") ||
            !ReferenceEquals(read.Document,_estimate) || !ReferenceEquals(burst.Document,read.Document) ||
            !ReferenceEquals(burst.Cursor,floor) || !ReferenceEquals(floor,_scopedCursor) || !ReferenceEquals(parent.Cursor,floor) ||
            !ReferenceEquals(group.Identity,_scopedEstimateIdentity) || !ReferenceEquals(floor,_scopedIdentityCursor) ||
            group.Identity.Owner!=parent.Original.Identity || group.Identity.Owner.CompanyId is not >0 ||
            group.Identity.Nonce!=_scopedReadNonce || burst.Nonce!=_scopedReadNonce || burst.Connection!=_sqlConnectionString ||
            !CompleteGroupWorkReceipts(burst) || read.Writes.Length!=burst.Accepted.Count ||
            // A company scalar-only lane is eligible only when it already
            // owns this exact common group basis; the normal scalar path
            // without a GroupLane remains unchanged.
            !CompanySystemWorkWindow(read) &&
                !read.Writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryMaterialPriceGroup:true,IsCompanyMaterialGroupSparseReadback:true}) &&
                !ReferenceEquals(lane.CompanyBasis,group.Basis) ||
            read.Writes.Any(w=>!MaterialGroupRootAdapter(w.Adapter,w.Receipt,group.Identity,group.Mode,_scopedSession)) ||
            _scopedFeedKinds is not {} kinds)return null;
        bool summary=group.Mode=="summary";
        var tab=summary?_scopedSummaryFinancial:_scopedMaterialsFinancial;
        var cursor=summary?_scopedSummaryCursor:_scopedMaterialsCursor;
        var observed=summary?_summaryFeedObserved:_materialsFeedObserved;
        var tabKinds=summary?_summaryFeedKinds:_materialsFeedKinds;
        if(tab is not {FinancialRoots:not null} || !ReferenceEquals(tab,group.Basis) || cursor is null ||
            !ReferenceEquals(cursor,tab.Cursor) || !ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis) ||
            !cursor.IsSameCompletedCheckpoint(floor) || observed?.IsSameCompletedCheckpoint(floor)!=true ||
            tabKinds?.SetEquals(kinds)!=true || summary && !ReferenceEquals(_scopedSummaryOwner,floor) ||
            tab.Original.Identity!=parent.Original.Identity || tab.Original.FixtureNonce!=parent.Original.FixtureNonce)return null;
        var connection=_sqlConnectionString;var nonce=_scopedReadNonce;var session=_scopedSession;var contract=_contractId;
        bool Owner()=>!_detached && connection==_sqlConnectionString && nonce==_scopedReadNonce && session==_scopedSession &&
            contract==_contractId && !_serverConflict && _scopedUnresolved is null &&
            !burst.Running && burst.Accepted.Count==read.Writes.Length && burst.Next==read.Writes.Length && burst.Pending.Count==0;
        bool work=summary && (CompanySystemWorkWindow(read) || read.Writes.Any(w=>w.Adapter is SqlFinancialGraphCommand scalar &&
            scalar.OwnFinancialRootValue(w.Receipt,session) is {Target.Field:"work_cost" or "work_sell"}));
        return summary?CaptureAddressedSummaryRead(parent,read,floor,session,Owner,financialWork:work,groupOnly:true):
            CaptureAddressedMaterialsRead(parent,read,session,Owner,groupOnly:true);
    }
}
