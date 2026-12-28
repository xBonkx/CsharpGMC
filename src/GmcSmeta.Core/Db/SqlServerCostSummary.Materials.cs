using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Строка вкладки «Материалы» (cost_view._pos_item): верхняя позиция или её комплектующее.</summary>
public sealed record CostMaterialsPosition(
    long Id, long SystemId, long? ParentId, string Name, string Unit, decimal Qty,
    decimal Price, decimal? Plan, decimal? Fact, string Supplier,
    string CostColor, string CostNote, bool Work)
{
    /// <summary>Закупочная за единицу: факт по счёту, иначе плановый закуп (Position.cost_unit).</summary>
    public decimal? UnitCost => SqlServerCostSummary.EffectiveUnitCost(Fact, Plan);
    public bool IsAreaSummary { get; init; }
    internal long? NativeProcurementId { get; init; }

    private NativeSaleOperands<CostMaterialsPosition> _native;
    private NativeRowOperands<CostMaterialsPosition,NativeCostInputs> _nativeCosts;
    internal Totals.NativeClientValues? NativeReadValues=>_native.For(this);
    // Components participate in exact readback, not in ordinary root sale admission.
    internal Totals.NativeClientValues? NativeSaleValues=>ParentId is null && !Work && !IsAreaSummary ? NativeReadValues : null;
    internal (double Qty,double Price)? NativeSaleInputs=>NativeSaleValues?.SalePair;
    internal NativeCostInputs? NativeCostValues=>_nativeCosts.For(this);
    internal bool SameNativeSaleInputs(CostMaterialsPosition other)=>NativeReadValues==other.NativeReadValues;
    internal bool SameNativeInputs(CostMaterialsPosition other)=>NativeReadValues==other.NativeReadValues && NativeCostValues==other.NativeCostValues;

    // Called only for a newly constructed row after the actual owned
    // terminal graph and its retained predecessor were proved.
    internal CostMaterialsPosition? ConfirmSaleReadback(CostMaterialsPosition original,
        Totals.NativeClientValues before,Totals.NativeClientValues after,SqlWriteAppliedChange? confirmedPlan=null,
        (SqlWriteValue Before,SqlWriteValue After)? confirmedRootPlans=null,SqlWriteValue? confirmedRootFact=null)
    {
        if(Id!=original.Id || SystemId!=original.SystemId || ParentId is not null || original.ParentId is not null ||
            Work || original.Work || IsAreaSummary || original.IsAreaSummary || NativeSaleValues is not null ||
            original._native.AfterConfirmed(original,this,before,after,Qty,Price) is not {} native) return null;
        // The addressed root series proves both plan operands even for a sale
        // or quantity change. The earlier single-plan path is still valid.
        if(confirmedRootPlans is null && confirmedPlan is {} plan &&
            (plan.Target!=new SqlWriteTarget(SqlWriteEntity.Position,Id,"purchase_price") || before!=after))return null;
        var pair=confirmedRootPlans ?? (confirmedPlan is {} single ? (single.Before,single.After) : null);
        if(pair is {} plans && original.NativeCostValues is {} costs)
        {
            var nativeFact=confirmedRootFact??SqlWriteValue.From(null);
            if(Name!=original.Name || Unit!=original.Unit || NativeProcurementId!=original.NativeProcurementId ||
                Supplier!=original.Supplier || Fact!=original.Fact || Fact!=SqlMaterialMarkupOriginal.SummaryPlanDisplay(nativeFact) ||
                !costs.MatchesBefore("cost_price",nativeFact) || !costs.MatchesBefore("purchase_price",plans.Before) ||
                !Totals.NativeClientValues.Bits(plans.After.Value,out var bits) ||
                original.Plan!=SqlMaterialMarkupOriginal.SummaryPlanDisplay(plans.Before) ||
                Plan!=SqlMaterialMarkupOriginal.SummaryPlanDisplay(plans.After))
            {
                // Optional group evidence must not invalidate an otherwise
                // confirmed addressed scalar publication.
                if(confirmedRootPlans is null)return null;
            }
            else _nativeCosts=new(this,costs with {Plan=bits});
        }
        _native=native;
        return this;
    }

    // Actual typed procurement ACK only. A preview clone cannot attest its
    // raw operands; the retained row and unchanged native graph must agree.
    internal CostMaterialsPosition? ConfirmProcurementReadback(SqlProcurementFieldOriginal before,
        SqlProcurementFieldOriginal after,Totals.NativeClientValues sale,SqlWriteValue nativePlan)
    {
        static decimal? Amount(SqlWriteValue v)=>v.Value is double d?Money.FromDouble(d):null;
        if(!before.SameOwnership(after) || before.PositionId!=Id || before.ProcurementId!=NativeProcurementId ||
            before.Identity.SystemId!=SystemId || before.NativeParentId!=ParentId || Work || IsAreaSummary ||
            !before.Identity.Name.MatchesNative(Name) || !before.Identity.Unit.MatchesNative(Unit) ||
            NativeReadValues!=sale || !sale.MatchesSaleDisplay(Qty,Price) || NativeCostValues is not {SupplierKnown:true} costs ||
            !costs.MatchesBefore("purchase_price",nativePlan) || Plan!=Amount(nativePlan))return null;
        CostMaterialsPosition next;NativeCostInputs updated;
        if(before.Field==SqlProcurementField.FactCost)
        {
            if(!costs.MatchesBefore("cost_price",before.Value) || Fact!=Amount(before.Value) ||
                !Totals.NativeClientValues.Bits(after.Value.Value,out var bits))return null;
            next=this with {Fact=Amount(after.Value)};updated=costs with {Fact=bits};
        }
        else if(before.Field==SqlProcurementField.Supplier)
        {
            if(!before.Value.MatchesNative(costs.SupplierId) || Supplier!=(before.SupplierName??""))return null;
            next=this with {Supplier=after.SupplierName??""};updated=costs with {SupplierId=(long?)after.Value.Value};
        }
        else return null;
        next._native=_native.Rebind(this,next);
        next._nativeCosts=new(next,updated);
        return next;
    }

    // Exact clean procurement INSERT/delete owned by the generated-ID receipt.
    internal CostMaterialsPosition? ConfirmSupplierCreationReadback(SqlMaterialSupplierAbsence absence,
        SqlMaterialSupplierCreateCommand.CreatedProof proof,bool delete,Totals.NativeClientValues sale,SqlWriteValue nativePlan)
    {
        if(absence.PositionId!=Id || absence.SystemId!=SystemId || absence.ParentId!=ParentId ||
            absence.Name!=Name || absence.Unit!=Unit || absence.Locked || absence.OrdinaryRootForm is null || Work || IsAreaSummary ||
            proof.Id<=0 || proof.Supplier.Id<=0 || Fact is not null || NativeReadValues!=sale || !sale.MatchesSaleDisplay(Qty,Price) ||
            NativeCostValues is not {SupplierKnown:true} costs || !costs.MatchesBefore("purchase_price",nativePlan) ||
            !costs.MatchesBefore("cost_price",SqlWriteValue.From(null)) || Plan!=(nativePlan.Value is double raw?Money.FromDouble(raw):null) ||
            (delete ? NativeProcurementId!=proof.Id || costs.SupplierId!=proof.Supplier.Id || Supplier!=proof.Supplier.Name :
                NativeProcurementId is not null || costs.SupplierId is not null || Supplier.Length!=0))return null;
        var next=this with {NativeProcurementId=delete?null:proof.Id,Supplier=delete?"":proof.Supplier.Name};
        next._native=_native.Rebind(this,next);
        next._nativeCosts=new(next,costs with {SupplierId=delete?null:proof.Supplier.Id});
        return next;
    }

    // The shared own-only label receipt already proved the exact native
    // identity and unchanged financial operands. Retain the reader's raw
    // price/cost witnesses on the newly published DTO, not on a preview.
    internal CostMaterialsPosition? ConfirmLabelReadback(SqlEstimateIdentityOriginal.Row before,
        SqlEstimateIdentityOriginal.Row terminal,SqlMaterialMarkupOriginal operand)
    {
        if(Id!=before.Id || Id!=terminal.Id || SystemId!=before.System || SystemId!=terminal.System ||
            ParentId is not null || before.Parent is not null || terminal.Parent is not null || Work || IsAreaSummary ||
            Name!=(before.Name.Value as string??"") || Unit!=(before.Unit.Value as string??"") ||
            EstimateStatistics.IsWorkName(terminal.Name.Value as string??"") || NativeProcurementId!=operand.ProcurementId ||
            NativeReadValues is not {} native || operand.Quantity is not {} qty ||
            !native.MatchesSaleBefore("qty",qty) || !native.MatchesSaleBefore("price",operand.Sale.Price) ||
            !native.MatchesSaleDisplay(Qty,Price) || NativeCostValues is not {SupplierKnown:true} costs ||
            !costs.MatchesBefore("purchase_price",operand.Plan.Price) || !costs.MatchesBefore("cost_price",operand.Fact) ||
            Plan!=SqlMaterialMarkupOriginal.SummaryPlanDisplay(operand.Plan.Price) ||
            Fact!=SqlMaterialMarkupOriginal.SummaryPlanDisplay(operand.Fact))return null;
        var next=this with {Name=terminal.Name.Value as string??"",Unit=terminal.Unit.Value as string??""};
        next._native=_native.Rebind(this,next);
        next._nativeCosts=_nativeCosts.Rebind(this,next);
        return next;
    }

    // Called only during construction, before the row can leave the decoder.
    internal CostMaterialsPosition CaptureNativeSaleInputs(object? qty,object? price)
    {
        if(!_native.Captured) _native=NativeSaleOperands<CostMaterialsPosition>.Capture(this,qty,price);
        return this;
    }
    internal CostMaterialsPosition CaptureNativeCostInputs(object? plan,object? fact,bool supplierKnown,long? supplierId)
    {
        if(!_nativeCosts.Captured && NativeCostInputs.Read(plan,null,null,fact,supplierKnown,supplierId) is {} values)
            _nativeCosts=new(this,values);
        return this;
    }

}

