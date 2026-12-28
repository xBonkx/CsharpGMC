using System.Data;
using System.Collections.ObjectModel;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Capture alongside the displayed document, never at save time. The command
// selects just its own identity and actual area dependencies from this map.
internal sealed class SqlEstimateIdentityOriginal
{
    internal sealed record Row(long Id, long System, long? Parent, long? StageSource,
        bool? Outside, SqlWriteValue Name, SqlWriteValue Unit, SqlWriteValue Catalog,
        SqlWriteValue Quantity, SqlWriteValue Manual, SqlWriteValue Extra, SqlWriteValue Formulas, long? SourceOwner = null)
    {
        internal SqlWriteValue Price { get; init; } = SqlWriteValue.From(null);
        internal SqlWriteValue Purchase { get; init; } = SqlWriteValue.From(null);
        internal SqlWriteValue Order { get; init; } = SqlWriteValue.From(null);
        // Only a reviewed Summary workbook replacement captures these two
        // raw scalar columns from the same authoritative financial snapshot.
        internal bool WorkScalarsCaptured {get;init;}
        internal SqlWriteValue WorkCost {get;init;}=SqlWriteValue.From(null);
        internal SqlWriteValue WorkSell {get;init;}=SqlWriteValue.From(null);
    }
    private readonly HashSet<long> parents;
    internal bool HasChildren(long position) => parents.Contains(position);
    internal bool EstimateCells { get; init; }
    internal string Nonce { get; }
    internal SqlSectionIdentity Owner { get; }
    internal IReadOnlyDictionary<long, Row> Rows { get; }

