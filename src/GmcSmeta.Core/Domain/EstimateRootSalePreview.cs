using System.Collections.Immutable;
using FinancialReservation = GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries.Reservation;

namespace GmcSmeta.Core.Domain;

public static partial class EstimateDeletePreview
{
    // One exact immutable display accumulator for a standalone document.
    // The historical root-sale projection now covers qty and sale in FIFO order.
    // No SQL receipt, revision or editable original may be derived from it.
    // Only the specific root and its immediate section/parent change per edit.
    internal sealed class RootSaleProjection
    {
        private readonly IReadOnlyDictionary<int,(int Row,int Position)> positions;
        private readonly IReadOnlyDictionary<int,int> sections;
        private readonly ImmutableList<EstimateRow> rows,positionRows;
        // Per-root identity of the last money-bearing token, not another write
        // queue. Purchase-only predecessors leave both KP operands unchanged.
        private readonly ImmutableDictionary<int,FinancialReservation> nativeLatest;
        // Linked addressed-only proof may reserve DISTINCT roots, never a
        // repeated or another linked owner. The parent display carries no
        // stage allocation, copy, act, or native writer postimage.
        private readonly EstimateEditPreview.LinkedPriceMoney? linkedOwner;
        private readonly ImmutableHashSet<int> linkedEdited;
        // Ordinary prepared literal roots are exact DISTINCT rows. Do not
        // reinterpret a pure/native/linked prefix or admit repeated fields.
        private readonly ImmutableHashSet<int> preparedEdited;
        private readonly ImmutableList<(int Section,int? Parent)> affected;
        private readonly decimal material,work,workRows;

        internal EstimateDocument Source { get; }
        internal EstimateDocument Document { get; }
        internal int Applied=>affected.Count;

        private RootSaleProjection(EstimateDocument source,EstimateDocument document,
            IReadOnlyDictionary<int,(int Row,int Position)> positions,IReadOnlyDictionary<int,int> sections,
            ImmutableList<EstimateRow> rows,ImmutableList<EstimateRow> positionRows,
            ImmutableDictionary<int,FinancialReservation> nativeLatest,
            EstimateEditPreview.LinkedPriceMoney? linkedOwner,ImmutableHashSet<int> linkedEdited,
            ImmutableHashSet<int> preparedEdited,ImmutableList<(int Section,int? Parent)> affected,decimal material,decimal work,decimal workRows)
        {
            Source=source;Document=document;this.positions=positions;this.sections=sections;
            this.rows=rows;this.positionRows=positionRows;this.nativeLatest=nativeLatest;
            this.linkedOwner=linkedOwner;this.linkedEdited=linkedEdited;this.preparedEdited=preparedEdited;this.affected=affected;
            this.material=material;this.work=work;this.workRows=workRows;
        }

        // Initial validation on the existing worker. The exact-sum certificate
        // is the same one used by the native client totals accumulator. Refuse
        // any inconsistent displayed section instead of predicting on it.
        internal static RootSaleProjection? Capture(EstimateDocument source,CancellationToken token) => CaptureCore(source,null,token);

        internal static RootSaleProjection? CaptureLinked(EstimateDocument source,EstimateEditPreview.Edit first,CancellationToken token)
        {
            // Do not infer this special case from MoneyFromStages or lack of a
            // visible child. The native linked root proof is mandatory.
            if(first.LinkedPrice is not {} linked)return null;
            try
            {
                if(EstimateEditPreview.LiteralRootMoney(source,linked.Row,first) is null)return null;
                return CaptureCore(source,linked,token);
            }
            catch(OverflowException){return null;}
        }

        private static RootSaleProjection? CaptureCore(EstimateDocument source,EstimateEditPreview.LinkedPriceMoney? linkedOwner,CancellationToken token)
        {
            if(source.Locked||source.MoneyFromStages!=(linkedOwner is not null && !linkedOwner.IsHistorical)||source.RoundRows is not bool roundRows||
                source.Positions<1||source.Positions!=source.Totals.Positions||
                source.Positions!=source.PositionsInOrder.Count||source.Positions>ExactDecimalSum.MaxContributions)return null;
            var slots=new Dictionary<int,(int Row,int Position)>();
            var sections=new Dictionary<int,int>();
            var systems=new List<EstimateRow>();
            var positions=new List<EstimateRow>(source.Positions);
            for(int i=0;i<source.Rows.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                var row=source.Rows[i];
                if(row.IsSystem)
                {
                    if(!sections.TryAdd(row.SystemId,i))return null;
                    systems.Add(row);
                }
                else
                {
                    if(row.Id<=0||!MatchesPositionSlot(source,row,positions.Count)||
                        !slots.TryAdd(row.Id,(i,positions.Count)))return null;
                    positions.Add(row);
                }
            }
            if(positions.Count!=source.Positions||systems.Count!=source.Systems||
                positions.Any(row=>!sections.ContainsKey(row.SystemId))||
                systems.Any(row=>!HasKnownSectionParent(row,sections.ContainsKey)))return null;
            try
            {
                var fold=FoldMoney(source,positions,roundRows,token,certifyExact:true);
                // The linked parent reader uses the parent's own row sums and
                // header terms. Its statistics are the exact reader's policy,
                // not the old ordinary display split by work-name.
                var statistics=source.MoneyFromStages?EstimateReader.Statistics(fold.Totals):fold.Statistics;
                if(!fold.Exact||fold.Totals!=source.Totals||statistics!=source.Statistics)return null;
                var children=ChildSums(systems,fold.Sections,token);
                foreach(var section in systems)
                {
                    token.ThrowIfCancellationRequested();
                    if(section.Amount!=SectionAmount(section.SystemId,fold.Sections,children))return null;
                }
                return new(source,source,slots,sections,source.Rows.ToImmutableList(),positions.ToImmutableList(),
                    ImmutableDictionary<int,FinancialReservation>.Empty,linkedOwner,ImmutableHashSet<int>.Empty,
                    ImmutableHashSet<int>.Empty,ImmutableList<(int,int?)>.Empty,fold.MaterialRaw,fold.WorkRaw,fold.WorkRowsRaw);
            }
            catch(OverflowException){return null;}
        }