/// <summary>Данные вкладки «Материалы» КП (cost_view.load): системы в порядке КП, все строки, транспорт.</summary>
public sealed record CostMaterialsData(
    IReadOnlyList<(long Id, string Name, bool IsSub, long? ParentId)> Systems,
    IReadOnlyList<CostMaterialsPosition> Positions,
    decimal TransportAmount, decimal? TransportCost, bool Locked)
{
    public string TransportNoteJson { get; init; } = "";

    // Captured with the existing Materials header, before the first display.
    // A real but ambiguous/unavailable rule is not an absent rule. Null
    // NativeRowRounding is reserved for older/synthetic display DTOs.
    internal MaterialRowRounding? NativeRowRounding { get; init; }
    internal TagRules.RoundRowsDecision? RowRounding => NativeRowRounding?.Decision;
    internal bool MatchesRowRounding(EstimateDocument estimate) =>
        NativeRowRounding is null || NativeRowRounding is { Decision: {} decision } native &&
        native.Form == estimate.Form && estimate.RowRounding == decision && estimate.RoundRows == decision.Effective;

    internal sealed record MaterialRowRounding(string Form, TagRules.RoundRowsDecision? Decision)
    {
        internal static MaterialRowRounding Read(string? form, string? key, string? rules, bool oversized = false)
        {
            // TagRules is ordinal and ignores the empty form, unlike the
            // SQL join's default collation. A namesake is not the rule.
            form ??= "";
            if (form.Length == 0 || !string.Equals(form,key,StringComparison.Ordinal))
                return new(form, default(TagRules.RoundRowsDecision));
            return new(form, oversized ? null : TagRules.ParseRoundRows(rules));
        }
    }

    // Late native evidence only. The early grid and this data stay immutable;
    // no formatted value, grouping, aggregate or write admission consults the proof.
    internal OrdinarySalePublication<CostMaterialsPosition>? CaptureOrdinarySales(long contractId, SqlWriteFeedCursor cursor,
        Func<long, long, object?, object?, OrdinarySaleEvidence?> capture, CancellationToken token = default) =>
        CaptureOrdinarySalesCore(contractId,cursor,(row,qty,price)=>capture(row.SystemId,row.Id,qty,price),token);

    // Prior targets have exact confirmed replacements. Other projected rows
    // must carry their own old reference. Reuse the prepared projection index
    // for uniqueness instead of building a second full index of the old rows.
    internal OrdinarySalePublication<CostMaterialsPosition>? RebindProcurementOrdinarySales(long contractId,SqlWriteFeedCursor cursor,
        CostMaterialsData previous,SqlWriteFeedCursor floor,OrdinarySalePublication<CostMaterialsPosition> publication,
        IReadOnlyDictionary<long,CostMaterialsPosition> priorTargets,IReadOnlyDictionary<long,CostMaterialsPosition> preparedRows,
        CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        if(!cursor.IsCompletedContinuationOf(floor) || previous.Positions.Count!=Positions.Count ||
            preparedRows.Count!=Positions.Count)return null;
        var invalid=false;
        var result=CaptureOrdinarySalesCore(contractId,cursor,(row,_,_)=>
        {
            if(!preparedRows.TryGetValue(row.Id,out var current) || !ReferenceEquals(current,row))
            { invalid=true;return null; }
            return publication.For(previous,floor,priorTargets.GetValueOrDefault(row.Id,row));
        },token);
        return invalid?null:result;
    }

    private OrdinarySalePublication<CostMaterialsPosition>? CaptureOrdinarySalesCore(long contractId,SqlWriteFeedCursor cursor,
        Func<CostMaterialsPosition,double,double,OrdinarySaleEvidence?> capture,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (contractId <= 0 || cursor.IsPartial || Locked) return null;
        IEnumerable<(CostMaterialsPosition, OrdinarySaleEvidence)> Proofs()
        {
            foreach (var row in Positions)
            {
                token.ThrowIfCancellationRequested();
                if (row.NativeSaleInputs is not { } pair || row.ParentId is not null || row.Work || row.IsAreaSummary) continue;
                var proof = capture(row, pair.Qty, pair.Price);
                if (proof is not null && proof.MatchesRaw(contractId, row.SystemId, row.Id, pair.Qty, pair.Price) &&
                    Money.FromDouble(pair.Qty) == row.Qty && Money.FromDouble(pair.Price) == row.Price)
                    yield return (row, proof);
            }
        }
        var result = new OrdinarySalePublication<CostMaterialsPosition>(this, cursor, Proofs());
        token.ThrowIfCancellationRequested();
        return result;
    }

}

