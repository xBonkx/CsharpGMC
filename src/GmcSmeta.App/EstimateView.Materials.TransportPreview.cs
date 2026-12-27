using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Display-only image. The original article, Materials data, owner and
    // cursor remain authoritative until the existing receipt/readback path.
    internal sealed record MaterialsTransportPreview(CostMaterialsData Before, CostMaterialsData After, EstimateDocument Document);

    internal static MaterialsTransportPreview? PrepareMaterialsTransportPreview(SqlWritePreparedCommand prepared,
        EstimateDocument estimate, SqlTotalsArticleOriginal original, CostMaterialsData data)
    {
        if (prepared.Adapter is not SqlTotalsArticleCommand command || !ReferenceEquals(command.Intent,prepared.Intent) ||
            !command.MatchesReadbackOwner(original) || command.FixtureNonce is null ||
            original is not {Schema32Fixture:true,Locked.Value:false,LegalOwner:null,LegalHasActs:false,
                StageGroup:false,StageGroupAllocated:false,StageHasTarget:false,TransportNote:{ } note} ||
            estimate.Locked || estimate.MoneyFromStages || estimate.RoundRows is null || data.Locked ||
            prepared.Intent.ProtocolEpoch!=original.ProtocolEpoch || prepared.Intent.AtomicGroupId is null ||
            prepared.Intent.Changes.Count!=3 || !data.MatchesRowRounding(estimate) ||
            !MatchesAmount(original.Value(SqlTotalsArticle.TransportCost),data.TransportCost) ||
            !MatchesAmount(original.Value(SqlTotalsArticle.TransportAmount),data.TransportAmount,nullIsZero:true) ||
            (note.Value as string ?? "")!=data.TransportNoteJson) return null;

        var cost=prepared.Intent.Changes.SingleOrDefault(c=>c.Target==original.Target(SqlTotalsArticle.TransportCost));
        var sale=prepared.Intent.Changes.SingleOrDefault(c=>c.Target==original.Target(SqlTotalsArticle.TransportAmount));
        var text=prepared.Intent.Changes.SingleOrDefault(c=>c.Target==original.TransportNoteTarget);
        if (cost is null || sale is null || text is null || !text.Expected.Equals(note) ||
            text.Desired.Value is not (null or string))return null;
        // Reuse the canonical article reducer (including native FLOAT display
        // rounding, discount and VAT). The note is carried separately because
        // it does not participate in the financial article algorithm.
        if(AcceptedMoneyImage.FromArticles(estimate,original,[cost,sale]) is not { } image ||
            image.Materials(data,CancellationToken.None) is not { } amounts ||
            !ReferenceEquals(amounts.Positions,data.Positions)||!ReferenceEquals(amounts.Systems,data.Systems))return null;
        var next=MaterialsProjection.PreviewTransport(amounts,amounts.TransportCost,amounts.TransportAmount,text.Desired.Value as string??"");
        return new(data,next,image.Document);

        static bool MatchesAmount(SqlWriteValue native,decimal? shown,bool nullIsZero=false)=>
            native.Value is null ? shown==(nullIsZero?(decimal?)0m:null) :
            native.Value is double number&&double.IsFinite(number)&&Math.Abs(number)<=(double)NumberText.MaxNumber&&
            Money.FromDouble(number)==shown;
    }

    // A single short-lived paint lease, driven by the existing queue's actual
    // admission/outcome callbacks. No editor baseline or additional write lane.
    internal (Action Accepted,Action<PendingCellOutcome> Outcome) BindMaterialsTransportDisplay(MaterialsTransportPreview frame,
        (decimal Rev,decimal Cost,decimal Cov,int Missing,int NoPrice) counts,Func<bool> owns)
    {
        bool painted=false,settled=false;
        void Accepted()
        {
            if(settled||painted||!owns())return;
            painted=true;
            try
            {
                if(MaterialsFillTiles(counts,frame.After,owns)&&owns())
                    PaintMaterialsContractPreview(frame.Document.Totals,frame.Document,publicationCurrent:owns);
            }
            catch(Exception ex)
            {
                // Optional display failures cannot affect the reserved SQL command.
                System.Diagnostics.Trace.WriteLine(ex);
                if(owns()&&MaterialsFillTiles(counts,frame.Before,owns)&&owns())HideMaterialsContractPreview();
                painted=false;
            }
        }
        void Outcome(PendingCellOutcome outcome)
        {
            if(settled)return;
            settled=true;
            // A confirmed receipt remains visible until authoritative reload.
            // A refused or unknown COMMIT withdraws the proposed money now;
            // never retry, commit, unlock history, or change the native data.
            if(outcome==PendingCellOutcome.Confirmed||!painted||!owns())return;
            if(MaterialsFillTiles(counts,frame.Before,owns)&&owns())HideMaterialsContractPreview();
        }
        return (Accepted,Outcome);
    }

    private (Action Accepted,Action<PendingCellOutcome> Outcome)? CaptureScopedMaterialsTransportDisplay(SqlWritePreparedCommand prepared,
        EstimateDocument estimate,SqlTotalsArticleOriginal original,CostMaterialsData data,Func<bool> owner)
    {
        if(!owner()||_materialsAggregatePainted||_materialsAggregateQueued||_materialsSalePreviews.Count!=0||
            _materialsLoading||_materialsViewProjection.IsPending||_materialsProjection.IsPending||_materialsSearchProjection.IsPending||
            MaterialsView is not { } view||view.MatContractPreview.Visibility!=Visibility.Collapsed||
            HasGridEdit(MaterialsGrid)) return null;
        var grouped=ReferenceEquals(data,_materialsKpPublished)?_materialsKpCounts:null;
        var ordered=ReferenceEquals(data,_materialsOrderedPublished?.Data)?_materialsOrderedPublished?.Counts:null;
        if(grouped is not null&&!ReferenceEquals(grouped.Source,data.Positions)||
            ordered is not null&&!ReferenceEquals(ordered.Source,data.Positions))return null;
        var counts=grouped?.Total??ordered?.Total;
        if(counts is not { } baseline)return null;
        MaterialsTransportPreview? frame;
        try { frame=PrepareMaterialsTransportPreview(prepared,estimate,original,data); }
        catch(Exception ex) when(ex is OverflowException or ArgumentException or InvalidOperationException)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            return null;
        }
        if(frame is null)return null;
        var grid=MaterialsGrid;
        var built=_materialsBuilt;
        var visible=_materialsVisibleRows;
        var order=_materialsOrderVersion;
        var mode=_materialsMode;
        bool Owns()=>owner()&&ReferenceEquals(view,MaterialsView)&&ReferenceEquals(grid,MaterialsGrid)&&
            ReferenceEquals(built,_materialsBuilt)&&ReferenceEquals(visible,_materialsVisibleRows)&&order==_materialsOrderVersion&&mode==_materialsMode&&
            (grouped is not null?ReferenceEquals(data,_materialsKpPublished)&&ReferenceEquals(grouped,_materialsKpCounts):
                ReferenceEquals(data,_materialsOrderedPublished?.Data)&&ReferenceEquals(ordered,_materialsOrderedPublished?.Counts));
        return Owns()?BindMaterialsTransportDisplay(frame,baseline,Owns):null;
    }
}
