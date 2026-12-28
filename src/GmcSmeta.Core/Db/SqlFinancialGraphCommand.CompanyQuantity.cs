using System.Data;
using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private static bool IsIndependentOrdinaryQuantityOwner(SqlSectionIdentity identity) =>
        identity is { Kind: "kp", Locked: false, StageOf: null, Schema32Fixture: true,
            AgreementId: null, BaseContractId: null, Form: "" or "kp", AnnexNumber: "" };

    private static bool IsIndependentCompanyQuantityOwner(SqlSectionIdentity identity) =>
        identity.CompanyId is >0 && IsIndependentOrdinaryQuantityOwner(identity);

    // Do not widen the existing stage-quantity or plain-position writer.
    // Review only independent KP material rows with a company in their exact
    // native owner. The same absence predicates run under locks before the
    // write and after the journal (including inverse and no-op).
    internal static string DirectCompanyQuantitySql(bool lockAbsence, bool summaryOperands = false, bool exactPosition = false,
        int knownChildrenCount = 0, bool companyFreeFamily = false, bool retainedRootPlan = false, bool rootIdentity = false, int snapshotPositionsCount = 0, int lockedPositionsCount = 0, bool standaloneWorkbook = false,
        bool workbookPlanFacts = false, bool companyFamilyWorkbook = false,bool summaryQuantity=false,bool summaryWork=false,
        bool confirmedSupplierRoots=false,bool positionWorkPrice=false,bool sameSourceOnlyExtra=false)
    {
        // Only this one addressed retained quantity's locked point guard
        // may pin the known original legacy Excel provenance.
        if(sameSourceOnlyExtra && (!lockAbsence || !exactPosition || !retainedRootPlan || summaryOperands ||
            knownChildrenCount!=0 || companyFreeFamily || rootIdentity || snapshotPositionsCount!=0 || lockedPositionsCount!=0 ||
            standaloneWorkbook || workbookPlanFacts || companyFamilyWorkbook || confirmedSupplierRoots || positionWorkPrice))
            throw new ArgumentException("Source metadata requires one exact locked retained quantity.");
        if(positionWorkPrice && (!lockAbsence || !exactPosition || summaryOperands || knownChildrenCount!=0))
            throw new ArgumentException("Contractual work rate requires one locked position.");
        if(confirmedSupplierRoots && (snapshotPositionsCount==0 || lockAbsence || knownChildrenCount!=0 ||
            standaloneWorkbook || workbookPlanFacts || companyFamilyWorkbook))
            throw new ArgumentException("Retained supplier keys require an exact company Snapshot selection.");
        if((summaryQuantity || summaryWork) && !summaryOperands)throw new ArgumentException("Summary quantity/work needs its native operand packet.");
        var hold = lockAbsence ? " WITH(HOLDLOCK)" : "";
        var rootHold = lockAbsence ? " WITH(UPDLOCK,HOLDLOCK)" : "";
        if(snapshotPositionsCount is <0 or >SqlWriteQueueMode.MaxPendingCommands || snapshotPositionsCount!=0 &&
            (lockAbsence || exactPosition || summaryOperands || knownChildrenCount!=0 && !companyFamilyWorkbook || companyFreeFamily || retainedRootPlan || rootIdentity))
            throw new ArgumentException("Only a bounded independent Snapshot read may select multiple roots.");
        if (lockedPositionsCount is <0 or >SqlWriteQueueMode.MaxPendingCommands || lockedPositionsCount!=0 &&
            (!lockAbsence || snapshotPositionsCount!=0 || exactPosition || summaryOperands || knownChildrenCount!=0 && !companyFamilyWorkbook ||
                companyFreeFamily || retainedRootPlan || rootIdentity))
            throw new ArgumentException("Only a reviewed independent write batch may pin multiple roots.");
        var selectedCount = snapshotPositionsCount + lockedPositionsCount;
        if(companyFamilyWorkbook && (selectedCount==0 || exactPosition || summaryOperands || companyFreeFamily ||
            retainedRootPlan || rootIdentity || standaloneWorkbook || workbookPlanFacts))
            throw new ArgumentException("Only a protected company family workbook may exclude its exact native children.");
        if ((standaloneWorkbook || workbookPlanFacts) && selectedCount==0)
            throw new ArgumentException("Workbook requires exact selected roots.");
        var position = selectedCount!=0
            ? "AND p.id IN ("+string.Join(",",Enumerable.Range(0,selectedCount).Select(i=>"@root"+i))+")"
            : lockAbsence || exactPosition ? "AND p.id=@position" : "";
        if(knownChildrenCount is <0 or >SqlEstimateIdentityCommand.MaxProvenFamilyComponents || (knownChildrenCount!=0 || retainedRootPlan) && (!exactPosition && !companyFamilyWorkbook || summaryOperands) ||
            companyFreeFamily && knownChildrenCount==0 && !retainedRootPlan)
            throw new ArgumentException("Known children require one exact root and its protected family proof.");
        var excludeKnown = knownChildrenCount==0 ? "" : " AND child.id NOT IN ("+
            string.Join(",",Enumerable.Range(0,knownChildrenCount).Select(i=>"@child"+i))+")";
        var parentMatch = knownChildrenCount==0 ? "child.parent_id=p.id" : "(child.parent_id=p.id"+excludeKnown+")";
        var ownerCompany = companyFreeFamily || standaloneWorkbook ? "c.company_id IS NULL" : "c.company_id=@company";
        var otherProcurement=retainedRootPlan?" AND pr.id<>@retainedRootPlan":"";
        // NOT EXISTS(parent OR stage) is precisely the conjunction of the
        // two absences, also for the exact known-child exclusion. Use the
        // same serializable HOLDLOCK on EACH incoming range. A disjunction
        // scanned the positions table and escalated to OBJECT X in a normal
        // root write; the split lets the parent_id and stage_src indexes pin
        // their exact key ranges while the selected position keeps UPDLOCK.
        var childAbsence = $"NOT EXISTS(SELECT 1 FROM dbo.positions child{hold} WHERE {parentMatch})" +
            $" AND NOT EXISTS(SELECT 1 FROM dbo.positions child{hold} WHERE child.stage_src=p.id)";
        if (lockAbsence && summaryOperands) throw new ArgumentException("Summary operands are read-only.");
        if (rootIdentity && (!exactPosition || summaryOperands || knownChildrenCount!=0 || companyFreeFamily))
            throw new ArgumentException("Root identity requires an exact independent company position.");
        // A workbook needs its full plan facts. The supplier receipt reader already proved its
        // native roles: return just the physical ID for each selected root, rejecting missing,
        // duplicate or exchanged procurements. Other callers retain their original absence check.
        var planApply=workbookPlanFacts ? SummaryPlanFactApply("p.id",!lockAbsence,includeSupplier:true) :
            confirmedSupplierRoots ? "CROSS APPLY (SELECT TOP(2) native.id FROM dbo.procurement native WHERE native.position_id=p.id) pr" : "";
        var procurementAbsence=workbookPlanFacts || confirmedSupplierRoots ? "" :
            $"AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr{hold} WHERE pr.position_id=p.id{otherProcurement})";
        var columns = summaryOperands ? "@epoch," + SqlMaterialMarkupOriginal.OperandFields +
            "CAST(NULL AS bigint),CAST(NULL AS float),p.id,p.extra_json" + (summaryQuantity?",p.qty":"") + (summaryWork?",p.work_cost,p.work_sell":"") :
            rootIdentity ? "p.system_id,p.name,p.unit,c.form" :
            workbookPlanFacts ? "p.id,p.extra_json,p.catalog_item_id,"+SummaryPlanFactColumns(includeSupplier:true) :
            confirmedSupplierRoots ? "p.id,p.extra_json,pr.id" : "p.id,p.extra_json";
        return $"""
            SELECT {columns} FROM dbo.positions p{rootHold}
            JOIN dbo.systems sy{hold} ON sy.id=p.system_id
            JOIN dbo.contracts c{hold} ON c.id=sy.contract_id
            JOIN dbo.objects o{hold} ON o.id=c.object_id
            {planApply}
            WHERE c.id=@owner AND c.object_id=@object AND {ownerCompany} {position}
              AND c.kind=N'kp' AND c.form IN(N'',N'kp') AND c.locked=0 AND o.archived=0
              {(positionWorkPrice?"AND c.smr_mode=N'pos'":"")}
              AND c.stage_of IS NULL AND c.stage_rest=0 AND c.base_contract_id IS NULL
              AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0
              AND sy.stage_sys_src IS NULL AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
              {(companyFamilyWorkbook ? "AND p.area_manual IS NULL" : "")}{(sameSourceOnlyExtra?
                "AND p.area_manual IS NULL AND DATALENGTH(p.extra_json)=DATALENGTH(@sameQtyExtra) AND CONVERT(varbinary(max),p.extra_json)=CONVERT(varbinary(max),@sameQtyExtra)":"")}
              AND NOT EXISTS(SELECT 1 FROM dbo.meta km{hold} WHERE km.[key]=
                  N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml{hold} WHERE ml.document_id=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts linked{hold} WHERE linked.stage_of=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts linked{hold} WHERE linked.base_contract_id=c.id)
              AND {childAbsence}
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al{hold} WHERE al.position_id=p.id)
              {procurementAbsence}
              AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl{hold} WHERE sl.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.movements mv{hold} WHERE mv.position_id=p.id);
            """;
    }

    private static SqlCommand CompanyQuantityCommand(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity identity,long? position, bool summaryOperands = false,
        IReadOnlyList<long>? knownChildren = null,long? retainedRootPlan=null,IReadOnlyList<long>? snapshotPositions=null,
        IReadOnlyList<long>? lockedPositions=null,bool standaloneWorkbook=false,bool workbookPlanFacts=false,
        bool companyFamilyWorkbook=false,bool summaryQuantity=false,bool summaryWork=false,
        bool confirmedSupplierRoots=false,bool positionWorkPrice=false,string? sameSourceOnlyExtra=null)
    {
        if(sameSourceOnlyExtra is not null && (tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
            position is not >0 || !SqlSummarySameNumericSelection.SourceOnlyQuantityExtra(SqlWriteValue.From(sameSourceOnlyExtra))))
            throw InvalidRoot();
        if(retainedRootPlan is <=0 || knownChildren is not null && (knownChildren.Count>SqlEstimateIdentityCommand.MaxProvenFamilyComponents || knownChildren.Count==0 && retainedRootPlan is null || knownChildren.Any(child=>child<=0 || child==position) ||
            knownChildren.Distinct().Count()!=knownChildren.Count))
            throw new SqlWriteDependencyException("Не подтверждены ID комплектующих КП.");
        if(snapshotPositions is not null && (tx.IsolationLevel!=IsolationLevel.Snapshot || position is not null ||
            snapshotPositions.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || snapshotPositions.Any(id=>id<=0) ||
            snapshotPositions.Distinct().Count()!=snapshotPositions.Count))
            throw new SqlWriteDependencyException("Не подтверждены самостоятельные строки КП.");
        if (lockedPositions is not null && (tx.IsolationLevel!=IsolationLevel.ReadCommitted || position is not null ||
            snapshotPositions is not null || lockedPositions.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            lockedPositions.Any(id=>id<=0) || lockedPositions.Distinct().Count()!=lockedPositions.Count))
            throw new SqlWriteDependencyException("Не подтверждён набор самостоятельных строк для записи.");
        if (standaloneWorkbook && (identity.CompanyId is not null || !IsIndependentOrdinaryQuantityOwner(identity) ||
            snapshotPositions is null && lockedPositions is null))
            throw new SqlWriteDependencyException("Недоступны самостоятельные строки книги КП.");
        if(companyFamilyWorkbook && !IsIndependentCompanyQuantityOwner(identity))
            throw new SqlWriteDependencyException("Недоступен исходный владелец семьи КП.");
        var companyFreeFamily=knownChildren is not null && identity.CompanyId is null;
        var cmd=new SqlCommand(DirectCompanyQuantitySql(lockAbsence:lockedPositions is not null || position is not null && tx.IsolationLevel!=IsolationLevel.Snapshot,
            summaryOperands:summaryOperands,exactPosition:position is not null,knownChildrenCount:knownChildren?.Count??0,
            companyFreeFamily:companyFreeFamily,retainedRootPlan:retainedRootPlan.HasValue,snapshotPositionsCount:snapshotPositions?.Count??0,
            lockedPositionsCount:lockedPositions?.Count??0,standaloneWorkbook:standaloneWorkbook,workbookPlanFacts:workbookPlanFacts,
            companyFamilyWorkbook:companyFamilyWorkbook,summaryQuantity:summaryQuantity,summaryWork:summaryWork,
            confirmedSupplierRoots:confirmedSupplierRoots,positionWorkPrice:positionWorkPrice,
            sameSourceOnlyExtra:sameSourceOnlyExtra is not null),conn,tx);
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=identity.ObjectId;
        if(!companyFreeFamily && !standaloneWorkbook) cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=identity.CompanyId!.Value;
        if (summaryOperands) cmd.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = identity.ProtocolEpoch;
        if(position is long id) cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=id;
        if(retainedRootPlan is long plan) cmd.Parameters.Add("@retainedRootPlan",SqlDbType.BigInt).Value=plan;
        if(sameSourceOnlyExtra is not null)cmd.Parameters.Add("@sameQtyExtra",SqlDbType.NVarChar,-1).Value=sameSourceOnlyExtra;
        if(knownChildren is not null)
            for(var i=0;i<knownChildren.Count;i++) cmd.Parameters.Add("@child"+i,SqlDbType.BigInt).Value=knownChildren[i];
        if ((snapshotPositions ?? lockedPositions) is { } selected)
            for(var i=0;i<selected.Count;i++) cmd.Parameters.Add("@root"+i,SqlDbType.BigInt).Value=selected[i];
        return cmd;
    }

    // A terminal native supplier role and its unchanged captured owner must identify each
    // physical procurement. Procurement-backed roots cannot be in the quantity-only map.
    internal static IReadOnlyDictionary<long,long>? ConfirmedCompanySupplierRoots(SqlSectionIdentity owner,
        IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? native,
        IReadOnlySet<long>? priorQuantities)
    {
        if(native is not {Count:>0 and <=SqlProcurementFieldCommand.MaxOwnedPositions} || priorQuantities is null)return null;
        var keys=new Dictionary<long,long>(native.Count);
        var procurements=new HashSet<long>();
        foreach(var (before,after) in native)
            if(!before.IsStandaloneCompanySupplier(owner) || !after.IsStandaloneCompanySupplier(owner) ||
                !before.SameOwnership(after) || priorQuantities.Contains(before.PositionId) ||
                before.PositionId<=0 || before.ProcurementId<=0 || !procurements.Add(before.ProcurementId) ||
                !keys.TryAdd(before.PositionId,before.ProcurementId))return null;
        return keys;
    }

    // Keep every packet of one supplier transition in the same Snapshot. A
    // borrowed procurement or repeated position across packets rejects the entire ACK.
    internal static bool IndependentCompanyRowsCurrent(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<long> positions,CancellationToken token=default,IReadOnlyDictionary<long,long>? confirmedSupplierRoots=null)
    {
        if(!IsIndependentCompanyQuantityOwner(owner)) return false;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            var budget=new SqlFeedProjectionBudget();
            if(confirmedSupplierRoots is null || positions.Count<=SqlWriteQueueMode.MaxPendingCommands)
                return Read(positions,confirmedSupplierRoots);
            if(positions.Count>SqlProcurementFieldCommand.MaxOwnedPositions || confirmedSupplierRoots.Count!=positions.Count ||
                !positions.ToHashSet().SetEquals(confirmedSupplierRoots.Keys) ||
                confirmedSupplierRoots.Values.Distinct().Count()!=positions.Count)return false;
            foreach(var batch in positions.Chunk(SqlWriteQueueMode.MaxPendingCommands))
                if(!Read(batch,batch.ToDictionary(id=>id,id=>confirmedSupplierRoots[id])))return false;
            return true;

            bool Read(IReadOnlyList<long> ids,IReadOnlyDictionary<long,long>? roots)
            {
                token.ThrowIfCancellationRequested();
                using var cmd=CompanyQuantityCommand(conn,tx,owner,null,snapshotPositions:ids,confirmedSupplierRoots:roots is not null);
                return ReadExactIndependentCompanyRows(cmd,ids,token,budget,confirmedSupplierRoots:roots);
            }
        }
        catch(SqlWriteDependencyException) { return false; }
    }

    private static bool ReadExactIndependentCompanyRows(SqlCommand cmd,IReadOnlyList<long> positions,CancellationToken token,
        SqlFeedProjectionBudget? budget=null,IReadOnlyDictionary<long,SummaryPlanClearTarget>? planFacts=null,
        IReadOnlyDictionary<long,long>? confirmedSupplierRoots=null)
    {
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=cmd.ExecuteReader();
        return DecodeExactIndependentCompanyRows(reader,positions,token,budget,planFacts,confirmedSupplierRoots);
    }

    internal static bool DecodeExactIndependentCompanyRows(DbDataReader reader,IReadOnlyList<long> positions,
        CancellationToken token=default,SqlFeedProjectionBudget? budget=null,
        IReadOnlyDictionary<long,SummaryPlanClearTarget>? planFacts=null,IReadOnlyDictionary<long,long>? confirmedSupplierRoots=null)
    {
        var remaining=positions.ToHashSet();
        if(confirmedSupplierRoots is not null && (planFacts is not null || remaining.Count>SqlWriteQueueMode.MaxPendingCommands ||
            confirmedSupplierRoots.Count!=remaining.Count || confirmedSupplierRoots.Values.Distinct().Count()!=remaining.Count))return false;
        if (reader.FieldCount!=(confirmedSupplierRoots is not null?3:planFacts is null?2:8) || remaining.Count!=positions.Count || remaining.Count==0) return false;
        budget ??= new SqlFeedProjectionBudget();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id=SqlInteger.ReadInt64(reader,0);
            if(!remaining.Remove(id) || !IsOrdinaryQuantityRow(reader,budget)) return false;
            if(confirmedSupplierRoots is not null && (id<=0 || !confirmedSupplierRoots.TryGetValue(id,out var procurement) ||
                procurement<=0 || reader.IsDBNull(2) || SqlInteger.ReadInt64(reader,2)!=procurement))return false;
            if (planFacts is not null)
            {
                if (!planFacts.TryGetValue(id,out var target) || target.Row.Position!=id) return false;
                budget.Charge(reader,6); budget.Charge(reader,7);
                if (!MatchesSummaryPlanFact(reader,3,target) ||
                    target.SupplierProof is { } supplier &&
                    (reader.IsDBNull(2)?(long?)null:SqlInteger.ReadInt64(reader,2))!=supplier.CatalogId) return false;
            }
        }
        return remaining.Count==0 && !reader.NextResult();
    }

    // One protected range check per bounded set, not one provider call per
    // workbook row. Both before DML and after journal use the same absence
    // predicates as the existing independent company root writer.
    private static void RequireCompanySaleExchangeRows(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<long> positions) => RequireIndependentExchangeRows(conn,tx,owner,positions,standalone:false);

    private static void RequireIndependentExchangeRows(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<long> positions,bool standalone,CancellationToken token=default,bool snapshot=false,
        IReadOnlyList<SummaryPlanClearTarget>? planFacts=null)
    {
        if (!(standalone ? owner.CompanyId is null && IsIndependentOrdinaryQuantityOwner(owner) :
                IsIndependentCompanyQuantityOwner(owner)) || positions.Count is <1 or >SqlSummaryPriceExchange.MaxRows ||
            !ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=(snapshot ? IsolationLevel.Snapshot : IsolationLevel.ReadCommitted))
            throw new SqlWriteDependencyException("Не подтверждён состав цен КП.");
        var proof=planFacts?.ToDictionary(t=>t.Row.Position);
        if (proof is not null && (proof.Count!=positions.Count || !positions.All(proof.ContainsKey))) throw new SqlWriteDependencyException("Изменился состав закупок книги КП.");
        var budget=new SqlFeedProjectionBudget();
        foreach (var batch in positions.Chunk(SqlWriteQueueMode.MaxPendingCommands))
        {
            using var cmd=snapshot
                ? CompanyQuantityCommand(conn,tx,owner,null,snapshotPositions:batch,standaloneWorkbook:standalone,workbookPlanFacts:proof is not null)
                : CompanyQuantityCommand(conn,tx,owner,null,lockedPositions:batch,standaloneWorkbook:standalone,workbookPlanFacts:proof is not null);
            if (!ReadExactIndependentCompanyRows(cmd,batch,token,budget,proof))
                throw new SqlWriteDependencyException("Строка КП изменилась или получила зависимость. Цены не сохранены.");
        }
    }

    internal static bool IsOrdinaryQuantityRow(DbDataReader reader,SqlFeedProjectionBudget budget, int extra = 1)
    {
        budget.Charge(reader,extra);
        return IsOrdinaryQuantityExtra(reader.IsDBNull(extra)?null:reader.GetString(extra));
    }

    private static bool IsOrdinaryQuantityExtra(string? extra)
    {
        if(string.IsNullOrWhiteSpace(extra)) return true;
        try
        {
            using var json=JsonDocument.Parse(extra);
            return json.RootElement.ValueKind==JsonValueKind.Object &&
                (!json.RootElement.TryGetProperty("m2",out var area) || area.ValueKind==JsonValueKind.Null);
        }
        catch(JsonException) { return false; }
    }

    internal static IReadOnlySet<long>? ReadIndependentCompanyQuantities(SqlConnection conn,SqlTransaction tx,
        SqlSectionIdentity identity, SqlMaterialMarkupOriginal.SummarySelection? plans = null, CancellationToken token = default)
    {
        if(!IsIndependentCompanyQuantityOwner(identity)) return null;
        var ids=new HashSet<long>();
        var budget=new SqlFeedProjectionBudget();
        bool joined = plans?.Matches(tx, identity.ContractId) == true;
        if(joined) plans!.Reset();
        bool independentOperands = joined && plans!.IncludesIndependent;
        var found = joined ? new Dictionary<long, SqlMaterialMarkupOriginal>() : null;
        var operands = joined ? new SqlMaterialMarkupOriginal.OperandReader(identity.ContractId) : null;
        using var cmd=CompanyQuantityCommand(conn,tx,identity,null,independentOperands,
            summaryQuantity:independentOperands && plans!.IncludeQuantity,summaryWork:independentOperands && plans!.IncludeWork);
        if (joined) plans!.AppendPurchased(cmd);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        try
        {
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = SqlInteger.ReadInt64(reader, independentOperands ? 14 : 0);
                if (independentOperands && found is not null && plans!.Wanted.Contains(id))
                    try
                    {
                        if (!found.TryAdd(id, plans!.ReadIndependent(reader,id,operands!))) found = null;
                    }
                    catch (Exception ex) when (ex is SqlWriteDependencyException or OverflowException or FormatException or InvalidDataException)
                    { found = null; } // optional plan rejection must not revoke independent quantities
                if(!IsOrdinaryQuantityRow(reader,budget,independentOperands ? SqlMaterialMarkupOriginal.OperandColumns : 1)) continue;
                if(!ids.Add(id) || ids.Count>SqlPurchasePriceKeyCommand.MaxOwnedPositions)
                    return null;
            }
            if (joined)
                try
                {
                    if (!plans!.ReadPurchased(reader, found, operands!, token)) found = null;
                }
                catch (Exception ex) when (ex is SqlWriteDependencyException or OverflowException or FormatException or InvalidDataException)
                { found = null; } // do not revoke exact independent quantities for an optional plan
            if (reader.NextResult()) return null;
            token.ThrowIfCancellationRequested();
            plans?.Finish(found, identity.ProtocolEpoch, operands);
            return ids;
        }
        catch(SqlWriteDependencyException) { return null; } // optional admission does not revoke unrelated prices
    }

    internal static bool MatchesCompanyQuantities((SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)[] writes,
        SqlFinancialGraphOriginal current)
    {
        SqlFinancialGraphCommand? prior = null;
        foreach (var (command,receipt) in writes)
        {
            if (!command.directCompanyQuantity || command.inverse || command.estimateRootQuantity is null ||
                receipt.OperationId != command.Intent.OperationId || receipt.ClientSessionId != command.Intent.ClientSessionId ||
                receipt.RequestFingerprint != command.Intent.RequestFingerprint ||
                prior is not null && !ReferenceEquals(prior.expected,command.original.Graph)) return false;
            prior = command;
        }
        return prior is not null && SupportsDirectCompanyQuantities(current,writes.Select(w=>w.Command.estimateRootQuantity!.Value)) &&
            prior.MatchesReadback(current);
    }

    // One exact own literal receipt; the physical formula map is unchanged.
    // Shared by the sparse display probe and full-display graph fallback.
    internal SqlWriteAppliedChange? OwnLiteralCompanyQuantity(SqlWriteReceipt receipt,Guid session) =>
        directCompanyQuantity && estimateRootQuantity is long id ? OwnLiteralCompanyScalar(receipt,session,id,"qty") : null;

    internal SqlWriteAppliedChange? OwnLiteralCompanySale(SqlWriteReceipt receipt,Guid session) =>
        directCompanySale && receipt.Changes is [_,var sale]
            ? OwnLiteralCompanyScalar(receipt,session,sale.Target.Id,"price") : null;

    private SqlWriteAppliedChange? OwnLiteralCompanyScalar(SqlWriteReceipt receipt,Guid session,long id,string field,bool allowForwardNull=false)
    {
        if (session == Guid.Empty || Intent.ClientSessionId != session || receipt.ClientSessionId != session ||
            receipt.OperationId != Intent.OperationId || receipt.RequestFingerprint != Intent.RequestFingerprint ||
            receipt.GeneratedIdentity is not null || Intent.AtomicGroupId is not null ||
            receipt.Changes is not [var formula,var value] || Intent.Changes.Count != 2 ||
            formula.Target != new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas") || !formula.Before.Equals(formula.After) ||
            !NoFormula(formula.After,field) || value.Target != new SqlWriteTarget(SqlWriteEntity.Position,id,field) ||
            value.Before.Equals(value.After) || value.Before.Value is not (null or double) ||
            value.After.Value is not double && !((inverse || allowForwardNull) && value.After.Value is null)) return null;
        return value;

        static bool NoFormula(SqlWriteValue map,string field)
        {
            try { return SqlFormulaKeyEvidence.Read(map,field).Value is null; }
            catch (InvalidDataException) { return false; }
        }
    }

    // A confirmed literal company quantity or sale has already projected and verified
    // its complete terminal graph in the writer. Do not fetch it again if the
    // parent's exact old graph, own-only journal and current native row agree.
    // Formula-changing, linked/mixed effects still require the full reader.
    internal SqlFinancialGraphOriginal? AfterOwnCompanyQuantity(SqlFinancialGraphOriginal displayed,
        SqlEstimateIdentityOriginal native, SqlWriteFeedCursor floor, SqlWriteFeedPage page,
        SqlWriteReceipt receipt, Guid session, Func<long,bool> currentRoot, Func<bool> termsCurrent,SqlWriteValue? nativeSale=null)
    {
        var value=OwnLiteralCompanyQuantity(receipt,session) ?? (nativeSale is not null ? OwnLiteralCompanySale(receipt,session) : null);
        if (value is null || !MatchesOwnCompanyGraphOriginal(displayed) ||
            !SqlLinkedFinancialGraph.Same(original.Graph,displayed.Graph)) return null;
        return ConfirmOwnCompanyScalarGraph(displayed,native,floor,page,receipt,value,receipt.Changes[0].After,expected,currentRoot,termsCurrent,nativeSale);
    }

    private bool MatchesOwnCompanyGraphOriginal(SqlFinancialGraphOriginal displayed) =>
        displayed.Identity==original.Identity && displayed.FixtureNonce==FixtureNonce &&
        original.IndependentCompanyQuantities is not null &&
        (ReferenceEquals(displayed.IndependentCompanyQuantities,original.IndependentCompanyQuantities) ||
         displayed.IndependentCompanyQuantities?.SetEquals(original.IndependentCompanyQuantities)==true);

    // Materials/Summary prepare the next independent root from the previous
    // confirmed command's exact ExpectedGraph. Reuse that chain, not a second
    // projection or a synthetic graph from rounded display values.
    internal static SqlFinancialGraphOriginal? AfterOwnCompanyGraphQuantities(
        SqlFinancialGraphOriginal displayed,SqlEstimateIdentityOriginal native,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        (SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)[] writes,Guid session,Func<IReadOnlyList<long>,bool> currentRoots,Func<bool> termsCurrent)
    {
        if(writes.Length is <2 or >SqlWriteQueueMode.MaxPendingCommands || !page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true) ||
            !SqlLinkedFinancialGraph.Same(writes[0].Command.original.Graph,displayed.Graph)) return null;
        var terminal=writes[^1].Command.expected;
        if(!MatchesCompanyQuantities(writes,displayed with {Graph=terminal})) return null;
        var rows=new List<(SqlWriteAppliedChange Value,SqlWriteValue NativeMap,SqlWriteValue? NativeSale)>(writes.Length);
        foreach(var (command,receipt) in writes)
        {
            if(!command.MatchesOwnCompanyGraphOriginal(displayed) ||
                command.OwnLiteralCompanyQuantity(receipt,session) is not { } quantity ||
                rows.Any(r=>r.Value.Target.Id==quantity.Target.Id)) return null;
            rows.Add((quantity,receipt.Changes[0].After,null));
        }
        return ConfirmOwnCompanyScalarRows(displayed,native,floor,rows,terminal,currentRoots,termsCurrent);
    }

    // The identity writer owns the logical qty formula key, not the full
    // graph. Its exact old row and unchanged native map admit one graph delta;
    // the same point range, journal and dependent-term proof gates publication.
    internal static SqlFinancialGraphOriginal? AfterOwnIdentityCompanyQuantity(SqlEstimateIdentityCommand command,
        SqlEstimateIdentityOriginal before,SqlFinancialGraphOriginal displayed,SqlEstimateIdentityOriginal native,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteReceipt receipt,Guid session,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> verifiedReceipt,Func<long,bool> currentRoot,Func<bool> termsCurrent) =>
        AfterOwnIdentityCompanyQuantities(before,displayed,native,floor,page,[(command,receipt,verifiedReceipt)],session,ids=>ids.All(currentRoot),termsCurrent);

    internal static SqlFinancialGraphOriginal? AfterOwnIdentityCompanyQuantities(
        SqlEstimateIdentityOriginal before,SqlFinancialGraphOriginal displayed,SqlEstimateIdentityOriginal native,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Verified)> writes,
        Guid session,Func<IReadOnlyList<long>,bool> currentRoots,Func<bool> termsCurrent)
    {
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || displayed.Identity!=before.Owner || displayed.FixtureNonce!=before.Nonce ||
            !page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:writes.Count>1)) return null;
        var changes=new List<SqlWriteChange>(writes.Count);
        var rows=new List<(SqlWriteAppliedChange Value,SqlWriteValue NativeMap,SqlWriteValue? NativeSale)>(writes.Count);
        foreach(var (command,receipt,verified) in writes)
        {
            if(writes.Count>1 && command.ForwardQuantityInput is null ||
                verified.Count!=receipt.Changes.Count || !receipt.Changes.All(c=>verified.TryGetValue(c.Target,out var value) && value.Equals(c.After)) ||
                command.OwnLiteralCompanyQuantity(receipt,session,before) is not { } quantity ||
                changes.Any(c=>c.Target==quantity.Target) ||
                !native.Rows.TryGetValue(quantity.Target.Id,out var row) || !before.MatchesOwnCompanyQuantity(native.Nonce,native.Owner,row,quantity) ||
                !displayed.Graph.Cells.TryGetValue(quantity.Target,out var preimage) || !preimage.Equals(quantity.Before) ||
                !displayed.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,quantity.Target.Id,"formulas"),out var map) ||
                !map.Equals(before.Rows[quantity.Target.Id].Formulas)) return null;
            changes.Add(new(quantity.Target,quantity.Before,quantity.After));
            rows.Add((quantity,map,null));
        }
        if(!SupportsDirectCompanyQuantities(displayed,changes.Select(c=>c.Target.Id))) return null;
        var terminal=SqlLinkedFinancialGraph.Project(displayed.Graph,changes,true,false,[]);
        return ConfirmOwnCompanyScalarRows(displayed,native,floor,rows,terminal,currentRoots,termsCurrent);
    }

    private static SqlFinancialGraphOriginal? ConfirmOwnCompanyScalarGraph(SqlFinancialGraphOriginal displayed,
        SqlEstimateIdentityOriginal native,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteReceipt receipt,
        SqlWriteAppliedChange value,SqlWriteValue nativeMap,SqlLinkedFinancialGraph.Snapshot terminal,
        Func<long,bool> currentRoot,Func<bool> termsCurrent,SqlWriteValue? nativeSale=null) =>
        page.ProvesCellWrites(floor,[receipt]) ?
            ConfirmOwnCompanyScalarRows(displayed,native,floor,[(value,nativeMap,nativeSale)],terminal,ids=>ids.All(currentRoot),termsCurrent) : null;

    private static SqlFinancialGraphOriginal? ConfirmOwnCompanyScalarRows(SqlFinancialGraphOriginal displayed,
        SqlEstimateIdentityOriginal native,SqlWriteFeedCursor floor,
        IReadOnlyList<(SqlWriteAppliedChange Value,SqlWriteValue NativeMap,SqlWriteValue? NativePrice)> rows,
        SqlLinkedFinancialGraph.Snapshot terminal,Func<IReadOnlyList<long>,bool>? currentRoots,Func<bool> termsCurrent,
        SqlMaterialMarkupOriginal? planned=null)
    {
        var ids=rows.Select(r=>r.Value.Target.Id).ToArray();
        if (!displayed.EstimateCells || displayed.SummaryLink is not null || !native.EstimateCells || native.Nonce!=displayed.FixtureNonce ||
            native.Owner!=displayed.Identity || floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch) return null;
        // A purchased plan carries a different native proof: it must own the
        // exact existing procurement row and NULL fact, not prove its absence.
        if (planned is null ? !SupportsDirectCompanyQuantities(displayed,ids) :
            rows.Count!=1 || rows[0].Value.Target.Field!="purchase_price" || planned.PositionId!=ids[0] ||
            !SupportsMaterialsPlannedPurchase(displayed with {Graph=terminal},planned) ||
            !terminal.Cells.TryGetValue(new(SqlWriteEntity.Position,ids[0],"price"),out var sale) || !sale.Equals(planned.Sale.Price)) return null;
        foreach(var (value,nativeMap,nativePrice) in rows)
        {
            var id=value.Target.Id;
            if (!native.Rows.TryGetValue(id,out var row) || native.HasChildren(id) || row is not { Parent:null,StageSource:null,Outside:false } ||
                (value.Target.Field is "price" or "purchase_price" ? nativePrice is null || !nativePrice.Equals(value.After) || !Matches("qty",row.Quantity) :
                    value.Target.Field!="qty" || !row.Quantity.Equals(value.After)) || !row.Formulas.Equals(nativeMap) ||
                !terminal.Cells.TryGetValue(value.Target,out var post) || !post.Equals(value.After) ||
                !Matches("formulas",nativeMap) || !Matches("system_id",SqlWriteValue.From(row.System)) || !Matches("name",row.Name) || !Matches("unit",row.Unit)) return null;
            bool Matches(string field,SqlWriteValue value) => terminal.Cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var cell) && cell.Equals(value);
        }
        if(!SqlLinkedFinancialGraph.OwnLeafTermsCurrent(displayed.Graph,displayed.Identity,termsCurrent) ||
            planned is null && currentRoots?.Invoke(ids)!=true) return null;
        // Same immutable membership: only native quantities or one price
        // changed, not an owner, procurement, dependency, or area/formula witness.
        return displayed with { Graph=terminal };
    }

    internal static bool SupportsDirectCompanyQuantity(SqlFinancialGraphOriginal o,long position) =>
        SupportsDirectCompanyQuantities(o,[position]);

    internal static bool SupportsDirectCompanyQuantities(SqlFinancialGraphOriginal o,IEnumerable<long> positions)
    {
        var ids=positions.ToHashSet();
        return o.IndependentCompanyQuantities is not null && ids.IsSubsetOf(o.IndependentCompanyQuantities) &&
            SupportsCompanyGraphRoots(o,ids);
    }

    internal static bool SupportsMixedCompanyRows(SqlFinancialGraphOriginal o,IReadOnlyList<SqlSummaryPriceExchange.Row> rows) =>
        o.IndependentCompanyQuantities is { } proven &&
        rows.All(r=>SqlSummaryPriceExchange.MixedPlanFactMatches(o,r) && (r.ProcurementId is null)==proven.Contains(r.Id)) &&
        SupportsCompanyGraphRoots(o,rows.Select(r=>r.Id).ToHashSet());

    private static bool SupportsCompanyGraphRoots(SqlFinancialGraphOriginal o,IReadOnlySet<long> ids)
    {
        if(ids.Count==0 || !IsIndependentCompanyQuantityOwner(o.Identity) || o.Graph.OwnerId!=o.Identity.ContractId) return false;
        foreach(long position in ids)
        {
            bool Is(string field,object? value)=>o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,field),out var cell) &&
                cell.MatchesNative(value);
            if(position<=0 || !Is("parent_id",null) || !Is("stage_src",null) || !Is("out_of_kp",false) ||
                !o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"system_id"),out var system) ||
                system.Value is not long id || id<=0 ||
                !o.Graph.Cells.TryGetValue(new(SqlWriteEntity.System,id,"contract_id"),out var owner) ||
                !owner.MatchesNative(o.Identity.ContractId)) return false;
        }
        return !o.Graph.Cells.Any(p=>(p.Key.Entity,p.Key.Field) is
                (SqlWriteEntity.Contract,"stage_of") && p.Value.MatchesNative(o.Identity.ContractId) ||
                ((p.Key.Entity,p.Key.Field) is (SqlWriteEntity.Position,"parent_id" or "stage_src") or
                    (SqlWriteEntity.ActLine,"position_id")) && p.Value.Value is long id && ids.Contains(id));
    }

    internal static SqlFinancialGraphCommand CreateDirectCompanyQuantity(SqlFinancialGraphOriginal o,long position,
        string input,Guid operation,Guid session)
    {
        if(string.IsNullOrWhiteSpace(input)) throw new ArgumentException("Количество не может быть пустым.",nameof(input));
        if(!SupportsDirectCompanyQuantity(o,position))
            throw new SqlWriteDependencyException("Недоступно количество самостоятельной строки КП.");
        return CreateGraphRootQuantity(o,position,input,operation,session,
            (conn,tx)=>RequireIndependentCompanyRow(conn,tx,o.Identity,position));
    }

    // The addressed financial writer needs the identical owner projection,
    // locked native absence proof and raw operands before DML and after the
    // journal. Preserve their order inside one command, with the point read
    // sharing parameters and transaction rather than issuing three RPCs.
    internal static string AddressedFinancialRootProofSql(string guard,bool estimateCells,bool includeQuantity,bool includeWork=false,bool includeWorkPrice=false,
        bool retailPrice=false) =>
        (estimateCells && !retailPrice ? SqlSectionOrderOriginal.EstimateCellIdentitySql : SqlFinancialGraphOriginal.IdentitySql) +
        "\nIF @@ROWCOUNT <> 1 RETURN;\n" + guard +
        "\nIF @@ROWCOUNT <> 1 RETURN;\n" + SqlMaterialMarkupOriginal.PointOperandSql(includeQuantity,includeWork,includeWorkPrice);

    private static SqlMaterialMarkupOriginal RequireAddressedFinancialRootCurrent(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal basis,long position,long? procurement,bool includeQuantity,bool includeWork=false,bool includeWorkPrice=false,
        bool retailPrice=false,string? sameSourceOnlyExtra=null)
    {
        var owner=basis.Identity;
        if(!IsIndependentCompanyQuantityOwner(owner) || basis.SummaryLink is not null || position<=0 || procurement is <=0 ||
            !ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted)
            throw InvalidRoot();
        if(sameSourceOnlyExtra is not null && (basis.EstimateCells || !includeQuantity || includeWork || includeWorkPrice || retailPrice ||
            procurement is not >0))throw InvalidRoot();
        using var cmd=CompanyQuantityCommand(conn,tx,owner,position,retainedRootPlan:procurement,positionWorkPrice:includeWorkPrice,
            sameSourceOnlyExtra:sameSourceOnlyExtra);
        // The addressed retail writer already pins this exact ordinary root's
        // membership and every incoming range. Use the same native owner
        // projection as Materials, not the КП-wide structural graph scans.
        cmd.CommandText=AddressedFinancialRootProofSql(cmd.CommandText,basis.EstimateCells,includeQuantity,includeWork,includeWorkPrice,retailPrice);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=owner.ContractId;
        using var reader=cmd.ExecuteReader();
        if(SqlSectionIdentity.ReadOwned(reader,owner.ContractId,default)!=owner || !reader.NextResult())
            throw InvalidRoot();
        RequireIndependentCompanyRow(reader,position,sameSourceOnlyExtra:sameSourceOnlyExtra);
        if(!reader.NextResult())throw InvalidRoot();
        var actual=SqlMaterialMarkupOriginal.DecodePointOperand(reader,owner.ContractId,position,includeQuantity,includeWork,includeWorkPrice);
        if(reader.NextResult())throw InvalidRoot();
        return actual;
    }

    // The existing company quantity range also proves an independent root for
    // kind-changing name edits. Repeat under the writer's locks and on readback.
    // The knownChildren exception is only for a caller proving the entire
    // native family (including incoming ranges) in this same transaction;
    // quantity and every other root-only caller retain the old empty range
    // and positive native company requirement. A proven family without a
    // company must match SQL NULL, never an omitted company condition.
    internal static void RequireIndependentCompanyRow(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        long position,CancellationToken token=default,IReadOnlyList<long>? knownChildren=null,long? retainedRootPlan=null)
    {
        var companyFreeFamily=knownChildren is not null && owner.CompanyId is null && IsIndependentOrdinaryQuantityOwner(owner);
        if((!IsIndependentCompanyQuantityOwner(owner) && !companyFreeFamily) || position<=0)
            throw new SqlWriteDependencyException("Недоступна самостоятельная строка КП.");
        using var cmd=CompanyQuantityCommand(conn,tx,owner,position,knownChildren:knownChildren,retainedRootPlan:retainedRootPlan);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=cmd.ExecuteReader();
        RequireIndependentCompanyRow(reader,position,terminal:true);
    }

    // The SQL predicate provides byte/length CAS; the very same locked
    // result also independently compares the provider's raw string.
    internal static bool SameSourceQuantityRawEquals(string expected,string? actual)=>
        string.Equals(expected,actual,StringComparison.Ordinal);

    private static void RequireIndependentCompanyRow(DbDataReader reader,long position,bool terminal=false,string? sameSourceOnlyExtra=null)
    {
        if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=position ||
            !IsOrdinaryQuantityRow(reader,new SqlFeedProjectionBudget()) ||
            sameSourceOnlyExtra is not null && (reader.FieldCount!=2 || reader.IsDBNull(1) ||
                !SameSourceQuantityRawEquals(sameSourceOnlyExtra,reader.GetString(1))) ||
            reader.Read() || terminal && reader.NextResult())
            throw new SqlWriteDependencyException("Строка КП изменилась или получила зависимость.");
    }
}