internal sealed record MaterialsExportOwner(int ContractId, int ObjectId, string ObjectName,
    string Kind, string Number, string Date, string Name, long? StageOf, bool StageRest,
    long? BaseContractId, long? CompanyId, long? AgreementId, string KpArchivedOn)
{
    internal static MaterialsExportOwner FromDisplayed(DocRow document, string objectName) =>
        new(document.Id, document.ObjectId, objectName, document.Kind, document.Number, document.Date,
            document.Name, document.StageOf, document.StageRest, document.BaseContractId, document.CompanyId,
            document.LegalIdentity?.AgreementId, document.KpArchivedOn);
}

internal sealed record MaterialsExportSnapshot(CostMaterialsData Data, MaterialsExportOwner Owner)
{
    // These are the exact ordered source values used by the existing grouping,
    // filters, sort and cell formatter (not formatted strings or money totals).
    // Transport articles and the edit lock are never included in the workbook.
    internal bool SameWorkbookInputs(MaterialsExportSnapshot fresh, CancellationToken token) =>
        Owner == fresh.Owner && CostReadbackEquality.Ordered(Data.Systems, fresh.Data.Systems, token) &&
        CostReadbackEquality.Ordered(Data.Positions, fresh.Data.Positions, token);
}

public static partial class SqlServerCostSummary
{
    private const string MaterialsRuleColumns = ",c.form,t.[key]," +
        "CASE WHEN DATALENGTH(t.rules)<=32000 THEN t.rules END," +
        "CASE WHEN DATALENGTH(t.rules)>32000 THEN 1 ELSE 0 END";
    private const string MaterialsRuleJoin = " LEFT JOIN dbo.tags t ON t.[key]=c.form";
    private const string MaterialsArticlesReadSql =
        "SELECT transport_amount, transport_cost, transport_note, locked" + MaterialsRuleColumns +
        " FROM dbo.contracts c" + MaterialsRuleJoin + " WHERE c.id=@id;";
    // Export needs the exact title source and owner. Read these on the same
    // existing final result, not a second header query or the full estimate.
    internal const string MaterialsExportArticlesReadSql =
        "SELECT c.transport_amount,c.transport_cost,c.transport_note,c.locked,c.id,c.object_id,o.name," +
        "c.kind,c.number,c.[date],c.name,c.stage_of,c.stage_rest,c.base_contract_id,c.company_id,c.agreement_id," +
        "(SELECT CONVERT(nvarchar(32),m.[value]) FROM dbo.meta m WHERE m.[key]=" +
        "N'gmc_kp_archived:' + CONVERT(nvarchar(32),c.id))" + MaterialsRuleColumns +
        " FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id" + MaterialsRuleJoin + " WHERE c.id=@id;";

