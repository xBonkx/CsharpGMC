using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerSummaryExcel
{
    // One directory resolution, one owned command and one inverse. Missing and
    // existing purchases can participate together, never as separate writes.
    internal static Task<SqlWritePreparedCommand> PrepareSuppliersAsync(string connection,string nonce,long contract,Guid session,
        SqlWriteFeedCursor floor,IReadOnlySet<string> kinds,CostSummaryData displayed,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,IReadOnlyList<SummaryRoundTrip.Edit> edits,
        CancellationToken token)=>SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
    {
        var (input,missing,native,known,choice,fact)=ReadWorkbookSupplierInputs(conn,tx,contract,floor,kinds,displayed,source,edits,ct);
        var op=Guid.NewGuid();
        if(missing.Length!=0 || !known)
        {
            if(input.Length==0 || !kinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind))throw Invalid();
            SqlMaterialSupplierCreateCommand command;
            if(missing.Length==0)
                command=native.Length==1?SqlMaterialSupplierCreateCommand.ReassignSummaryByName(nonce,native[0],input,op,session,fact):
                    SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(nonce,native,input,op,session,exactFacts:fact);
            else
            {
                var absent=SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn,tx,contract,missing,ct,projectFirstAssignment:true).ToArray();
                if(!absent.Select(n=>n.PositionId).Order().SequenceEqual(missing.Order()) ||
                    absent.Any(n=>!source[n.PositionId].MatchesAbsence(n,floor.ProtocolEpoch,contract,n.PositionId)))throw Invalid();
                var targets=absent.Select(n=>(n,source[n.PositionId].CatalogId)).ToArray();
                command=native.Length!=0?SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce,native,targets,choice,input,op,session,
                    wideMaterials:true,exactFacts:fact):targets.Length==1?
                    SqlMaterialSupplierCreateCommand.CreateSummary(nonce,targets[0].n,targets[0].CatalogId,choice,input,op,session,exactFirstName:choice is null):
                    SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,targets,choice,input,op,session,exactFirstName:choice is null);
            }
            if(fact is not null)command.RequireMixedSummaryFactSnapshot(conn,tx,ct);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        var assign=native.Length==1?SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,native,op,session,choice,Guid.NewGuid(),
            groups:[],summarySingleton:true,exactFacts:fact):SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce,native,op,session,choice,
                Guid.NewGuid(),exactFacts:fact);
        if(fact is not null)assign.RequireSummaryFactSnapshot(conn,tx,ct);
        return SqlWriteExecutor.Prepare(assign.Intent,assign);
    },token);


    internal static Task<SqlWritePreparedCommand> PrepareMixedExistingAsync(string connection,string nonce,long contract,Guid session,
        SqlWriteFeedCursor floor,IReadOnlySet<string> kinds,CostSummaryData displayed,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,
        IReadOnlyDictionary<(long,string),SqlScopedNumericCell> numbers,IReadOnlyList<SummaryRoundTrip.Edit> edits,
        CancellationToken token)=>SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
    {
        if(!kinds.Contains(SqlMixedCellWriteCommand.FixtureKind) ||
            edits.Count is <2 or >SqlMixedCellWriteCommand.MaxCells ||
            edits.Any(e=>e.PositionId is not >0) || edits.Select(e=>e.PositionId).Distinct().Count()!=edits.Count)throw Invalid();
        var suppliers=edits.Where(e=>e.Field=="supplier").ToArray();
        var (_,missing,native,known,choice,fact)=ReadWorkbookSupplierInputs(conn,tx,contract,floor,kinds,displayed,source,suppliers,ct);
        if(missing.Length!=0 || fact is not null || !known || choice is null)throw Invalid();
        var data=displayed.Rows.ToDictionary(r=>r.Id);
        var text=new List<SqlMixedCellWriteCommand.NoteEdit>();
        var numeric=new List<SqlMixedCellWriteCommand.SummaryNumberEdit>();
        foreach(var edit in edits.Where(e=>e.Field!="supplier"))
        {
            ct.ThrowIfCancellationRequested();
            var id=edit.PositionId!.Value;
            var textField=edit.Field is "name" or "unit";
            if(!kinds.Contains(textField?SqlSchema32NoteCommand.CommandKind:SqlPurchasePriceKeyCommand.FixtureKind) ||
                !numbers.TryGetValue((id,textField?"qty":edit.Field),out var n) ||
                !data.TryGetValue(id,out var row) || row is not {Work:false,Kids:false,Fact:false,ProcurementIdentityKnown:true,
                    NativeComponents:{Complete:true,Count:0}} || row.NativeProcurementId is not null ||
                row.Id!=id || row.SystemId!=edit.SystemId || row.Name!=edit.OriginalName || row.Unit!=edit.OriginalUnit ||
                n.Identity.ContractId!=contract || n.Identity.PositionId!=id || n.Identity.ProtocolEpoch!=floor.ProtocolEpoch ||
                n.Identity.SystemId!=row.SystemId || !n.Identity.Name.MatchesNative(row.Name) || !n.Identity.Unit.MatchesNative(row.Unit))throw Invalid();
            if(textField)
            {
                if(edit.New is not string value || edit.Old is not string old ||
                    old!=(edit.Field=="name"?row.Name:row.Unit) || n.Identity.CatalogId.Value is not null ||
                    n.Field!=SqlPositionNumericField.Quantity)throw Invalid();
                text.Add(new(n.Identity.WithProjectedIdentityText(edit.Field),value));
            }
            else
            {
                if(edit.Field is not ("qty" or "price" or "purchase_price") ||
                    SqlPositionNumericPolicy.Column(n.Field)!=edit.Field || n.FormulaEvidence.Value is not null ||
                    (n.Value.Value is double d?Convert.ToDecimal(d):edit.Field=="purchase_price"?(decimal?)null:0m)!=(decimal?)edit.Old ||
                    (edit.Field=="purchase_price"?row.NativeCostValues is null:row.NativeSaleValues is null) ||
                    !row.MatchesNativeNumber(edit.Field,n.Value) ||
                    edit.QuantityBasis is decimal qty && qty!=row.Qty ||
                    edit.New is not (null or decimal))throw Invalid();
                numeric.Add(new(n,edit.New is decimal amount?SqlSummaryPriceExchange.PriceText(amount):""));
            }
        }
        var command=SqlMixedCellWriteCommand.CreateOwnedSummaryWorkbook(nonce,Guid.NewGuid(),session,Guid.NewGuid(),text,numeric,native,choice);
        return SqlWriteExecutor.Prepare(command.Intent,command);
    },token);

    private static (string Input,long[] Missing,SqlProcurementFieldOriginal[] Native,bool Known,SqlSupplierChoice? Choice,
        SqlProcurementFieldCommand.SummaryFactWitness[]? Fact) ReadWorkbookSupplierInputs(Microsoft.Data.SqlClient.SqlConnection conn,
        Microsoft.Data.SqlClient.SqlTransaction tx,long contract,SqlWriteFeedCursor floor,IReadOnlySet<string> kinds,CostSummaryData displayed,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,IReadOnlyList<SummaryRoundTrip.Edit> edits,CancellationToken ct)
    {
        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:floor);
        if(!cp.MatchesDisplayFloor(floor,kinds) || !kinds.Contains(SqlProcurementFieldCommand.FixtureKind) ||
            !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,SqlPositionFeedFields.Supplier,ct) ||
            edits.Count<1 || edits.Any(e=>e.Field!="supplier" || e.PositionId is not >0 || e.New is not string) ||
            edits.Select(e=>e.New).Distinct().Count()!=1)throw Invalid();
        var input=(string)edits[0].New!;
        if(input!=input.Trim() || input.Length>SqlServerSuppliers.NameLimit)throw Invalid();
        var data=displayed.Rows.ToDictionary(r=>r.Id);
        var ids=edits.Select(e=>e.PositionId!.Value).ToArray();
        if(ids.Distinct().Count()!=ids.Length || ids.Length>SqlProcurementFieldCommand.MaxOwnedPositions)throw Invalid();
        foreach(var e in edits)
        {
            var id=e.PositionId!.Value;
            if(!source.TryGetValue(id,out var before) || !data.TryGetValue(id,out var row) || !before.MatchesPublishedRow(row) ||
                before.Form is not ("" or "kp") || e.Old is not string old || old!=(before.SupplierName??"") ||
                e.OriginalName!=row.Name || e.OriginalUnit!=row.Unit || row.SystemId!=e.SystemId)throw Invalid();
        }
        var missing=ids.Where(id=>source[id].IsProcurementAbsent).ToArray();
        var existing=ids.Except(missing).ToArray();
        var directory=input.Length==0?null:SqlSupplierChoice.ReadDirectory(conn,tx,floor.ProtocolEpoch,ct);
        if(input.Length>0 && directory is null)throw Invalid();
        var known=SqlSupplierChoice.TryResolveDirectoryName(directory,input,out var choice);
        if(input.Length>0 && (known?choice?.Name!=input:directory!.Any(s=>string.Equals(s.Name.Trim(),input,StringComparison.OrdinalIgnoreCase))))throw Invalid();
        var native=existing.Length==0?[]:SqlProcurementFieldOriginal.ReadCurrent(conn,tx,existing.Select(id=>(contract,id)).ToArray(),
            SqlProcurementField.Supplier,schema32Fixture:true,materialSupplier:true).ToArray();
        if(native.Length!=existing.Length || !native.Select(n=>n.PositionId).Order().SequenceEqual(existing.Order()) ||
            native.Any(n=>n.MaterialCompanyId is not null || !source[n.PositionId].Matches(n,floor.ProtocolEpoch,contract,n.PositionId)))throw Invalid();
        var fact=ids.Any(id=>source[id].NativeInvoiceFact.HasValue)?existing.Select(id=>
            new SqlProcurementFieldCommand.SummaryFactWitness(id,source[id].ProcurementId,source[id].NativeInvoiceFact)).ToArray():null;
        return (input,missing,native,known,choice,fact);
    }

    private static SqlWriteDependencyException Invalid()=>new("Состав закупок, исходные значения или поставщик не подтверждены. Загрузка отменена целиком.");
}