    internal SqlEstimateIdentityOriginal(string nonce, SqlSectionIdentity owner, IEnumerable<Row> rows)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !owner.Schema32Fixture)
            throw new ArgumentException("Exact displayed estimate owner required.");
        Nonce = nonce; Owner = owner;
        var bounded = rows.Take(EstimateDragPlan.MaxPositions + 1).ToArray();
        if (bounded.Length > EstimateDragPlan.MaxPositions)
            throw new SqlWriteDependencyException("Превышен размер исходного состава КП.");
        parents = bounded.Where(r => r.Parent.HasValue).Select(r => r.Parent!.Value).ToHashSet();
        Rows = new ReadOnlyDictionary<long, Row>(bounded.ToDictionary(r => r.Id));
    }

    // Called after complete own-only feed and terminal native cell + visible row verification.
    // The full identity capture never reads the price column. A direct unformulated
    // price does not change it; quantity changes just this row's native FLOAT.
    internal SqlEstimateIdentityOriginal? AfterOwnLiteral(string nonce, SqlSectionIdentity current,
        SqlPurchasePriceOriginal native, SqlWriteReceipt own)
    {
        if (!EstimateCells || nonce != Nonce || current != Owner ||
            current is not { Kind:"kp", Locked:false, StageOf:null, BaseContractId:null, CompanyId:null, AgreementId:null } ||
            native.ContractId != current.ContractId || native.Identity.ObjectId != current.ObjectId ||
            native.ProtocolEpoch != current.ProtocolEpoch || native.Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) ||
            native.Identity is not { Schema32Fixture:true, ComponentNumeric:false, ParentId:null, StageSourceId:null } ||
            !Rows.TryGetValue(native.PositionId,out var row) || row.System != native.Identity.SystemId ||
            row is not { Parent:null, StageSource:null, Outside:not true } || HasChildren(row.Id) ||
            !row.Name.Equals(native.Identity.Name) || !row.Unit.Equals(native.Identity.Unit) || !native.Identity.Form.MatchesNative(current.Form) ||
            !row.Formulas.Equals(native.Formulas) || row.Price.Value is not null ||
            own.Changes is not [var formula,var value] || value.Target != native.Target(SqlPositionNumericPolicy.Column(native.Field)) ||
            formula.Target != native.Target("formula_" + value.Target.Field) || formula.Before.Value is not null || formula.After.Value is not null ||
            !value.After.Equals(native.Price) || value.Before.Equals(value.After)) return null;
        if (native.Field == SqlPositionNumericField.SalePrice) return this;
        return row.Quantity.Equals(value.Before) ? new(this, row with { Quantity = native.Price }) : null;
    }

    // The complete own-only journal and the exact native sparse display row
    // leave the previous immutable identity map unchanged except for quantity.
    // The financial command separately confirms its range and current terms.
    internal SqlEstimateIdentityOriginal? AfterOwnCompanyQuantity(string nonce,SqlSectionIdentity owner,Row native,SqlWriteAppliedChange quantity) =>
        AfterOwnCompanyQuantities(nonce,owner,[(native,quantity)]);

    internal SqlEstimateIdentityOriginal? AfterOwnCompanyQuantities(string nonce,SqlSectionIdentity owner,
        IReadOnlyList<(Row Native,SqlWriteAppliedChange Quantity)> changes) =>
        changes.Count is >=1 and <=SqlWriteQueueMode.MaxPendingCommands && changes.Select(c=>c.Native.Id).Distinct().Count()==changes.Count &&
        changes.All(c=>MatchesOwnCompanyQuantity(nonce,owner,c.Native,c.Quantity))
            ? new(this,changes.Select(c=>c.Native)) : null;

    internal bool MatchesOwnCompanyQuantity(string nonce,SqlSectionIdentity owner,Row native,SqlWriteAppliedChange quantity) =>
        OwnCompanyLeaf(nonce,owner,native) && quantity.Target==new SqlWriteTarget(SqlWriteEntity.Position,native.Id,"qty") &&
        !quantity.Before.Equals(quantity.After) && quantity.Before.Value is (null or double) && quantity.After.Value is (null or double) &&
        Rows.TryGetValue(native.Id,out var prior) && prior.Quantity.Equals(quantity.Before) &&
        native.Quantity.Equals(quantity.After) && Equals(prior with { Quantity=quantity.After }, native);

    // The common procurement-bearing financial root route may remove the
    // literal qty formula key. Only the exact native raw-map receipt proves
    // that change, not the rounded value visible in the grid. This does not
    // widen the earlier company quantity identity route.
    internal SqlEstimateIdentityOriginal? AfterOwnFinancialRootQuantities(string nonce,SqlSectionIdentity owner,
        IReadOnlyList<(Row Native,SqlWriteAppliedChange Quantity,SqlWriteAppliedChange Formulas)> changes)
    {
        if(changes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            changes.Select(c=>c.Native.Id).Distinct().Count()!=changes.Count)return null;
        foreach(var (native,quantity,formulas) in changes)
        {
            if(!OwnCompanyLeaf(nonce,owner,native) || native.Manual.Value is not null || Summary(native) ||
                quantity.Target!=new SqlWriteTarget(SqlWriteEntity.Position,native.Id,"qty") ||
                formulas.Target!=new SqlWriteTarget(SqlWriteEntity.Position,native.Id,"formulas") ||
                quantity.Before.Value is not (null or double) ||
                quantity.After.Value is not double desired || !double.IsFinite(desired) ||
                quantity.Before.Equals(quantity.After) && formulas.Before.Equals(formulas.After) ||
                !Rows.TryGetValue(native.Id,out var prior) || !prior.Quantity.Equals(quantity.Before) ||
                !prior.Formulas.Equals(formulas.Before) || !native.Quantity.Equals(quantity.After) ||
                !native.Formulas.Equals(formulas.After) ||
                !Equals(prior with {Quantity=quantity.After,Formulas=formulas.After},native)) return null;
            try
            {
                if(!SqlFormulaKeyEvidence.Patch(prior.Formulas,"qty",SqlFormulaKeyEvidence.Read(prior.Formulas,"qty"),
                    SqlWriteValue.From(null)).Equals(native.Formulas))return null;
            }
            catch(Exception ex) when(ex is System.IO.InvalidDataException or InvalidOperationException or ArgumentException)
            {return null;}
        }
        return new(this,changes.Select(c=>c.Native));
    }

    // Contractual rates are outside this identity map, but their exact
    // logical formula keys (and any own quantity predecessor) are not.
    // Accept only the native row after the verified financial receipt chain.
    internal SqlEstimateIdentityOriginal? AfterOwnFinancialRootRates(string nonce,SqlSectionIdentity owner,
        IReadOnlyList<(Row Native,SqlWriteAppliedChange? Quantity,SqlMaterialMarkupOriginal Operand,
            IReadOnlyList<SqlWriteAppliedChange> Rates,SqlWriteAppliedChange Formulas)> changes,bool materialGroupRates=false,
        IReadOnlySet<long>? ownedPlanClears=null)
    {
        if(changes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            changes.Select(c=>c.Native.Id).Distinct().Count()!=changes.Count)return null;
        foreach(var (native,quantity,operand,rates,formulas) in changes)
        {
            // The group material price writer does not change quantity or
            // ordinary manual area. The complete native row equality below
            // retains both raw area fields exactly; never allow an area
            // summary or relax quantity/SMR admission.
            if(!OwnCompanyLeaf(nonce,owner,native,materialGroupOutsideNull:materialGroupRates) || Summary(native) ||
                materialGroupRates && (quantity is not null || rates.Any(rate=>rate.Target.Field is not ("price" or "purchase_price"))) ||
                native.Manual.Value is not null && !materialGroupRates ||
                operand.PositionId!=native.Id || formulas.Target!=new SqlWriteTarget(SqlWriteEntity.Position,native.Id,"formulas") ||
                rates.Count is <1 or >3 || rates.Select(rate=>rate.Target.Field).Distinct().Count()!=rates.Count ||
                !Rows.TryGetValue(native.Id,out var prior) ||
                !prior.Formulas.Equals(formulas.Before) || !native.Formulas.Equals(formulas.After) ||
                quantity is not null && (quantity.Target!=new SqlWriteTarget(SqlWriteEntity.Position,native.Id,"qty") ||
                    quantity.Before.Value is not (null or double) || quantity.After.Value is not double qtyAfter || !double.IsFinite(qtyAfter) ||
                    !prior.Quantity.Equals(quantity.Before) || !native.Quantity.Equals(quantity.After)) ||
                !Equals(prior with {Quantity=quantity?.After??prior.Quantity,Formulas=formulas.After},native))return null;
            foreach(var rate in rates)
            {
                var exact=rate.Target.Field switch {
                    "price"=>operand.Sale.Price,"purchase_price"=>operand.Plan.Price,"work_price"=>operand.WorkPrice,_=>null
                };
                // Only an actual exact scalar plan-clear receipt authorizes
                // SQL NULL here. It does not opt into the group's wider row
                // shape, and never authorizes clearing a billed plan.
                bool planClear=rate.Target.Field=="purchase_price" && ownedPlanClears?.Contains(native.Id)==true &&
                    operand.Fact.Value is null;
                if(rate.Target.Entity!=SqlWriteEntity.Position || rate.Target.Id!=native.Id ||
                    rate.Before.Value is not (null or double) ||
                    !(rate.After.Value is double after && double.IsFinite(after) ||
                        (materialGroupRates || planClear) && rate.After.Value is null) ||
                    exact is null || !exact.Equals(rate.After))return null;
            }
            try
            {
                var map=prior.Formulas;
                if(quantity is not null)
                    map=SqlFormulaKeyEvidence.Patch(map,"qty",SqlFormulaKeyEvidence.Read(map,"qty"),
                        SqlWriteValue.From(null));
                foreach(var rate in rates)
                {
                    string field=rate.Target.Field;
                    var nextKey=SqlFormulaKeyEvidence.Read(formulas.After,field);
                    if(!materialGroupRates && rate.After.Value is null && nextKey.Value is not null)return null;
                    map=SqlFormulaKeyEvidence.Patch(map,field,SqlFormulaKeyEvidence.Read(map,field),nextKey);
                }
                // Mixed same-row edits may reorder JSON object keys. The
                // actual raw bytes are already pinned by the exact receipt.
                if(!map.Equals(formulas.After) &&
                    !SqlServerDatabase.JsonEquivalent(map.Value as string,formulas.After.Value as string))return null;
            }
            catch(Exception ex) when(ex is System.IO.InvalidDataException or InvalidOperationException or ArgumentException)
            {return null;}
        }
        return changes.All(c=>Rows[c.Native.Id]==c.Native)?this:new(this,changes.Select(c=>c.Native));
    }

    // Label-only sparse readback keeps all native fields except the own
    // text and generated catalog artifact. Retain the immutable parent map.
    internal SqlEstimateIdentityOriginal? AfterOwnFinancialRootLabels(
        IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,Row> actual,Guid session)
    {
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || actual.Count<1 ||
            actual.Count>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers)return null;
        var rows=new List<Row>(actual.Count);var ids=new HashSet<long>();
        foreach(var (command,receipt) in writes)
        {
            if(command.CompanyFinancialLabelsAfter(this,receipt,session) is not {} expected ||
                expected.Count!=1 && writes.Count!=1)return null;
            foreach(var next in expected)
            {
                if(!ids.Add(next.Id) || !actual.TryGetValue(next.Id,out var row) || row!=next ||
                    !OwnCompanyLeaf(Nonce,Owner,row) || row is not {SourceOwner:null,Manual.Value:null} || Summary(row))return null;
                rows.Add(row);
            }
        }
        return rows.Count==actual.Count?new(this,rows):null;
    }

    // The addressed linked sale verifier has already proved the exact native
    // price and raw-map receipt (including its own inverse). Advance only that
    // map in the retained identity; every other physical row field must agree
    // with the same current Snapshot. Do not copy a display/normalized formula.
    internal SqlEstimateIdentityOriginal? AfterOwnAddressedLinkedSales(string nonce,SqlSectionIdentity owner,
        IReadOnlyList<(Row Native,SqlWriteValue NativePrice,SqlWriteAppliedChange Price,SqlWriteAppliedChange Formulas)> changes)
    {
        if(changes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            changes.Select(c=>c.Native.Id).Distinct().Count()!=changes.Count)return null;
        foreach(var (native,nativePrice,price,formulas) in changes)
        {
            if(!OwnCompanyLeaf(nonce,owner,native) || native.Manual.Value is not null || Summary(native) ||
                price.Target!=new SqlWriteTarget(SqlWriteEntity.Position,native.Id,"price") ||
                formulas.Target!=new SqlWriteTarget(SqlWriteEntity.Position,native.Id,"formulas") ||
                price.Before.Value is not (null or double) || price.After.Value is not (null or double) ||
                price.Before.Equals(price.After) || !nativePrice.Equals(price.After) ||
                formulas.Before.Value is not (null or string) || formulas.After.Value is not (null or string) ||
                !Rows.TryGetValue(native.Id,out var prior) || !prior.Formulas.Equals(formulas.Before) ||
                !native.Formulas.Equals(formulas.After) || !Equals(prior with {Formulas=formulas.After},native)) return null;
        }
        // No physical identity or displayed depth/section changed.
        return changes.All(c=>c.Formulas.Before.Equals(c.Formulas.After))?this:new(this,changes.Select(c=>c.Native));
    }

    // Price is not part of this identity map. The same sparse SQL supplies
    // its actual raw value separately; all identity fields must be unchanged.
    internal SqlEstimateIdentityOriginal? AfterOwnCompanySale(string nonce,SqlSectionIdentity owner,Row native,
        SqlWriteAppliedChange sale,SqlWriteValue nativeSale) =>
        AfterOwnCompanyPrice(nonce,owner,native,sale,nativeSale,"price");

    internal SqlEstimateIdentityOriginal? AfterOwnCompanyPurchase(string nonce,SqlSectionIdentity owner,Row native,
        SqlWriteAppliedChange plan,SqlWriteValue nativePurchase) =>
        AfterOwnCompanyPrice(nonce,owner,native,plan,nativePurchase,"purchase_price");

    private SqlEstimateIdentityOriginal? AfterOwnCompanyPrice(string nonce,SqlSectionIdentity owner,Row native,
        SqlWriteAppliedChange price,SqlWriteValue nativePrice,string field) =>
        OwnCompanyLeaf(nonce,owner,native) && price.Target==new SqlWriteTarget(SqlWriteEntity.Position,native.Id,field) &&
        !price.Before.Equals(price.After) && price.Before.Value is (null or double) && price.After.Value is (null or double) && nativePrice.Equals(price.After) &&
        Rows.TryGetValue(native.Id,out var prior) && prior==native ? this : null;

    private bool OwnCompanyLeaf(string nonce,SqlSectionIdentity owner,Row native,bool materialGroupOutsideNull=false) =>
        EstimateCells && nonce==Nonce && owner==Owner && owner is { Kind:"kp", Locked:false, StageOf:null,
            BaseContractId:null, CompanyId:>0, AgreementId:null } && !HasChildren(native.Id) &&
        native is { Parent:null, StageSource:null } && (native.Outside==false || materialGroupOutsideNull && native.Outside is null);

    private SqlEstimateIdentityOriginal(SqlEstimateIdentityOriginal source,Row replaced) : this(source,[replaced]) { }

    private SqlEstimateIdentityOriginal(SqlEstimateIdentityOriginal source,IEnumerable<Row> replaced)
    {
        Nonce = source.Nonce; Owner = source.Owner; EstimateCells = source.EstimateCells; parents = source.parents;
        var rows=new Dictionary<long,Row>(source.Rows);
        foreach (var row in replaced) rows[row.Id]=row;
        Rows = new ReadOnlyDictionary<long,Row>(rows);
    }

    // The full displayed KP already transports the native identity fields in its
    // positions result. Add just the missing catalog ID. A NULL stage_src also
    // proves the old scalar subquery has no SourceOwner; linked rows fall back.
    // No rounded EstimateRow is a source of write evidence.
    internal const string DisplayIdentitySuffix = ",p.catalog_item_id AS identity_catalog_item_id";
    private static readonly int[] DisplayOrdinals = [0,1,2,18,9,4,5,19,6,13,15,16,-1];

    internal static Row? ReadDisplayRow(System.Data.Common.DbDataReader reader,SqlFeedProjectionBudget budget) =>
        reader.FieldCount==20 && reader.GetName(18)=="stage_src" && reader.GetName(19)=="identity_catalog_item_id" &&
        reader.IsDBNull(18) ? ReadRow(reader,budget,DisplayOrdinals) : null;

    private static bool RootDisplayOwner(EstimateDocument document,DocRow? owner) =>
        owner is { Kind:"kp", Locked:false, IsStage:false, StageRest:false, IsKpArchived:false,
            CompanyId:null or >0, BaseContractId:null } &&
        owner.Id==document.ContractId && !document.Locked;

    // Company-backed KP has the same native position layout. Its identity must
    // still prove the exact customer ID, not its visible company name or the
    // absence of an agreement. This only reuses reading, never writer admission.
    internal static bool MatchesDisplayOwner(EstimateDocument document,DocRow owner,SqlSectionIdentity identity,SqlWriteFeedCursor cursor) =>
        !document.MoneyFromStages && MatchesRootIdentity(document,owner,identity,cursor);

    private static bool MatchesRootIdentity(EstimateDocument document,DocRow owner,SqlSectionIdentity identity,SqlWriteFeedCursor cursor) =>
        RootDisplayOwner(document,owner) &&
        identity is { Schema32Fixture:true, Kind:"kp", Locked:false, StageOf:null,
            BaseContractId:null, AgreementId:null, AnnexNumber:"" } &&
        identity.ContractId==document.ContractId && identity.ObjectId==owner.ObjectId &&
        identity.CompanyId==owner.CompanyId && identity.Form==document.Form &&
        !cursor.IsPartial && cursor.ProtocolEpoch!=Guid.Empty && identity.ProtocolEpoch==cursor.ProtocolEpoch;

    // A fixed stage amount belongs to money calculation, not to the scalar identity
    // of an unsourced position in the full parent. The query that authorized the
    // owner stays mandatory. Never use this opening-only proof for a sparse read.
    internal static bool MatchesFixedParentOpening(EstimateDocument document,DocRow owner,SqlSectionIdentity identity,
        SqlWriteFeedCursor cursor,IReadOnlyList<Row> rows,CancellationToken token)
    {
        if (!document.MoneyFromStages || !MatchesRootIdentity(document,owner,identity,cursor) ||
            document.NativeSectionSources is not {} sections || sections.Count!=document.Systems ||
            document.NativePositionOrders is not {} positions || rows.Count!=document.Positions ||
            positions.Count!=rows.Count) return false;
        foreach (var source in sections.Values)
        {
            token.ThrowIfCancellationRequested();
            if (source is not null) return false;
        }
        // Native opening order is (nullable p.order, p.id). Strict monotonicity
        // excludes repeated/missing IDs without duplicating the position dictionary.
        int? lastOrder=null; long lastId=0;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.Id is <=0 or >int.MaxValue || row.StageSource is not null || row.SourceOwner is not null ||
                !positions.TryGetValue((int)row.Id,out var p) || p.StageSource is not null ||
                p.SystemId!=row.System || !sections.ContainsKey(p.SystemId) || p.ParentId!=row.Parent ||
                p.Outside!=row.Outside) return false;
            var order=Nullable.Compare(lastOrder,p.Order);
            if (lastId!=0 && (order>0 || order==0 && lastId>=row.Id)) return false;
            lastOrder=p.Order; lastId=row.Id;
        }
        return true;
    }

    internal sealed class DisplayRead(SqlTransaction tx,long contract,string nonce,SqlWriteFeedCursor cursor)
    {
        private List<Row>? rows;
        private bool started;
        private EstimateDocument? image;
        private DocRow? metadata;
        private readonly SqlFeedProjectionBudget budget = new();

        internal bool Begin(SqlConnection conn,SqlTransaction? transaction,int owner)
        {
            if (started || cursor.IsPartial || cursor.ProtocolEpoch==Guid.Empty || owner!=contract ||
                !ReferenceEquals(tx,transaction) || !ReferenceEquals(tx.Connection,conn) ||
                tx.IsolationLevel!=IsolationLevel.Snapshot) return false;
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            started=true;
            rows=[];
            return true;
        }

        internal void Observe(System.Data.Common.DbDataReader reader)
        {
            if (rows is null) return;
            if (rows.Count==EstimateDragPlan.MaxPositions) { rows=null; return; }
            try
            {
                if (ReadDisplayRow(reader,budget) is { } row) rows.Add(row);
                else rows=null;
            }
            catch (SqlWriteDependencyException) { rows=null; } // optional proof must not prevent display
        }

        internal void Seal(EstimateDocument document,DocRow? owner)
        {
            if (rows is null || !RootDisplayOwner(document,owner) ||
                document.ContractId!=contract || rows.Count!=document.Positions)
            { rows=null; return; }
            image=document; metadata=owner;
        }

        internal SqlEstimateIdentityOriginal? Complete(SqlConnection conn,SqlTransaction transaction,EstimateDocument document,
            DocRow owner,SqlSectionIdentity identity,SqlWriteFeedCursor current,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (rows is null || !ReferenceEquals(image,document) || !ReferenceEquals(metadata,owner) ||
                !ReferenceEquals(tx,transaction) || !ReferenceEquals(tx.Connection,conn) ||
                tx.IsolationLevel!=IsolationLevel.Snapshot || !ReferenceEquals(cursor,current) ||
                identity.ContractId!=contract || !MatchesDisplayOwner(document,owner,identity,cursor) &&
                    !MatchesFixedParentOpening(document,owner,identity,cursor,rows,token))
                return null;
            if (document.MoneyFromStages) StartupTrace.Mark("estimate_fixed_parent_identity_shared");
            // Keep the original Capture order (native id), including hidden rows.
            return new(nonce,identity,rows.OrderBy(r=>r.Id)) { EstimateCells=true };
        }
    }

    internal static SqlEstimateIdentityOriginal Capture(SqlConnection conn, SqlTransaction tx,
        string nonce, SqlSectionIdentity owner, CancellationToken token, bool estimateCells = false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        using var cmd = new SqlCommand("""
            SELECT TOP(@limit) p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,
                p.name,p.unit,p.catalog_item_id,p.qty,p.area_manual,p.extra_json,p.formulas,
                (SELECT sy.contract_id FROM dbo.positions src JOIN dbo.systems sy ON sy.id=src.system_id WHERE src.id=p.stage_src)
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@owner ORDER BY p.id;
            """, conn, tx);
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner.ContractId;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = EstimateDragPlan.MaxPositions + 1;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<Row>(); var budget = new SqlFeedProjectionBudget();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count == EstimateDragPlan.MaxPositions)
                throw new SqlWriteDependencyException("Неполный исходный состав КП.");
            rows.Add(ReadRow(reader, budget));
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected estimate identity result.");
        return new(nonce, owner, rows) { EstimateCells = estimateCells };
    }

    internal static Row ReadRow(System.Data.Common.DbDataReader reader, SqlFeedProjectionBudget budget,
        int[]? ordinals = null)
    {
        int At(int i) => ordinals is null ? i : ordinals[i];
        long? Id(int i) => At(i)<0 || reader.IsDBNull(At(i)) ? null : SqlInteger.ReadInt64(reader, At(i));
        SqlWriteValue Value(int i)
        {
            int ordinal=At(i);
            if (i is 5 or 6 or 10 or 11) budget.Charge(reader, ordinal);
            return SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal));
        }
        return new(SqlInteger.ReadInt64(reader, At(0)), SqlInteger.ReadInt64(reader, At(1)), Id(2), Id(3),
            reader.IsDBNull(At(4)) ? null : SqlFlag.Read(reader, At(4)), Value(5), Value(6),
            Value(7), Value(8), Value(9), Value(10), Value(11), Id(12));
    }

    internal static bool Summary(Row row) => Area.IsSummary(row.Extra.Value as string);

    internal bool Supports(long id, string field)
    {
        if (Owner.Locked || field is not ("name" or "unit" or "area_manual" or "qty") ||
            !Rows.TryGetValue(id, out var row) || row.Outside == true ||
            row.StageSource is not null && (Owner.StageOf is null || row.SourceOwner != Owner.StageOf) ||
            field is ("area_manual" or "qty") && Summary(row) ||
            row.Parent is long parentId && (!Rows.TryGetValue(parentId, out var parent) ||
                parent.Parent is not null || parent.System != row.System || parent.Outside == true)) return false;
        if (field == "qty")
            try { _ = SqlFormulaKeyEvidence.Read(row.Formulas, field); }
            catch (InvalidDataException) { return false; }
        return true;
    }

    // A native publication is immutable. Build its Same lookup on first
    // demand (group preparation is on the worker) instead of rescanning all
    // names for each accepted/acknowledged group. Never expose cached arrays.
    private IReadOnlyDictionary<string,long[]>? sameGroups;
    private IReadOnlyDictionary<(string Name,string Unit),long[]>? costSameGroups;
    private IReadOnlyDictionary<TKey,long[]> BuildGroups<TKey>(Func<Row,TKey> key,IEqualityComparer<TKey>? comparer=null) where TKey:notnull =>
        Rows.Values.Where(r=>r.Parent is null && r.Outside!=true).GroupBy(key,comparer)
            .ToDictionary(g=>g.Key,g=>g.Select(r=>r.Id).Order().ToArray(),comparer);
    private long[] GroupMembers(string key)
    {
        var groups=LazyInitializer.EnsureInitialized(ref sameGroups,()=>BuildGroups(r=>EstimateGroups.Key(r.Name.Value as string,r.Unit.Value as string),StringComparer.Ordinal));
        return groups.TryGetValue(key,out var members)?members:[];
    }
    internal long[] Group(string key) => GroupMembers(key).ToArray();

    internal bool SupportsGroupLabel(string key,IReadOnlyList<long> ids,string field) =>
        field is ("name" or "unit") && ids.Count is >=1 and <=EstimateDragPlan.MaxPositions &&
        MatchesEstimateGroup(key,ids) && ids.All(id=>Supports(id,field));

    internal bool MatchesEstimateGroup(string key,IReadOnlyList<long> ids)
    {
        var expected=GroupMembers(key);
        if(expected.Length!=ids.Count)return false;
        // The native index is already sorted. A different display order
        // still needs the original exact comparison, including duplicates.
        return expected.SequenceEqual(ids) || expected.SequenceEqual(ids.Order());
    }

    internal long[] SummaryGroup((string Name,string Unit) key)
    {
        var groups=LazyInitializer.EnsureInitialized(ref costSameGroups,()=>BuildGroups(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string)));
        return groups.TryGetValue(key,out var members)?members.ToArray():[];
    }
}