    internal const string MaterialsReadBatchSql =
        "SELECT id, name, parent_id FROM dbo.systems WHERE contract_id=@id ORDER BY [order], id;" +
        "SELECT p.id, p.system_id, p.parent_id, p.name, p.unit, p.qty, p.price, p.purchase_price, " +
        "pr.cost_price, sup.name, p.cost_color, p.cost_note, p.extra_json " +
        "FROM dbo.positions p " +
        "JOIN dbo.systems sy ON sy.id=p.system_id " +
        "LEFT JOIN dbo.procurement pr ON pr.position_id=p.id " +
        "LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id " +
        "WHERE sy.contract_id=@id AND ISNULL(p.out_of_kp,0)=0 " +
        "ORDER BY sy.[order], sy.id, p.[order], p.id;" + MaterialsArticlesReadSql;

    /// <summary>
    /// Загрузка «Материалов» (cost_view.load + B.preload_contract): системы с подразделами,
    /// все верхние строки и комплектующие (вне КП пропущены), закуп (факт/план), поставщик,
    /// цвет строки, пометки, транспорт договора. Один SQL-пакет, три набора результатов.
    /// </summary>
    public static CostMaterialsData MaterialsData(string connectionString, int contractId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return MaterialsData(conn, contractId);
    }

    /// <summary>Read on the caller's guarded connection without another login.
    /// Legacy callers fence the complete snapshot with the SQL revision.</summary>
    public static CostMaterialsData MaterialsData(SqlConnection conn, int contractId,
        CancellationToken token = default) => MaterialsDataCore(conn, null, contractId, out _, token);

