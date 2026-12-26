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
        var absences=ReadWorkbookSupplierAbsences(conn,tx,contract,floor,source,missing,ct);
        var command=BuildWorkbookSupplierCommand(conn,tx,nonce,Guid.NewGuid(),session,Guid.NewGuid(),kinds,source,input,known,choice,native,absences,fact,ct);
        return command switch
        {
            SqlMaterialSupplierCreateCommand create=>SqlWriteExecutor.Prepare(create.Intent,create),
            SqlProcurementFieldCommand assign=>SqlWriteExecutor.Prepare(assign.Intent,assign),
            _=>throw Invalid()
        };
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

    private static (long[] Missing,SqlProcurementFieldOriginal[] Native,IReadOnlyList<SqlSupplierChoice>? Directory,
        SqlProcurementFieldCommand.SummaryFactWitness[]? Fact) ReadWorkbookSupplierBase(Microsoft.Data.SqlClient.SqlConnection conn,
        Microsoft.Data.SqlClient.SqlTransaction tx,long contract,SqlWriteFeedCursor floor,IReadOnlySet<string> kinds,CostSummaryData displayed,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,IReadOnlyList<SummaryRoundTrip.Edit> edits,CancellationToken ct)
    {
        var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:floor);
        if(!cp.MatchesDisplayFloor(floor,kinds) || !kinds.Contains(SqlProcurementFieldCommand.FixtureKind) ||
            !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,SqlPositionFeedFields.Supplier,ct) ||
            edits.Count<1 || edits.Any(e=>e.Field!="supplier" || e.PositionId is not >0 || e.New is not string name || name!=name.Trim() ||
                name.Length>SqlServerSuppliers.NameLimit))throw Invalid();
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
        var needDirectory=edits.Any(e=>e.New is string {Length:>0});
        var directory=needDirectory?SqlSupplierChoice.ReadDirectory(conn,tx,floor.ProtocolEpoch,ct):null;
        if(needDirectory && directory is null)throw Invalid();
        var native=existing.Length==0?[]:SqlProcurementFieldOriginal.ReadCurrent(conn,tx,existing.Select(id=>(contract,id)).ToArray(),
            SqlProcurementField.Supplier,schema32Fixture:true,materialSupplier:true).ToArray();
        if(native.Length!=existing.Length || !native.Select(n=>n.PositionId).Order().SequenceEqual(existing.Order()) ||
            native.Any(n=>n.MaterialCompanyId is not null || !source[n.PositionId].Matches(n,floor.ProtocolEpoch,contract,n.PositionId)))throw Invalid();
        var fact=ids.Any(id=>source[id].NativeInvoiceFact.HasValue)?existing.Select(id=>
            new SqlProcurementFieldCommand.SummaryFactWitness(id,source[id].ProcurementId,source[id].NativeInvoiceFact)).ToArray():null;
        return (missing,native,directory,fact);
    }

    private static (bool Known,SqlSupplierChoice? Choice) ResolveWorkbookSupplier(IReadOnlyList<SqlSupplierChoice>? directory,string input)
    {
        if(input.Length>0 && directory is null)throw Invalid();
        var known=SqlSupplierChoice.TryResolveDirectoryName(directory,input,out var choice);
        if(input.Length>0 && (known?choice?.Name!=input:directory!.Any(s=>string.Equals(s.Name.Trim(),input,StringComparison.OrdinalIgnoreCase))))throw Invalid();
        return (known,choice);
    }

    private static (string Input,long[] Missing,SqlProcurementFieldOriginal[] Native,bool Known,SqlSupplierChoice? Choice,
        SqlProcurementFieldCommand.SummaryFactWitness[]? Fact) ReadWorkbookSupplierInputs(Microsoft.Data.SqlClient.SqlConnection conn,
        Microsoft.Data.SqlClient.SqlTransaction tx,long contract,SqlWriteFeedCursor floor,IReadOnlySet<string> kinds,CostSummaryData displayed,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,IReadOnlyList<SummaryRoundTrip.Edit> edits,CancellationToken ct)
    {
        if(edits.Count==0 || edits.Select(e=>e.New).Distinct().Count()!=1)throw Invalid();
        var (missing,native,directory,fact)=ReadWorkbookSupplierBase(conn,tx,contract,floor,kinds,displayed,source,edits,ct);
        var input=(string)edits[0].New!;
        var (known,choice)=ResolveWorkbookSupplier(directory,input);
        return (input,missing,native,known,choice,fact);
    }


    internal sealed record WorkbookSupplierPart(SqlSummaryWorkbookPart Part,SqlMaterialSupplierAbsence? LoneAbsence,long? Catalog);
    internal sealed record WorkbookSupplierCapture(SqlProcurementFieldOriginal[] Native,SqlMaterialSupplierAbsence[] Absences,
        IReadOnlyList<SqlSupplierChoice>? Directory);
    internal static WorkbookSupplierCapture CaptureWorkbookSupplierParts(Microsoft.Data.SqlClient.SqlConnection conn,
        Microsoft.Data.SqlClient.SqlTransaction tx,long contract,SqlWriteFeedCursor floor,IReadOnlySet<string> kinds,CostSummaryData displayed,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,IReadOnlyList<SummaryRoundTrip.Edit> edits,CancellationToken ct)
    {
        if(edits.Count==0)return new([],[],null);
        var (missing,native,directory,fact)=ReadWorkbookSupplierBase(conn,tx,contract,floor,kinds,displayed,source,edits,ct);
        if(fact is not null)throw Invalid();
        return new(native,ReadWorkbookSupplierAbsences(conn,tx,contract,floor,source,missing,ct),directory);
    }

    internal static IReadOnlyList<WorkbookSupplierPart> PrepareWorkbookSupplierParts(Microsoft.Data.SqlClient.SqlConnection conn,
        Microsoft.Data.SqlClient.SqlTransaction tx,string nonce,long contract,Guid session,Guid operation,Guid group,SqlWriteFeedCursor floor,
        IReadOnlySet<string> kinds,CostSummaryData displayed,IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,
        IReadOnlyList<SummaryRoundTrip.Edit> edits,CancellationToken ct,SqlSummaryWorkbookRetainedLink? retainedLink=null,
        IReadOnlyDictionary<long,SqlSummaryWorkbookRootLink>? rootLinks=null,WorkbookSupplierCapture? capture=null)
    {
        if(edits.Count==0)return [];
        var (native,absences,directory)=capture??CaptureWorkbookSupplierParts(conn,tx,contract,floor,kinds,displayed,source,edits,ct);
        var result=new List<WorkbookSupplierPart>();
        var nativeById=native.ToDictionary(n=>n.PositionId);
        var absenceById=absences.ToDictionary(n=>n.PositionId);
        var groups=edits.GroupBy(e=>(Name:(string)e.New!,Root:rootLinks?.ContainsKey(e.PositionId!.Value)==true ||
            retainedLink is {} r && e.PositionId==r.Before.PositionId?e.PositionId!.Value:0L)).ToArray();
        var names=groups.Select(g=>g.Key.Name).Distinct(StringComparer.Ordinal).ToArray();
        if(names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length)throw Invalid();
        foreach(var selected in groups)
        {
            var ids=selected.Select(e=>e.PositionId!.Value).Order().ToArray();
            var (known,choice)=ResolveWorkbookSupplier(directory,selected.Key.Name);
            var retained=rootLinks?.GetValueOrDefault(selected.Key.Root)?.Retained ??
                (retainedLink?.Before.PositionId==selected.Key.Root?retainedLink:null);
            // Existing known-ID assignment already has the reviewed wide
            // scope. Generated supplier/procurement batches retain their
            // smaller native creation budget; all chunks still belong to ONE
            // outer operation and share its exact directory witness.
            var size=selected.Key.Root!=0?1:known && !ids.Any(id=>source[id].IsProcurementAbsent)?ids.Length:SqlMixedCellWriteCommand.MaxCells;
            foreach(var chunk in ids.Chunk(size))
            {
                var old=chunk.Where(nativeById.ContainsKey).Select(id=>nativeById[id]).ToArray();
                var first=chunk.Where(absenceById.ContainsKey).Select(id=>absenceById[id]).ToArray();
                ISqlWriteAdapter command;
                if(retained is not null)
                {
                    if(old.Length!=1 || first.Length!=0 || old[0].ProcurementId!=retained.Before.ProcurementId ||
                        !kinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind))throw Invalid();
                    command=selected.Key.Name.Length==0?
                        SqlMaterialSupplierCreateCommand.ClearSummaryForWorkbook(nonce,old[0],retained.Before,operation,session):
                        SqlMaterialSupplierCreateCommand.ReassignSummaryForWorkbook(nonce,old[0],retained.Before,choice,
                            selected.Key.Name,operation,session);
                }
                else command=BuildWorkbookSupplierCommand(conn,tx,nonce,operation,session,group,kinds,source,selected.Key.Name,known,choice,old,first,null,ct);
                var part=command switch
                {
                    SqlMaterialSupplierCreateCommand create=>create.AsWorkbookPart(),
                    SqlProcurementFieldCommand assign=>new ExistingSupplierWorkbookPart(assign),
                    _=>throw Invalid()
                };
                var lone=first.Length==1 && old.Length==0?first[0]:null;
                result.Add(new(part,lone,lone is null?null:source[lone.PositionId].CatalogId));
            }
        }
        return result;
    }

    private static SqlMaterialSupplierAbsence[] ReadWorkbookSupplierAbsences(Microsoft.Data.SqlClient.SqlConnection conn,
        Microsoft.Data.SqlClient.SqlTransaction tx,long contract,SqlWriteFeedCursor floor,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,long[] missing,CancellationToken ct)
    {
        if(missing.Length==0)return [];
        var budget=new SqlFeedProjectionBudget();
        var absent=missing.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)
            .SelectMany(ids=>SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn,tx,contract,ids,ct,budget:budget,projectFirstAssignment:true)).ToArray();
        if(!absent.Select(n=>n.PositionId).Order().SequenceEqual(missing.Order()) ||
            absent.Any(n=>!source[n.PositionId].MatchesAbsence(n,floor.ProtocolEpoch,contract,n.PositionId)))throw Invalid();
        return absent;
    }

    private static ISqlWriteAdapter BuildWorkbookSupplierCommand(Microsoft.Data.SqlClient.SqlConnection conn,Microsoft.Data.SqlClient.SqlTransaction tx,
        string nonce,Guid operation,Guid session,Guid group,IReadOnlySet<string> kinds,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> source,string input,bool known,SqlSupplierChoice? choice,
        SqlProcurementFieldOriginal[] native,SqlMaterialSupplierAbsence[] absences,SqlProcurementFieldCommand.SummaryFactWitness[]? fact,CancellationToken ct)
    {
        if(absences.Length!=0 || !known)
        {
            if(input.Length==0 || !kinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind))throw Invalid();
            SqlMaterialSupplierCreateCommand command;
            if(absences.Length==0)
                command=native.Length==1?SqlMaterialSupplierCreateCommand.ReassignSummaryByName(nonce,native[0],input,operation,session,fact):
                    SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(nonce,native,input,operation,session,exactFacts:fact);
            else
            {
                var targets=absences.Select(n=>(n,source[n.PositionId].CatalogId)).ToArray();
                command=native.Length!=0?SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce,native,targets,choice,input,operation,session,
                    wideMaterials:true,exactFacts:fact):targets.Length==1?
                    SqlMaterialSupplierCreateCommand.CreateSummary(nonce,targets[0].n,targets[0].CatalogId,choice,input,operation,session,exactFirstName:choice is null):
                    SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,targets,choice,input,operation,session,exactFirstName:choice is null);
            }
            if(fact is not null)command.RequireMixedSummaryFactSnapshot(conn,tx,ct);
            return command;
        }
        var assign=native.Length==1?SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,native,operation,session,choice,group,
            groups:[],summarySingleton:true,exactFacts:fact):SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce,native,operation,session,choice,
                group,exactFacts:fact);
        if(fact is not null)assign.RequireSummaryFactSnapshot(conn,tx,ct);
        return assign;
    }

    private static SqlWriteDependencyException Invalid()=>new("Состав закупок, исходные значения или поставщик не подтверждены. Загрузка отменена целиком.");
}
