using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    // One frozen Ctrl+C root. The displayed decimal alone cannot distinguish adjacent SQL
    // FLOATs; each scalar and logical map key must agree with the same native publication.
    internal sealed class FirstFormulaOriginal
    {
        private readonly CopiedRow Copy;
        private readonly string Nonce;
        private readonly SqlSectionIdentity Source;
        private readonly (SqlScopedNumericCell Qty,SqlScopedNumericCell Sale,SqlScopedNumericCell Purchase,SqlScopedNumericCell Work)? Cells;
        private FirstFormulaOriginal(CopiedRow copy,string nonce,SqlSectionIdentity source,
            (SqlScopedNumericCell,SqlScopedNumericCell,SqlScopedNumericCell,SqlScopedNumericCell)? cells) =>
            (Copy,Nonce,Source,Cells)=(copy,nonce,source,cells);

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
            return new FirstFormulaCopy(Copy,Nonce,Source.ProtocolEpoch){WorkPrice=Copy.WorkPrice};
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
                return new(row with {Children=Array.AsReadOnly(parts.ToArray())},nonce,owner,null);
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

    // Flatten only behind a stamped family: this cannot be submitted independently as a root.
    private sealed record FirstChildFormulaCopy(CopiedChild Child)
        : CopiedRow(Child.Name,Child.Unit,Child.Qty,0m,Child.FormulaPurchasePrice,Child.Note,Child.Formulas,null);

    private sealed record FirstFormulaCopy(CopiedRow Source,string Nonce,Guid Epoch)
        : CopiedRow(Source.Name,Source.Unit,Source.Qty,Source.Price,Source.PurchasePrice,Source.Note,Source.Formulas,Source.Children)
    {
        // With-expressions on CopiedRow retain its runtime type. Altering any proved field
        // or changing the frozen direct children invalidates the proof.
        internal bool Unchanged => (ReferenceEquals(Children,Source.Children) || Children is not null && Source.Children is not null && Children.SequenceEqual(Source.Children)) && Name==Source.Name && Unit==Source.Unit &&
            Qty==Source.Qty && Price==Source.Price && PurchasePrice==Source.PurchasePrice && Note==Source.Note &&
            Formulas==Source.Formulas && WorkPrice==Source.WorkPrice;
    }
}
