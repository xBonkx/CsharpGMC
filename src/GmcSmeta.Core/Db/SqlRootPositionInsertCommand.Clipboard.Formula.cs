namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    // One frozen Ctrl+C leaf. The displayed decimal alone cannot distinguish adjacent SQL
    // FLOATs; each scalar and logical map key must agree with the same native publication.
    internal sealed class FirstFormulaOriginal
    {
        private readonly CopiedRow Copy;
        private readonly string Nonce;
        private readonly SqlSectionIdentity Source;
        private readonly SqlScopedNumericCell Qty,Sale,Purchase,Work;
        private FirstFormulaOriginal(CopiedRow copy,string nonce,SqlSectionIdentity source,SqlScopedNumericCell qty,
            SqlScopedNumericCell sale,SqlScopedNumericCell purchase,SqlScopedNumericCell work) =>
            (Copy,Nonce,Source,Qty,Sale,Purchase,Work)=(copy,nonce,source,qty,sale,purchase,work);

        internal CopiedRow Verify(string nonce,SqlSectionIdentity target)
        {
            if (nonce!=Nonce || Source.ProtocolEpoch!=target.ProtocolEpoch || !Admitted(Source) || !Admitted(target) ||
                !Qty.Value.MatchesNative((double)Copy.Qty) || !Sale.Value.MatchesNative((double)Copy.Price) ||
                !Purchase.Value.MatchesNative((double?)Copy.PurchasePrice) || !Work.Value.MatchesNative((double?)Copy.WorkPrice) ||
                !SqlSystemCopyCommand.CopyFormulaValuesMatch(Copy.Formulas,true,(double)Copy.Qty,(double)Copy.Price,(double?)Copy.PurchasePrice,(double?)Copy.WorkPrice))
                throw new SqlWriteDependencyException("Исходные значения формул не совпадают со скопированными строками.");
            var keys=SqlFormulaKeyEvidence.ReadSelected(SqlWriteValue.From(Copy.Formulas),["qty","price","purchase_price","work_price"]);
            if (keys.Values.All(e=>e.Value is null) || !Qty.FormulaEvidence.Equals(keys["qty"]) ||
                !Sale.FormulaEvidence.Equals(keys["price"]) || !Purchase.FormulaEvidence.Equals(keys["purchase_price"]) ||
                !Work.FormulaEvidence.Equals(keys["work_price"]))
                throw new SqlWriteDependencyException("Исходная формула строки изменилась.");
            return new FirstFormulaCopy(Copy,Nonce,Source.ProtocolEpoch){WorkPrice=Copy.WorkPrice};
        }

        internal static FirstFormulaOriginal? Capture(string nonce,SqlSectionIdentity owner,
            int id,int system,CopiedRow row,IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers)
        {
            if (row.GetType()!=typeof(CopiedRow) || row.Children is {Count:>0} || PlainDisplayRoot(row) ||
                !Admitted(owner) || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || id<=0 || system<=0 ||
                !numbers.TryGetValue((id,"qty"),out var qty) || !numbers.TryGetValue((id,"price"),out var sale) ||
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
            return new(row with {Children=null},nonce,owner,qty,sale,purchase,work);
        }
    }

    private sealed record FirstFormulaCopy(CopiedRow Source,string Nonce,Guid Epoch)
        : CopiedRow(Source.Name,Source.Unit,Source.Qty,Source.Price,Source.PurchasePrice,Source.Note,Source.Formulas,null)
    {
        // With-expressions on CopiedRow retain its runtime type. Altering any proved field
        // or adding a child invalidates the proof instead of silently reusing the stamp.
        internal bool Unchanged => Children is not {Count:>0} && Name==Source.Name && Unit==Source.Unit &&
            Qty==Source.Qty && Price==Source.Price && PurchasePrice==Source.PurchasePrice && Note==Source.Note &&
            Formulas==Source.Formulas && WorkPrice==Source.WorkPrice;
    }
}
