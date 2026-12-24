using System.Collections.Immutable;

namespace GmcSmeta.Core.Domain;

public static partial class EstimateDeletePreview
{
    // One exact immutable display accumulator for a standalone document.
    // No SQL receipt, revision or editable original may be derived from it.
    // Only the specific root and its immediate section/parent change per edit.
    internal sealed class RootSaleProjection
    {
        private readonly IReadOnlyDictionary<int,(int Row,int Position)> positions;
        private readonly IReadOnlyDictionary<int,int> sections;
        private readonly ImmutableList<EstimateRow> rows,positionRows;
        private readonly ImmutableHashSet<int> edited;
        private readonly ImmutableList<(int Section,int? Parent)> affected;
        private readonly decimal material,work,workRows;

        internal EstimateDocument Source { get; }
        internal EstimateDocument Document { get; }
        internal int Applied=>affected.Count;

        private RootSaleProjection(EstimateDocument source,EstimateDocument document,
            IReadOnlyDictionary<int,(int Row,int Position)> positions,IReadOnlyDictionary<int,int> sections,
            ImmutableList<EstimateRow> rows,ImmutableList<EstimateRow> positionRows,ImmutableHashSet<int> edited,
            ImmutableList<(int Section,int? Parent)> affected,decimal material,decimal work,decimal workRows)
        {
            Source=source;Document=document;this.positions=positions;this.sections=sections;
            this.rows=rows;this.positionRows=positionRows;this.edited=edited;this.affected=affected;
            this.material=material;this.work=work;this.workRows=workRows;
        }

        // Initial validation on the existing worker. The exact-sum certificate
        // is the same one used by the native client totals accumulator. Refuse
        // any inconsistent displayed section instead of predicting on it.
        internal static RootSaleProjection? Capture(EstimateDocument source,CancellationToken token)
        {
            if(source.Locked||source.MoneyFromStages||source.RoundRows is not bool roundRows||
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
                    if(row.Id<=0||positions.Count>=source.Positions||
                        !ReferenceEquals(row,source.PositionsInOrder[positions.Count])||
                        !slots.TryAdd(row.Id,(i,positions.Count)))return null;
                    positions.Add(row);
                }
            }
            if(positions.Count!=source.Positions||systems.Count!=source.Systems||
                positions.Any(row=>!sections.ContainsKey(row.SystemId))||
                systems.Any(row=>row.ParentSystemId is int parent&&
                    (parent==row.SystemId||!sections.ContainsKey(parent))))return null;
            try
            {
                var fold=FoldMoney(source,positions,roundRows,token,certifyExact:true);
                if(!fold.Exact||fold.Totals!=source.Totals||fold.Statistics!=source.Statistics)return null;
                var children=ChildSums(systems,fold.Sections,token);
                foreach(var section in systems)
                {
                    token.ThrowIfCancellationRequested();
                    if(section.Amount!=SectionAmount(section.SystemId,fold.Sections,children))return null;
                }
                return new(source,source,slots,sections,source.Rows.ToImmutableList(),positions.ToImmutableList(),
                    ImmutableHashSet<int>.Empty,ImmutableList<(int,int?)>.Empty,fold.MaterialRaw,fold.WorkRaw,fold.WorkRowsRaw);
            }
            catch(OverflowException){return null;}
        }

        internal RootSaleProjection? Append(EstimateEditPreview.Edit edit)
        {
            if(Applied>=10_000||edited.Contains(edit.PositionId)||!positions.TryGetValue(edit.PositionId,out var slot)||
                Source.RoundRows is not bool roundRows)return null;
            var before=rows[slot.Row];
            try
            {
                if(EstimateEditPreview.LiteralRootSale(before,edit) is not {} next)return null;
                var oldValue=Contribution(before,roundRows);
                var newValue=Contribution(next,roundRows);
                if(!oldValue.CanSumExactly||!newValue.CanSumExactly||oldValue.Work!=newValue.Work)return null;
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
                var totals=Totals.FinishEstimateDeletePreview(Source,m,work,Source.Positions);
                var document=Source with {Rows=nextRows,PositionsInOrder=nextPositions,Totals=totals,Statistics=Statistics(totals,w)};
                return new(Source,document,positions,sections,nextRows,nextPositions,edited.Add(edit.PositionId),
                    affected.Add((section.SystemId,section.ParentSystemId)),m,work,w);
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

        internal bool TrySection(int id,out EstimateRow original,out EstimateRow current)
        {
            original=current=null!;
            if(!sections.TryGetValue(id,out int slot))return false;
            original=Source.Rows[slot];current=rows[slot];return true;
        }
    }
}