        internal RootSaleProjection? Append(EstimateEditPreview.Edit edit)
        {
            if(Applied>=10_000||!positions.TryGetValue(edit.PositionId,out var slot)||
                Source.RoundRows is not bool roundRows)return null;
            var edited=linkedEdited;
            if(linkedOwner is {} owner)
            {
                if(edit.LinkedPrice is not {} linked||!ReferenceEquals(owner.Original,linked.Original)||
                    !ReferenceEquals(owner.Series,linked.Series)||!ReferenceEquals(owner.QuantitySeries,linked.QuantitySeries)||linkedEdited.Contains(edit.PositionId))return null;
                edited=linkedEdited.Add(edit.PositionId);
            }
            else if(edit.LinkedPrice is not null)return null;
            var reservation=edit.FinancialReservation;
            var prepared=edit.PreparedNumber;
            // A pure display-only prefix may not be relabelled as a native
            // one (or vice versa). Same formatted amount is not token ownership.
            if(Applied!=0&&((nativeLatest.Count!=0)!=(reservation is not null) ||
                (preparedEdited.Count!=0)!=(prepared is not null)))return null;
            var preparedRows=preparedEdited;
            if(prepared is not null)
            {
                if(linkedOwner is not null||reservation is not null||edit.NativeChange is not null||
                    prepared.Identity is not {Schema32Fixture:true,EstimateScalarOnly:false,ComponentNumeric:false,ParentId:null,StageSourceId:null}||
                    prepared.Graph is not null||edit.Field is not ("qty" or "price")||prepared.Change.Desired.Value is not double||
                    prepared.Formula.Expected.Value is not null||prepared.Formula.Desired.Value is not null||preparedEdited.Contains(edit.PositionId))return null;
                preparedRows=preparedRows.Add(edit.PositionId);
            }
            var latest=nativeLatest;
            if(reservation is not null)
            {
                if(!EstimateEditPreview.FollowsNativeReservation(reservation,nativeLatest.GetValueOrDefault(edit.PositionId)))return null;
                latest=nativeLatest.SetItem(edit.PositionId,reservation);
            }
            var before=rows[slot.Row];
            // A typed ordinary prefix must originate from actual native FLOAT
            // evidence, not an equal formatted decimal or missing operand.
            if(prepared is not null && before.NativeReadValues is null)return null;
            try
            {
                if((prepared is null?EstimateEditPreview.LiteralRootMoney(Source,before,edit):
                    EstimateEditPreview.ApplyPreparedMoney(Source,before,before,edit,null)) is not {} next)return null;
                var oldValue=Contribution(before,roundRows);
                var newValue=Contribution(next,roundRows);
                if(!oldValue.CanSumExactly||!newValue.CanSumExactly)return null;
                // Both the direct section amount and its parent's immediate-child
                // amount contain this one contribution. A grandparent does not:
                // the canonical ChildSums adds the direct child sums only.
                var nextRows=rows.SetItem(slot.Row,next);
                var section=rows[sections[before.SystemId]];
                void ReplaceSection(int id)
                {
                    int i=sections[id];
                    var current=rows[i];
                    decimal amount=current.Amount-oldValue.Material+newValue.Material;
                    if(amount!=current.Amount)nextRows=nextRows.SetItem(i,current with {Amount=amount});
                }
                ReplaceSection(section.SystemId);
                if(section.ParentSystemId is int parent)ReplaceSection(parent);
                var nextPositions=positionRows.SetItem(slot.Position,next);
                decimal m=material-oldValue.Material+newValue.Material;
                decimal w=workRows-oldValue.WorkRows+newValue.WorkRows;
                decimal currentWork=work-oldValue.Work+newValue.Work;
                var totals=Totals.FinishEstimateDeletePreview(Source,m,currentWork,Source.Positions);
                var statistics=Source.MoneyFromStages?EstimateReader.Statistics(totals):Statistics(totals,w);
                var document=Source with {Rows=nextRows,PositionsInOrder=nextPositions,Totals=totals,Statistics=statistics};
                return new(Source,document,positions,sections,nextRows,nextPositions,latest,linkedOwner,edited,preparedRows,
                    affected.Add((section.SystemId,section.ParentSystemId)),m,currentWork,w);
            }
            catch(OverflowException){return null;}
        }

        internal IEnumerable<int> AffectedSections(int after)
        {
            for(int i=after;i<affected.Count;i++)
            {
                yield return affected[i].Section;
                if(affected[i].Parent is int parent)yield return parent;
            }
        }

        // CaptureCore certifies a known, non-self section parent. A single
        // new edit therefore has at most two already-distinct affected IDs.
        // Keep the original lazy deduplication for every other suffix.
        internal IEnumerable<int> DistinctAffectedSections(int after) =>
            after>=0&&after==affected.Count-1?AffectedSections(after):AffectedSections(after).Distinct();

        internal bool TryPosition(int id,out EstimateRow original,out EstimateRow current)
        {
            original=current=null!;
            if(!positions.TryGetValue(id,out var slot))return false;
            original=Source.Rows[slot.Row];current=rows[slot.Row];return true;
        }

        internal bool TrySection(int id,out EstimateRow original,out EstimateRow current)
        {
            original=current=null!;
            if(!sections.TryGetValue(id,out int slot))return false;
            original=Source.Rows[slot];current=rows[slot];return true;
        }
    }
}
