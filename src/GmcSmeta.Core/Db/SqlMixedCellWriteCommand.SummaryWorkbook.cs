using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlMixedCellWriteCommand
{
    internal sealed record SummaryNumberEdit(SqlScopedNumericCell Original,string Input);
    private readonly long? summaryContractId;
    internal bool IsOwnedSummaryWorkbook => summaryContractId.HasValue;

    // First reviewed mixed Summary profile: independent unsigned material
    // roots, one edited field per root, no generated identities. The text
    // route is the same no-catalog fallback as the inline Summary editor.
    internal static SqlMixedCellWriteCommand CreateOwnedSummaryWorkbook(string nonce,Guid operation,Guid session,Guid groupId,
        IReadOnlyList<NoteEdit> text,IReadOnlyList<SummaryNumberEdit> numbers,IReadOnlyList<SqlProcurementFieldOriginal> purchases,
        SqlSupplierChoice supplier)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || operation==Guid.Empty || session==Guid.Empty || groupId==Guid.Empty ||
            text.Count+numbers.Count+purchases.Count>MaxCells || purchases.Count==0 || text.Count+numbers.Count==0 ||
            supplier.Id<=0 || purchases.Any(p=>p is not {Field:SqlProcurementField.Supplier,NativeParentId:null,
                MaterialCompanyId:null,LegalOwner:null,LegalBase:null,DocumentLocked:false} || p.LegalOutOfKp==true ||
                p.ProcurementId<=0 || Equals(p.Value.Value,supplier.Id)))throw Invalid();
        var rows=text.Select(e=>e.Original).Concat(numbers.Select(e=>e.Original.Identity)).Concat(purchases.Select(p=>p.Identity)).ToArray();
        if(rows.Any(r=>r is not {Schema32Fixture:true,EstimateScalarOnly:false,ParentId:null,StageSourceId:null,ComponentNumeric:false,NoteOwner:null} ||
            r.Form.Value is not ("" or "kp") || EstimateStatistics.IsWorkName(r.Name.Value as string??"")) ||
            rows.Select(r=>r.PositionId).Distinct().Count()!=rows.Length ||
            rows.Select(r=>(r.ContractId,r.ObjectId,r.ProtocolEpoch)).Distinct().Count()!=1 ||
            numbers.Any(n=>n.Original.Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
                n.Original.FormulaEvidence.Value is not null || !ValidNumber(n)))throw Invalid();
        var first=rows[0];
        IEnumerable<Part> Parts()
        {
            foreach(var edit in text)
            {
                var command=SqlSchema32NoteCommand.CreateMixedSummaryText(nonce,edit.Original,operation,session,edit.Input,groupId);
                yield return new(command.Intent,command);
            }
            foreach(var edits in numbers.GroupBy(n=>n.Original.Field))
            {
                var command=SqlPurchasePriceKeyCommand.CreateOwnedLogicalMixedPart(nonce,edits.Select(n=>n.Original),
                    operation,session,edits.ToDictionary(n=>n.Original.PositionId,n=>n.Input),groupId);
                yield return new(command.Intent,command);
            }
            var assignment=purchases.Count==1?
                SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,purchases,operation,session,supplier,groupId,groups:[],summarySingleton:true):
                SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce,purchases,operation,session,supplier,groupId);
            yield return new(assignment.Intent,assignment);
        }
        return new(Parts(),operation,session,first.ProtocolEpoch,groupId,history:false,fixtureNonce:nonce,summaryContractId:first.ContractId);
    }

    private static bool ValidNumber(SummaryNumberEdit n)=>
        n.Input.Length==0?n.Original.Field==SqlPositionNumericField.PurchasePrice:
        decimal.TryParse(n.Input,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out var amount) &&
        amount>=0 && amount<=NumberText.MaxNumber && (decimal)(double)amount==amount &&
        SqlSummaryPriceExchange.PriceText(amount)==n.Input;

    private static bool SummaryPartsAreIndependent(Part[] parts,long contract,string nonce)
    {
        var roots=new HashSet<long>();var supplier=0;var other=0;
        foreach(var p in parts)
        {
            if(p.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.Contract).Any(e=>e.Target.Id!=contract))return false;
            IEnumerable<long> ids;
            switch(p.Adapter)
            {
                case SqlSchema32NoteCommand note when note.Nonce==nonce && p.Intent.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:"name" or "unit"}} change]:
                    ids=[change.Target.Id];other++;break;
                case SqlPurchasePriceKeyCommand number when number.FixtureNonce==nonce && number.Field is
                    (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice):
                    ids=number.PositionIds;other++;break;
                case SqlProcurementFieldCommand procurement when procurement.FixtureNonce==nonce && procurement.ContractId==contract && procurement.IsOwnedSummarySupplier:
                    ids=procurement.PositionIds;supplier++;break;
                default:return false;
            }
            foreach(var id in ids)if(id<=0 || !roots.Add(id))return false;
        }
        return supplier==1 && other>0 && roots.Count<=MaxCells;
    }

    // Ordinary mixed orders keep their existing terminal check. For the new
    // profile the same outer journal triggers must not alter any of its
    // independent native roots or the supplier assignment after its DML.
    internal IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? ReadOwnedSummaryReceiptValues(SqlConnection conn,SqlTransaction tx,
        long contract,string nonce,Guid epoch,Guid session,SqlWriteReceipt receipt,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(summaryContractId!=contract || FixtureNonce!=nonce || Intent.ProtocolEpoch!=epoch ||
            Intent.ClientSessionId!=session || receipt.ClientSessionId!=session)return null;
        try
        {
            if(UsesStagedSummaryWorkbook)return ReadStagedSummaryReceipt(conn,tx,receipt,token);
            VerifyTerminalSummary(conn,tx,receipt,token);
            return receipt.Changes.ToDictionary(c=>c.Target,c=>c.After);
        }
        catch(SqlWriteDependencyException){return null;}
        catch(System.IO.InvalidDataException){return null;}
    }

    internal void VerifyTerminalSummary(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt outer,CancellationToken token=default)
    {
        if(summaryContractId is not long contract)return;
        if(outer.OperationId!=Intent.OperationId || outer.ClientSessionId!=Intent.ClientSessionId ||
            outer.RequestFingerprint!=Intent.RequestFingerprint)throw Invalid();
        var written=outer.Changes.ToDictionary(c=>c.Target);
        foreach(var part in parts)
        {
            token.ThrowIfCancellationRequested();
            var receipt=new SqlWriteReceipt(part.Intent,part.Intent.Changes.Select(c=>written[c.Target]));
            switch(part.Adapter)
            {
                case SqlSchema32NoteCommand note:
                    note.VerifyTerminalMixedSummaryText(conn,tx,receipt);break;
                case SqlPurchasePriceKeyCommand numeric:
                    var rows=SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,numeric.PositionIds.Select(id=>(contract,id)).ToArray(),numeric.Field);
                    var cells=SqlScopedNumericCell.FromProjection(rows,default)
                        .ToDictionary(n=>(n.PositionId,SqlPositionNumericPolicy.Column(n.Field)));
                    if(!numeric.MatchesOwnedReadback(receipt,cells))throw Invalid();
                    break;
                case SqlProcurementFieldCommand procurement:
                    var actual=procurement.ReadRequestReceiptValues(conn,tx,contract,default);
                    if(receipt.Changes.Any(c=>!actual.TryGetValue(c.Target,out var value) || !value.Equals(c.After)))throw Invalid();
                    break;
                default:throw Invalid();
            }
        }
    }

    private static SqlWriteDependencyException Invalid()=>new("Не подтверждены независимые исходные строки совместного импорта Сводной.");
}