    // Owned S-01 callers share the exact Snapshot and feed cursor with the
    // editable originals; no separate connection or legacy revision read.
    internal static CostMaterialsData MaterialsDataInSnapshot(SqlConnection conn, SqlTransaction tx,
        int contractId, CancellationToken token = default, bool captureProcurementIdentity = false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        return MaterialsDataCore(conn, tx, contractId, out _, token, captureProcurementIdentity);
    }

    internal static MaterialsExportSnapshot ReadMaterialsExportInSnapshot(SqlConnection conn, SqlTransaction tx,
        int contractId, CancellationToken token, bool captureProcurementIdentity)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var materials = MaterialsDataCore(conn, tx, contractId, out var owner, token, captureProcurementIdentity,
            captureExportOwner: true);
        if (owner?.ContractId != contractId)
            throw new SqlWriteDependencyException("Не подтверждён документ экспорта материалов.");
        return new(materials, owner);
    }

    private static CostMaterialsData MaterialsDataCore(SqlConnection conn, SqlTransaction? tx,
        int contractId, out MaterialsExportOwner? exportOwner, CancellationToken token,
        bool captureProcurementIdentity = false, bool captureExportOwner = false)
    {
        exportOwner = null;
        token.ThrowIfCancellationRequested();
        // The supplier editor needs the exact existing procurement identity;
        // add it to the already joined row, not a separate existence query.
        var sql = captureProcurementIdentity ? MaterialsReadBatchSql.Replace(
            "p.cost_note, p.extra_json ", "p.cost_note, p.extra_json, pr.id, pr.supplier_id ", StringComparison.Ordinal) : MaterialsReadBatchSql;
        if (captureExportOwner)
            sql = sql.Replace(MaterialsArticlesReadSql, MaterialsExportArticlesReadSql, StringComparison.Ordinal);
        using var read = new SqlCommand(sql, conn, tx);
        read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var cancellation = SqlReadCancellation.Register(read, token);
        using var r = SqlReadCancellation.ExecuteReader(read, token);
        void Next()
        {
            token.ThrowIfCancellationRequested();
            var hasNext = r.NextResult();
            token.ThrowIfCancellationRequested();
            if (!hasNext) throw new InvalidOperationException("Неполный пакет материалов SQL Server.");
        }

        var systems = new List<(long Id, string Name, bool IsSub, long? ParentId)>();
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                systems.Add((
                    SqlInteger.ReadInt64(r, 0),
                    r.IsDBNull(1) ? "" : r.GetString(1),
                    !r.IsDBNull(2),
                    r.IsDBNull(2) ? null : SqlInteger.ReadInt64(r, 2)));
            }
        }

        var positions = new List<CostMaterialsPosition>();
        Next();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            positions.Add(ReadMaterialsPosition(r, BatchPositionOrdinals, captureProcurementIdentity));
        }

        decimal transportAmount = 0m;
        decimal? transportCost = null;
        bool locked = false;
        string noteJson = "";
        var rowRounding = new CostMaterialsData.MaterialRowRounding("",null);
        bool duplicateHeader = false;
        Next();
        {
            if (r.Read())
            {
                transportAmount = r.IsDBNull(0)
                    ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(0), CultureInfo.InvariantCulture));
                transportCost = r.IsDBNull(1)
                    ? null : Money.FromDouble(Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture));
                noteJson = r.IsDBNull(2) ? "" : r.GetString(2);
                locked = !r.IsDBNull(3) && SqlFlag.Read(r, 3);
                if (captureExportOwner) exportOwner = ReadMaterialsExportOwner(r);
                rowRounding = ReadMaterialsRowRounding(r, captureExportOwner ? 17 : 4,
                    captureExportOwner ? 18 : 5);
                // The old table remains displayable if duplicate tag rows
                // occur; no exact client rule may be inferred from them.
                duplicateHeader = r.Read();
                if (duplicateHeader) rowRounding = rowRounding with { Decision = null };
            }
        }
        token.ThrowIfCancellationRequested();
        if (captureExportOwner && (exportOwner is null || duplicateHeader || r.NextResult()))
            throw new SqlWriteDependencyException("Не получен полный снимок документа материалов.");
        token.ThrowIfCancellationRequested();
        return new CostMaterialsData(systems, positions, transportAmount, transportCost, locked)
        {
            TransportNoteJson = noteJson, NativeRowRounding = rowRounding,
        };
    }

    internal static CostMaterialsData.MaterialRowRounding ReadMaterialsRowRounding(IDataRecord row, int form, int key)
    {
        string? Text(int i) => row.IsDBNull(i) ? null : row.GetString(i);
        return CostMaterialsData.MaterialRowRounding.Read(Text(form),Text(key),Text(key+1),
            !row.IsDBNull(key+2) && SqlFlag.Read(row,key+2));
    }

    // Column positions of one table row. The legacy batch and the shared Materials
    // snapshot batch (SqlMaterialsSnapshotRead) name the same native columns differently.
    internal readonly record struct MaterialsPositionOrdinals(int Id, int SystemId, int ParentId, int Name, int Unit,
        int Qty, int Price, int Plan, int Fact, int Supplier, int CostColor, int CostNote, int ExtraJson, int ProcurementId, int SupplierId=-1);

    private static readonly MaterialsPositionOrdinals BatchPositionOrdinals = new(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14);

    // One decoder for every Materials table read: the same native values, ordering is the caller's SQL.
    internal static CostMaterialsPosition ReadMaterialsPosition(IDataRecord r, in MaterialsPositionOrdinals o,
        bool captureProcurementIdentity)
    {
        string Text(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        object? Raw(int i) => r.IsDBNull(i) ? null : r.GetValue(i);
        static decimal? Dec(object? raw) => raw is null ? null : Money.FromDouble(Convert.ToDouble(raw, CultureInfo.InvariantCulture));
        var name = Text(o.Name);
        var qty = Raw(o.Qty); var price = Raw(o.Price); var plan = Raw(o.Plan); var fact = Raw(o.Fact);
        var procurement = captureProcurementIdentity && !r.IsDBNull(o.ProcurementId) ? SqlInteger.ReadInt64(r,o.ProcurementId) : (long?)null;
        var supplierKnown = captureProcurementIdentity && (procurement is null || o.SupplierId>=0);
        var supplierId = captureProcurementIdentity && o.SupplierId>=0 && !r.IsDBNull(o.SupplierId) ? SqlInteger.ReadInt64(r,o.SupplierId) : (long?)null;
        return new CostMaterialsPosition(
            SqlInteger.ReadInt64(r, o.Id),
            SqlInteger.ReadInt64(r, o.SystemId),
            r.IsDBNull(o.ParentId) ? null : SqlInteger.ReadInt64(r, o.ParentId),
            name, Text(o.Unit),
            Dec(qty) ?? 0m, Dec(price) ?? 0m,
            Dec(plan), Dec(fact), Text(o.Supplier), Text(o.CostColor), Text(o.CostNote),
            EstimateStatistics.IsWorkName(name))
        {
            IsAreaSummary = Area.IsSummary(Text(o.ExtraJson)),
            NativeProcurementId = procurement,
        }.CaptureNativeSaleInputs(qty, price).CaptureNativeCostInputs(plan,fact,supplierKnown,supplierId);
    }

    private static MaterialsExportOwner ReadMaterialsExportOwner(IDataRecord row)
    {
        string Text(int i) => row.IsDBNull(i) ? "" : Convert.ToString(row.GetValue(i)) ?? "";
        long? NullableId(int i) => row.IsDBNull(i) ? null : SqlInteger.ReadInt64(row, i);
        // Match Workspace's established DocRow date representation.
        var date = row.IsDBNull(9) ? "" : row.GetValue(9) is DateTime value
            ? value.ToString("yyyy-MM-dd HH:mm:ss") : Text(9);
        return new(SqlInteger.ReadInt32(row, 4), SqlInteger.ReadInt32(row, 5), Text(6),
            Text(7), Text(8), date, Text(10), NullableId(11), !row.IsDBNull(12) && SqlFlag.Read(row, 12),
            NullableId(13), NullableId(14), NullableId(15), Text(16));
    }
}
