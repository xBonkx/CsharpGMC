using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    // One frozen Ctrl+C root. The displayed decimal alone cannot distinguish adjacent SQL
    // FLOATs; each scalar and logical map key must agree with the same native publication.
    private sealed record SourceFamily(long Contract,int System,int[] Ids);
    internal sealed class FirstFormulaOriginal
    {
        private readonly CopiedRow Copy;
        private readonly string Nonce;
        private readonly SqlSectionIdentity Source;
        private readonly (SqlScopedNumericCell Qty,SqlScopedNumericCell Sale,SqlScopedNumericCell Purchase,SqlScopedNumericCell Work)? Cells;
        private readonly SourceFamily? Family;
        private FirstFormulaOriginal(CopiedRow copy,string nonce,SqlSectionIdentity source,
            (SqlScopedNumericCell,SqlScopedNumericCell,SqlScopedNumericCell,SqlScopedNumericCell)? cells, SourceFamily? family=null) =>
            (Copy,Nonce,Source,Cells,Family)=(copy,nonce,source,cells,family);

        internal CopiedRow Verify(string nonce,SqlSectionIdentity target)
        {
            if (nonce!=Nonce || Source.ProtocolEpoch!=target.ProtocolEpoch || !Admitted(Source) || !Admitted(target) ||
                !SqlSystemCopyCommand.CopyFormulaValuesMatch(Copy.Formulas,true,(double)Copy.Qty,(double)Copy.Price,(double?)Copy.PurchasePrice,(double?)Copy.WorkPrice))
                throw new SqlWriteDependencyException("Исходные значения формул не совпадают со скопированными строками.");
            var keys=SqlFormulaKeyEvidence.ReadSelected(SqlWriteValue.From(Copy.Formulas),["qty","price","purchase_price","work_price"]);
            bool childFormula=false;
            foreach (var child in Copy.Children??[])
            {
                if (child.Formulas.Length==0 && !child.FormulaPurchasePrice.HasValue) continue;
                // Native component editors admit quantity and planned purchase, never sale or SMR.
                if (child.Formulas.Length>10_000 || !SqlSystemCopyCommand.CopyFormulaValuesMatch(child.Formulas,true,(double)child.Qty,null,(double?)child.FormulaPurchasePrice) ||
                    SqlFormulaKeyEvidence.ReadSelected(SqlWriteValue.From(child.Formulas),["qty","purchase_price"]).Values.All(v=>v.Value is null))
                    throw new SqlWriteDependencyException("Исходная формула количества или закупочной цены комплектующей не подтверждена.");
                childFormula=true;
            }
            if(!childFormula && keys.Values.All(e=>e.Value is null)) throw new SqlWriteDependencyException("В строке нет исходной формулы.");
            if(Cells is { } c)
            {
                if(!c.Qty.FormulaEvidence.Equals(keys["qty"]) ||
                    !c.Sale.FormulaEvidence.Equals(keys["price"]) || !c.Purchase.FormulaEvidence.Equals(keys["purchase_price"]) ||
                    !c.Work.FormulaEvidence.Equals(keys["work_price"]) || !c.Qty.Value.MatchesNative((double)Copy.Qty) ||
                    !c.Sale.Value.MatchesNative((double)Copy.Price) || !c.Purchase.Value.MatchesNative((double?)Copy.PurchasePrice) ||
                    !c.Work.Value.MatchesNative((double?)Copy.WorkPrice)) throw new SqlWriteDependencyException("Исходная формула строки изменилась.");
            }
            return new FirstFormulaCopy(Copy,Nonce,Source.ProtocolEpoch,Family){WorkPrice=Copy.WorkPrice};
        }

        internal static FirstFormulaOriginal? Capture(string nonce,SqlSectionIdentity owner,
            int id,int system,CopiedRow row,IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers,
            EstimateDocument? source=null,EstimateRow? root=null)
        {
            if (row.GetType()!=typeof(CopiedRow) || PlainDisplayRoot(row) ||
                !Admitted(owner) || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || id<=0 || system<=0) return null;
            if(row.Children is {Count:>0} parts)
            {
                if(source is not {Locked:false,MoneyFromStages:false,PositionsInOrder:EstimateReader.OpeningPositions pub} ||
                    source.ContractId!=owner.ContractId || source.Form!=owner.Form || source.NativePositionOrders?.Count!=source.Positions || root is null || root.Id!=id || root.SystemId!=system ||
                    root.SortKey<0 || parts.Count>=source.Rows.Count-root.SortKey ||
                    !ReferenceEquals(root,source.Rows[root.SortKey]) || root.Name!=row.Name || root.Unit!=row.Unit || root.Note!=row.Note ||
                    root.Qty!=row.Qty || root.Price!=row.Price || root.PurchasePrice!=row.PurchasePrice || root.WorkPrice!=row.WorkPrice ||
                    root.Formulas!=row.Formulas) return null;
                var start=pub.ExactFamilyIndex(root,parts.Count); if(start<0) return null;
                for(int i=0;i<parts.Count;i++)
                {
                    var child=source.Rows[root.SortKey+1+i]; var copy=parts[i];
                    if(!ReferenceEquals(pub[start+i+1],child) || child.ParentPositionId!=id || child.SystemId!=system || child.Name!=copy.Name || child.Unit!=copy.Unit ||
                        child.Qty!=copy.Qty || child.Price!=0 || child.WorkPrice.HasValue || child.PurchasePrice!=copy.FormulaPurchasePrice || child.Note!=copy.Note ||
                        (string.IsNullOrWhiteSpace(child.Formulas) || child.Formulas.Trim()=="{}" ? "" : child.Formulas)!=copy.Formulas) return null;
                }
                return new(row with {Children=Array.AsReadOnly(parts.ToArray())},nonce,owner,null,
                    new(owner.ContractId,system,Enumerable.Range(start,1+parts.Count).Select(i=>pub[i].Id).ToArray()));
            }
            if (!numbers.TryGetValue((id,"qty"),out var qty) || !numbers.TryGetValue((id,"price"),out var sale) ||
                !numbers.TryGetValue((id,"purchase_price"),out var purchase) || !numbers.TryGetValue((id,"work_price"),out var work))
                return null;
            var basis=qty.Identity;
            if (!basis.Schema32Fixture || basis.EstimateScalarOnly || basis.ComponentNumeric || basis.ParentId is not null ||
                basis.StageSourceId is not null || basis.ProtocolEpoch!=owner.ProtocolEpoch || basis.ContractId!=owner.ContractId ||
                basis.ObjectId!=owner.ObjectId || basis.PositionId!=id || basis.SystemId!=system ||
                !basis.Form.MatchesNative(owner.Form) || !basis.Name.MatchesNative(row.Name) || !basis.Unit.MatchesNative(row.Unit) ||
                qty.Field!=SqlPositionNumericField.Quantity || sale.Field!=SqlPositionNumericField.SalePrice ||
                purchase.Field!=SqlPositionNumericField.PurchasePrice || work.Field!=SqlPositionNumericField.WorkPrice ||
                !SqlPlainPositionRead.SameIdentity(basis,sale.Identity) || !SqlPlainPositionRead.SameIdentity(basis,purchase.Identity) ||
                !SqlPlainPositionRead.SameIdentity(basis,work.Identity))
                return null;
            return new(row with {Children=null},nonce,owner,(qty,sale,purchase,work));
        }
    }

    internal static bool VerifiedFirstChildMaps(CopiedRow row) => row is FirstFormulaCopy f && f.Unchanged;

    // A copy in the same document may itself still be visible. Admit its maps only when the
    // current SQL publication proves the same complete ordered family and bit-exact cells.
    internal static bool PastedFamilyMoneyBasis(EstimateDocument document,IReadOnlyList<CopiedRow> roots) => PastedFamilyMoneyBasis(document,roots,null);
    private static bool PastedFamilyMoneyBasis(EstimateDocument document,IReadOnlyList<CopiedRow> roots,long[]? created)
    {
        if(roots is not [FirstFormulaCopy {Origin:{ } origin} copy]) return BatchMoneyBasis(document);
        if(!copy.Unchanged || copy.Children is not {Count:>0} parts || origin.Ids.Length!=parts.Count+1 ||
            created is not null && created.Length!=origin.Ids.Length) return false;
        var maps=new Dictionary<long,string>();
        var at=-1;
        if(origin.Contract==document.ContractId)
        {
            if(document.PositionsInOrder is not EstimateReader.OpeningPositions pub ||
                pub.FirstOrDefault(r=>r.Id==origin.Ids[0]) is not { } root || root.SystemId!=origin.System ||
                (at=pub.ExactFamilyIndex(root,parts.Count))<0) return false;
        }
        int n=0;
        foreach(var (input,parent) in FlattenClipboardFamilies(roots))
        {
            if(at>=0)
            {
                // IDs and source scalars/maps are both required: a replaced child or edited
                // expression evaluating to the same decimal cannot attest the original family.
                var row=document.PositionsInOrder[at+n];
                if(document.NativePositionOrders is not { } native || !native.TryGetValue(row.Id,out var pos) ||
                    pos.Outside!=false || pos.StageSource.HasValue || !pos.Order.HasValue || pos.ParentId!=row.ParentPositionId ||
                    row.SortKey<0 || row.SortKey>=document.Rows.Count || !ReferenceEquals(row,document.Rows[row.SortKey]) ||
                    row.Id!=origin.Ids[n] || !MatchesDisplayRow(row,input,origin.System,parent is int p ? origin.Ids[p] : null) ||
                    !maps.TryAdd(row.Id,input.Formulas)) return false;
            }
            if(created is not null && !maps.TryAdd(created[n],input.Formulas)) return false;
            n++;
        }
        return BatchMoneyBasis(document,maps);
    }

    // Flatten only behind a stamped family: this cannot be submitted independently as a root.
    private sealed record FirstChildFormulaCopy(CopiedChild Child)
        : CopiedRow(Child.Name,Child.Unit,Child.Qty,0m,Child.FormulaPurchasePrice,Child.Note,Child.Formulas,null);

    private sealed record FirstFormulaCopy(CopiedRow Source,string Nonce,Guid Epoch,SourceFamily? Origin)
        : CopiedRow(Source.Name,Source.Unit,Source.Qty,Source.Price,Source.PurchasePrice,Source.Note,Source.Formulas,Source.Children)
    {
        // With-expressions on CopiedRow retain its runtime type. Altering any proved field
        // or changing the frozen direct children invalidates the proof.
        internal bool Unchanged => (ReferenceEquals(Children,Source.Children) || Children is not null && Source.Children is not null && Children.SequenceEqual(Source.Children)) && Name==Source.Name && Unit==Source.Unit &&
            Qty==Source.Qty && Price==Source.Price && PurchasePrice==Source.PurchasePrice && Note==Source.Note &&
            Formulas==Source.Formulas && WorkPrice==Source.WorkPrice;
    }
}
