using System.Data;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed record SummaryPlanClearTarget(SummarySaleTarget Row, long? ProcurementId, long? Parent = null)
    {
        internal SqlServerCostSummary.SummarySupplierWitness? SupplierProof { get; init; }
        // Legal plan workbooks need the additional exact root/area range.
        internal long? IndependentRootOwner { get; init; }
        internal bool OrdinaryKpIndependentRoot { get; init; }
        // MAIN's exact annex (empty is a native value); null denotes a DS or non-legal target.
        internal string? IndependentMainAnnex { get; init; }
        internal bool LinkedWorkbookLeaf {get;init;}
    }
    internal bool IsSummaryPlanClear => !IsSummaryWorkClear && summaryPlanClear is not null;
    internal bool IsSummaryAddendumPlanClear => IsSummaryPlanClear && original.Identity.Kind == "dop";
    internal bool RequiresSummaryClearFactProof => summaryPlanClear is not null;

    private static bool HasSummaryMainPriceIdentity(SqlFinancialGraphOriginal original) =>
        original.Identity is { Kind: "main", Locked: false, StageOf: null, BaseContractId: null,
            AgreementId: > 0, AgreementVersion.Length: 16,
            Number.Length: > 0, Schema32Fixture: true } owner && original.Graph.OwnerId == owner.ContractId;

    internal static bool SupportsSummaryLegalMainPriceClear(SqlFinancialGraphOriginal original) =>
        original.Identity.AnnexNumber.Length == 0 && HasSummaryMainPriceIdentity(original);

    // Only the existing exact estimate-cell reader admits a numbered legal MAIN.
    // Do not extend its other Summary price routes.
    internal static bool SupportsSummaryNumberedMainPlanClear(SqlFinancialGraphOriginal original) =>
        original.EstimateCells && original.Identity.AnnexNumber.Length is > 0 and <= 200 &&
        HasSummaryMainPriceIdentity(original);

    internal static bool SupportsSummaryMainPlanWorkbook(SqlFinancialGraphOriginal original) =>
        original.EstimateCells && original.Identity.AnnexNumber.Length<=200 && HasSummaryMainPriceIdentity(original);

    internal static bool SupportsSummaryLegalAddendumPlanClear(SqlFinancialGraphOriginal original) =>
        original.EstimateCells && original.Identity is { Kind: "dop", Locked: false, StageOf: null,
            BaseContractId: > 0, BaseNumber.Length: > 0, AgreementId: > 0, AgreementVersion.Length: 16,
            Number.Length: > 0, Schema32Fixture: true } owner && original.Graph.OwnerId == owner.ContractId &&
        owner.BaseContractId != owner.ContractId;

    private SqlSectionIdentity RequirePlanIdentity(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        var current = SqlFinancialGraphOriginal.ReadSummaryPlanIdentity(conn, tx, original.Identity.ContractId, token);
        if (current.Identity != original.Identity || current.Link != original.SummaryLink)
            throw new SqlWriteDependencyException("Изменились реквизиты основания Сводной.");
        return current.Identity;
    }

    // Only the Summary menu receives this stronger identity. Never promote it to a
    // general financial editor. Reuse an already captured graph in this transaction.
    internal static SqlFinancialGraphOriginal ReadSummaryPlanBasis(SqlConnection conn, SqlTransaction tx,
        string nonce, long contract, Guid epoch, SqlFinancialGraphOriginal? captured, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        using var cmd = new SqlCommand(captured is null ? SqlFinancialGraphOriginal.SummaryPlanSnapshotBasisSql
            : SqlSectionOrderOriginal.SummaryPlanIdentitySql,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
        if (captured is null) cmd.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=epoch;
        using var cancel = SqlReadCancellation.Register(cmd,token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeSummaryPlanBasis(reader,tx,nonce,contract,epoch,captured,token);
    }

    internal static SqlFinancialGraphOriginal DecodeSummaryPlanBasis(System.Data.Common.DbDataReader reader,
        SqlTransaction? tx, string nonce, long contract, Guid epoch, SqlFinancialGraphOriginal? captured, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (identity,link) = SqlFinancialGraphOriginal.DecodeSummaryPlanOwner(reader,contract);
        if (identity.ProtocolEpoch != epoch || captured is not null &&
            (captured.Identity != identity || captured.FixtureNonce != nonce || captured.Graph.OwnerId != contract || reader.NextResult()))
            throw new SqlWriteDependencyException("Сменился владелец закупочных цен.");
        var graph = captured?.Graph ?? SqlFinancialGraphOriginal.DecodeSnapshotGraph(reader,contract,tx,token);
        return new(nonce,identity,graph) { EstimateCells = true, SummaryLink = link };
    }

    internal static SqlFinancialGraphCommand CreateSummaryFamilyClear(SqlFinancialGraphOriginal basis,
        CostSummaryData data, IReadOnlyList<long> selected, long? completeSystem, Guid operation, Guid session)
    {
        var owner = basis.Identity;
        var ids = selected.ToHashSet();
        if (ids.Count == 0 || ids.Count != selected.Count || ids.Any(id => id <= 0) ||
            !basis.EstimateCells || basis.SummaryLink is null || basis.Graph.OwnerId != owner.ContractId ||
            owner is not { Locked: false, Schema32Fixture: true } ||
            !(owner.Kind is "main" or "dop" && owner.StageOf is null ||
              owner.Kind == "kp" && (owner.StageOf is null || owner.StageOf > 0 && owner.ParentKind is "kp" or "main" or "dop")))
            throw Invalid();

        var systems = data.Rows.Where(r => ids.Contains(r.Id)).Select(r => r.SystemId).ToHashSet();
        var roots = data.Rows.Where(r => systems.Contains(r.SystemId)).ToArray();
        if (systems.Count == 0 || !ids.IsSubsetOf(roots.Select(r => r.Id)) ||
            completeSystem is long full && (!systems.SetEquals([full]) || !ids.SetEquals(roots.Select(r => r.Id))))
            throw Invalid();
        var members = new Dictionary<long, SummaryPlanClearTarget>();
        var writes = new Dictionary<long, string>();
        var purchases = new HashSet<long>();
        var hasValue = false;
        var cells = basis.Graph.Cells;
        foreach (var root in roots)
        {
            if (!root.ProcurementIdentityKnown || root.Fact || root.FactPrice.HasValue) throw Invalid();
            Add(new(new(root.Id, root.SystemId, root.Name, root.Unit), root.NativeProcurementId));
        }
        foreach (var child in data.PlanComponents)
        {
            if (!systems.Contains(child.System) && !members.ContainsKey(child.Parent)) continue;
            if (child.Fact || !members.TryGetValue(child.Parent, out var parent) ||
                parent.Parent.HasValue || parent.Row.System != child.System) throw Invalid();
            Add(new(new(child.Id, child.System, Text(child.Id, "name"), Text(child.Id, "unit")),
                child.Procurement, child.Parent));
        }
        foreach (var (key, value) in cells)
        {
            if (key.Entity != SqlWriteEntity.Position || members.ContainsKey(key.Id)) continue;
            if (key.Field == "parent_id" && value.Value is long p && members.ContainsKey(p) &&
                !Exact(key.Id, "out_of_kp", true) ||
                key.Field == "system_id" && value.Value is long system && systems.Contains(system) &&
                !Exact(key.Id, "out_of_kp", true)) throw Invalid();
        }
        if (!hasValue)
            throw new SqlWriteDependencyException("В выбранных позициях уже нет плановых закупочных цен.");
        var proof = members.Values.OrderBy(r => r.Row.Position).ToArray();
        return CreateCellsCore(basis, "purchase_price", writes, operation, session, true, summaryPlan: proof);

        void Add(SummaryPlanClearTarget target)
        {
            var row = target.Row;
            if (row.Position <= 0 || row.System <= 0 || !members.TryAdd(row.Position, target) ||
                target.ProcurementId is long pr && (pr <= 0 || !purchases.Add(pr)) ||
                !Exact(row.Position, "system_id", row.System) || !Exact(row.Position, "parent_id", target.Parent) ||
                !Exact(row.Position, "out_of_kp", false) || !Exact(row.Position, "name", row.Name) ||
                !Exact(row.Position, "unit", row.Unit) ||
                !cells.TryGetValue(new(SqlWriteEntity.Position, row.Position, "stage_src"), out var source) ||
                source.Value is not null && (owner.StageOf is null || source.Value is not long sourceId || sourceId <= 0) ||
                !TryGetEditorEvidence(basis, row.Position, "purchase_price", out var price, out var formula)) throw Invalid();
            if (!ids.Contains(target.Parent ?? row.Position)) return;
            writes.Add(row.Position, string.Empty);
            hasValue |= price.Value is not null || formula.Value is not null;
        }
        bool Exact(long id, string field, object? value) =>
            cells.TryGetValue(new(SqlWriteEntity.Position, id, field), out var cell) && cell.MatchesNative(value);
        string Text(long id, string field) =>
            cells.TryGetValue(new(SqlWriteEntity.Position, id, field), out var cell) && cell.Value is string text
                ? text : throw Invalid();
        static SqlWriteDependencyException Invalid() =>
            new("Не подтверждён состав выбранных систем или есть факт по счёту. Закупочные цены не изменены.");
    }

    private static bool ValidSummaryPlanTargets(SqlFinancialGraphOriginal original, IReadOnlyList<SummaryPlanClearTarget> rows) =>
        rows.Count is >= 1 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
        rows.Select(target => target.Row.Position).Distinct().Count() == rows.Count &&
        rows.Where(target => target.ProcurementId.HasValue)
            .Select(target => target.ProcurementId).Distinct().Count() == rows.Count(target => target.ProcurementId.HasValue) &&
        rows.All(target => target.Row.Position > 0 && target.Row.System > 0 && target.ProcurementId is not <= 0 &&
            TryGetSummaryMaterialClearEvidence(original, target.Row, "purchase_price", out _, out _));

    private static bool SummaryPlanHasChildren(SqlFinancialGraphOriginal original, IReadOnlySet<long> ids) =>
        original.Graph.Cells.Any(cell => cell.Key is { Entity: SqlWriteEntity.Position, Field: "parent_id" } &&
            cell.Value.Value is long parent && ids.Contains(parent));

    internal static bool MatchesLinkedSummaryPlanSystem(SqlFinancialGraphOriginal original, long system,
        IReadOnlyList<SummaryPlanClearTarget> members) =>
        (SupportsSummaryNumberedMainPlanClear(original) || SupportsSummaryLegalAddendumPlanClear(original)) &&
        members.All(member => member.Row.System == system) && MatchesLinkedSummaryPlanSystems(original,members);

    internal static bool MatchesLinkedSummaryPlanSystems(SqlFinancialGraphOriginal original,
        IReadOnlyList<SummaryPlanClearTarget> members)
    {
        if (!(SupportsSummaryMainPlanWorkbook(original) || SupportsSummaryLegalAddendumPlanClear(original)) ||
            !ValidSummaryPlanTargets(original,members)) return false;
        var systems=members.Select(member=>member.Row.System).ToHashSet();
        if (systems.Any(system=>!original.Graph.Cells.TryGetValue(new(SqlWriteEntity.System,system,"contract_id"),out var owner) ||
            !owner.MatchesNative(original.Identity.ContractId))) return false;
        // Every selected system must be complete, with no children anywhere
        // in the graph. The exact native system_id of each target was already
        // proved above; one scan also excludes all missing members across
        // systems rather than rescanning the graph for each system.
        var ids=members.Select(member=>member.Row.Position).ToHashSet();
        return !original.Graph.Cells.Any(cell=>cell.Key.Entity==SqlWriteEntity.Position && cell.Value.Value is long id &&
            (cell.Key.Field=="parent_id" && ids.Contains(id) ||
             cell.Key.Field=="system_id" && systems.Contains(id) && !ids.Contains(cell.Key.Id)));
    }

    internal static SqlFinancialGraphCommand CreateSummaryPlanClear(SqlFinancialGraphOriginal original,
        IReadOnlyList<SummaryPlanClearTarget> selection, Guid operation, Guid session, long? linkedSystem = null,
        IReadOnlyList<SummaryPlanClearTarget>? linkedMembers = null)
    {
        if (!ValidSummaryPlanTargets(original, selection))
            throw new SqlWriteDependencyException("Недоступен исходный состав выбранных закупочных цен Сводной.");
        var targets = selection.OrderBy(target => target.Row.Position).ToArray();
        var factProof = targets;
        if (linkedSystem is long system)
        {
            factProof = linkedMembers?.OrderBy(member => member.Row.Position).ToArray() ?? targets;
            if (!MatchesLinkedSummaryPlanSystem(original, system, factProof) ||
                !targets.ToHashSet().IsSubsetOf(factProof))
                throw new SqlWriteDependencyException("Не подтверждён полный состав системы приложения или ДС.");
        }
        else
        {
            if (linkedMembers is not null || original.IsNumberedMain && targets.Length != 1)
                throw new SqlWriteDependencyException("Изменился полный состав системы номерного приложения.");
            if (original.Identity.Kind == "dop" && targets.Length != 1)
                throw new SqlWriteDependencyException("Для очистки закупочной цены в ДС выберите одну обычную позицию или полную систему.");
            if (SummaryPlanHasChildren(original, targets.Select(target => target.Row.Position).ToHashSet()))
                throw new SqlWriteDependencyException("Очистка закупочной цены требует обычных строк без комплектующих.");
        }

        // MAIN must prove the same relational identity as the estimate readback.
        // ApplyAndRecord rechecks it before writing and after the journal insert.
        if (SupportsSummaryLegalMainPriceClear(original))
            original = original with { EstimateCells = true };
        return CreateCellsCore(original, "purchase_price",
            targets.ToDictionary(target => target.Row.Position, _ => string.Empty),
            operation, session, nullActPriceIsZero: true, summaryPlan: factProof);
    }

    // Workbook values are suggestions only. Match all changed members to the owned
    // image; the single graph transaction protects their exact sorted procurement ranges.
    internal static SqlFinancialGraphCommand CreateSummaryPlanExchange(SqlSummaryPriceExchange.Source source,
        IReadOnlyDictionary<long,string> changes, Guid operation, Guid session)
    {
        var (basis,targets)=RequireSummaryPlanExchange(source,changes,includeAll:false);
        var wholePlan=source.ProtectWholePlan;
        var command=CreateCellsCore(basis,"purchase_price",changes,operation,session,nullActPriceIsZero:true,summaryPlan:targets,
            preserveLiteralFormulaMap:wholePlan);
        RequireExchangeGraph(command,source);
        return command;
    }

    private static (SqlFinancialGraphOriginal Basis,SummaryPlanClearTarget[] Targets) RequireSummaryPlanExchange(
        SqlSummaryPriceExchange.Source source,IReadOnlyDictionary<long,string> changes,bool includeAll,bool legalMixed=false)
    {
        if (source.PlanBasis is not { } basis || source.Transport is not null ||
            changes.Count > source.ChangeLimit || !includeAll && (changes.Count==0 ||
                source.Owner.StartsWith("mixed-plan:",StringComparison.Ordinal)) ||
            source.Rows.Length is < 1 or > SqlSummaryPriceExchange.MaxRows ||
            basis.Identity.ContractId!=source.Contract || basis.Identity.ObjectId!=source.Object ||
            basis.Identity.Form!=source.Form || basis.Graph.OwnerId!=basis.Identity.ContractId) throw Invalid();
        var owner=basis.Identity;
        var legalPlan=(!includeAll || legalMixed) && SqlSummaryPriceExchange.OnlyLegalPlanWorkbookOwner(basis);
        if (legalMixed && (!includeAll || !legalPlan)) throw Invalid();
        var factPlan=legalPlan && (legalMixed ? source.Rows.Any(r=>r.DisplayedFact.HasValue) :
            source.Owner.StartsWith(SqlSummaryPriceExchange.LegalFactPlanPrefix(owner.Kind),StringComparison.Ordinal));
        if (factPlan ? !source.Rows.Any(r=>r.DisplayedFact.HasValue) :
            (!includeAll || legalMixed) && source.Rows.Any(r=>r.SupplierProof is not null || r.DisplayedFact.HasValue)) throw Invalid();
        if (!legalPlan && (owner is not { Kind:"kp", Locked:false, Schema32Fixture:true, StageOf:null,
                AgreementId:null, BaseContractId:null, AnnexNumber:"", Form:"" or "kp" } ||
            owner.CompanyId.HasValue && (!includeAll || !SqlSummaryPriceExchange.OnlyIndependentCompanyOwner(basis))))
            throw Invalid();
        var all=includeAll || source.ProtectWholePlan;
        var ids=(all ? source.Rows.Select(r=>r.Id) : changes.Keys).ToHashSet();
        if (basis.Graph.Cells.Any(c=>c.Key.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine ||
                c.Key.Entity==SqlWriteEntity.Contract && c.Key.Id!=owner.ContractId ||
                c.Key.Entity==SqlWriteEntity.Position && c.Key.Field is ("parent_id" or "stage_src") &&
                c.Value.Value is long linked && ids.Contains(linked))) throw Invalid();

        var targets=new List<SummaryPlanClearTarget>(changes.Count);
        var procurements=new HashSet<long>();var suppliers=new Dictionary<long,string?>();var seen=0;
        long previous=0;
        foreach (var row in source.Rows)
        {
            // The very same order is consumed by the HOLDLOCK/receipt range reader.
            if (row.Id<=previous || row.ProcurementId is long pr && (pr<=0 || !procurements.Add(pr)) ||
                ((includeAll && !legalMixed) || factPlan) && !SqlSummaryPriceExchange.MixedPlanFactMatches(basis,row)) throw Invalid();
            if (row.SupplierProof is {SupplierId:long supplier} proof &&
                !(suppliers.TryAdd(supplier,proof.SupplierName) || suppliers[supplier]==proof.SupplierName)) throw Invalid();
            previous=row.Id;
            var edited=changes.TryGetValue(row.Id,out var input);
            if (!edited && !all) continue;
            if (edited && (input == string.Empty ? row.Price is null :
                !decimal.TryParse(input,System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture,out var amount) || amount>NumberText.MaxNumber ||
                decimal.Round(amount,6)!=amount || (decimal)(double)amount!=amount || SqlSummaryPriceExchange.PriceText(amount)!=input ||
                row.Price==amount)) throw Invalid();
            if (edited) seen++;
            var target=WorkbookPlanProof(source,row);
            if (!TryGetSummaryMaterialClearEvidence(basis,target.Row,"purchase_price",out var prior,out var formula) ||
                !prior.MatchesNative(row.Price is decimal before ? (object)(double)before : null) ||
                !formula.MatchesNative(row.PlanFormulaToken) || formula.Value is not null &&
                    !(legalPlan && SqlSummaryPriceExchange.MatchesLocalPlanFormula(basis,row.Id))) throw Invalid();
            targets.Add(target);
        }
        if (seen!=changes.Count || legalPlan && (targets.Count!=source.Rows.Length ||
            !MatchesLinkedSummaryPlanSystems(basis,targets))) throw Invalid();
        return (basis,targets.ToArray());
        static SqlWriteDependencyException Invalid() => new("Не подтверждены исходные плановые цены или факты по счёту. Ничего не изменено.");
    }

    private static SummaryPlanClearTarget WorkbookPlanProof(SqlSummaryPriceExchange.Source source,SqlSummaryPriceExchange.Row row) =>
        row.PlanProof with {IndependentRootOwner=source.ProtectWholePlan || source.LinkedLeafPlan?source.Contract:null,
            LinkedWorkbookLeaf=source.LinkedLeafPlan,
            OrdinaryKpIndependentRoot=!source.LinkedLeafPlan && source.ProtectWholePlan && source.PlanBasis?.Identity.Kind=="kp",
            IndependentMainAnnex=!source.LinkedLeafPlan && source.PlanBasis?.Identity is {Kind:"main"} main?main.AnnexNumber:null};

    internal static void RequireSummaryPlanExchangeSources(SqlConnection conn, SqlTransaction tx,
        SqlSummaryPriceExchange.Source source,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if (!source.IsPlan || source.Rows.Length is <1 or >SqlSummaryPriceExchange.MaxRows)
            throw new SqlWriteDependencyException("Недоступен исходный состав плановых цен.");
        foreach (var rows in source.Rows.Chunk(SqlPurchasePriceKeyCommand.MaxOwnedPositions))
            if (!ReadSummaryPlanClearFacts(conn,tx,rows.Select(r=>WorkbookPlanProof(source,r)).ToArray(),token,snapshot:true))
                throw new SqlWriteDependencyException("Изменился состав закупок. Обновите Сводную.");
    }

    private static IEnumerable<SqlWriteExpectation> SummaryPlanClearDependencies(IEnumerable<SummaryPlanClearTarget> targets,
        string idExpectation = "material_plan_procurement_id", long? unnumberedBase = null, SqlFinancialGraphOriginal? linked = null)
    {
        if (linked?.SummaryLink is { } link)
        {
            if (linked.Identity.StageOf is long full)
            {
                yield return new(new(SqlWriteEntity.Contract, full, "number"), SqlWriteValue.From(link.ParentNumber));
                yield return new(new(SqlWriteEntity.Contract, full, "annex_number"), SqlWriteValue.From(link.ParentAnnex));
            }
            if ((linked.Identity.BaseContractId ?? linked.Identity.ParentBaseId) is long parent)
                yield return new(new(SqlWriteEntity.Contract, parent, "annex_number"), SqlWriteValue.From(link.BaseAnnex));
        }
        if (unnumberedBase is long baseId)
            yield return new(new(SqlWriteEntity.Contract, baseId, "annex_number"), SqlWriteValue.From(""));
        var suppliers=new HashSet<long>();
        foreach (var target in targets)
        {
            yield return new(new(SqlWriteEntity.Position, target.Row.Position, idExpectation),
                SqlWriteValue.From(target.ProcurementId));
            if (target.IndependentRootOwner is long owner)
                yield return new(new(SqlWriteEntity.Position,target.Row.Position,"summary_plan_independent_root_owner"),SqlWriteValue.From(owner));
            if(target.LinkedWorkbookLeaf)
                yield return new(new(SqlWriteEntity.Position,target.Row.Position,"summary_plan_linked_leaf"),SqlWriteValue.From(true));
            if (target.ProcurementId is long procurement)
            {
                yield return new(new(SqlWriteEntity.Procurement, procurement, "cost_price"), SqlWriteValue.From(target.SupplierProof?.NativeInvoiceFact));
                if (target.SupplierProof is { } proof)
                {
                    yield return new(new(SqlWriteEntity.Procurement,procurement,"supplier_id"),SqlWriteValue.From(proof.SupplierId));
                    yield return new(new(SqlWriteEntity.Procurement,procurement,"source"),SqlWriteValue.From(proof.Source));
                    yield return new(new(SqlWriteEntity.Position,target.Row.Position,"catalog_item_id"),SqlWriteValue.From(proof.CatalogId));
                    if (proof.SupplierId is long supplier && suppliers.Add(supplier))
                        yield return new(new(SqlWriteEntity.Supplier,supplier,"name"),SqlWriteValue.From(proof.SupplierName));
                }
            }
        }
    }

    // One typed batch probes each indexed key, including absent procurement.
    // TOP(2) makes an ambiguous existing row fail the same exact sequence check.
    private static string SummaryPlanFactColumns(bool includeSupplier) => "pr.id, pr.cost_price" +
        (includeSupplier ? ", pr.supplier_id, pr.source, pr.supplier_name" : "");

    // Shared range and exact duplicate protection for clear, single-plan
    // workbook and mixed root+procurement proof. Supplier names are read
    // only when the book actually freezes existing procurement.
    private static string SummaryPlanFactApply(string position,bool snapshot,bool includeSupplier) =>
        "OUTER APPLY (SELECT TOP(2) native.id,native.cost_price" +
        (includeSupplier ? ",native.supplier_id,native.source,sup.name AS supplier_name" : "") +
        " FROM dbo.procurement AS native " + (snapshot ? "" : "WITH (HOLDLOCK,FORCESEEK)") +
        (includeSupplier ? " LEFT JOIN dbo.suppliers AS sup" + (snapshot ? "" : " WITH(HOLDLOCK)") +
            " ON sup.id=native.supplier_id" : "") + " WHERE native.position_id="+position+") AS pr";

    internal static string SummaryPlanClearFactsSql(bool snapshot,bool includeSupplier=false,bool independentRoot=false,string? mainAnnex=null,bool ordinaryKp=false,bool linkedWorkbookLeaf=false)
    {
        var hold=snapshot?"":" WITH(HOLDLOCK)";
        var position="selected.n.value('@id','bigint')";
        return "SELECT "+position+", "+SummaryPlanFactColumns(includeSupplier)+
            (independentRoot?",p.extra_json"+(includeSupplier?",p.catalog_item_id":""):"")+
            "\nFROM @positions.nodes('/p/i') AS selected(n)\n"+
            (independentRoot?$"JOIN dbo.positions p{hold} ON p.id={position} JOIN dbo.systems sy{hold} ON sy.id=p.system_id " +
                $"JOIN dbo.contracts c{hold} ON c.id=sy.contract_id\n":"")+
            SummaryPlanFactApply(position,snapshot,includeSupplier)+
            (linkedWorkbookLeaf? $"\nWHERE c.id=@owner AND c.locked=0 AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 " +
                $"AND NOT EXISTS(SELECT 1 FROM dbo.positions child{hold} WHERE child.parent_id=p.id)":
            independentRoot?"\nWHERE c.id=@owner AND c.kind="+(mainAnnex is not null?"N'main'":ordinaryKp?"N'kp'":"N'dop'")+
                " AND c.locked=0 AND c.stage_of IS NULL AND p.out_of_kp=0 "+
                (mainAnnex is null?"":"AND c.base_contract_id IS NULL AND DATALENGTH(c.annex_number) "+
                    (mainAnnex.Length==0?"=0 ":"BETWEEN 2 AND 400 ")+
                    "AND CONVERT(varbinary(400),c.annex_number)=CONVERT(varbinary(400),@annex) ")+
                (ordinaryKp?"AND c.base_contract_id IS NULL AND c.agreement_id IS NULL AND c.company_id IS NULL AND DATALENGTH(c.annex_number)=0 AND c.form IN (N'',N'kp') ":"")+
                SqlPlainPositionRead.IndependentRootWithoutProcurement(!snapshot):"")+
            "\nORDER BY "+position+";";
    }

    private static bool ReadSummaryPlanClearFacts(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<SummaryPlanClearTarget> targets, CancellationToken token, bool snapshot)
    {
        var owner=targets.FirstOrDefault()?.IndependentRootOwner;
        var supplier=targets.Any(t=>t.SupplierProof is not null);
        var mainAnnex=targets.FirstOrDefault()?.IndependentMainAnnex;
        var ordinaryKp=targets.FirstOrDefault()?.OrdinaryKpIndependentRoot==true;
        var linkedWorkbookLeaf=targets.FirstOrDefault()?.LinkedWorkbookLeaf==true;
        if (targets.Any(t=>t.IndependentRootOwner!=owner || t.IndependentMainAnnex!=mainAnnex ||
                t.OrdinaryKpIndependentRoot!=ordinaryKp || t.LinkedWorkbookLeaf!=linkedWorkbookLeaf) ||
            linkedWorkbookLeaf && (!owner.HasValue || ordinaryKp || mainAnnex is not null || supplier) ||
            owner is <=0 || mainAnnex is not null && (!owner.HasValue || mainAnnex.Length>200 || ordinaryKp) ||
            ordinaryKp && !owner.HasValue)
            throw new SqlWriteDependencyException("Изменился исходный состав обычных строк книги закупочных цен.");
        using var command = new SqlCommand(SummaryPlanClearFactsSql(snapshot,supplier,owner.HasValue,mainAnnex,ordinaryKp,linkedWorkbookLeaf), conn, tx);
        if (owner.HasValue) command.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner.Value;
        if (mainAnnex is not null) command.Parameters.Add("@annex",SqlDbType.NVarChar,200).Value=mainAnnex;
        command.Parameters.Add("@positions", SqlDbType.Xml).Value = new XElement("p",
            targets.Select(target => new XElement("i", new XAttribute("id", target.Row.Position))))
            .ToString(SaveOptions.DisableFormatting);
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        return IsExactSummaryPlanClearFacts(reader, targets);
    }

    internal static bool IsExactSummaryPlanClearFacts(IDataReader reader, IReadOnlyList<SummaryPlanClearTarget> targets)
    {
        var budget=new SqlFeedProjectionBudget();
        var supplier=targets.Any(t=>t.SupplierProof is not null);
        var extra=supplier?6:3;
        foreach (var target in targets)
        {
            if (!reader.Read() || reader.GetInt64(0) != target.Row.Position ||
                !MatchesSummaryPlanFact(reader,1,target) ||
                target.IndependentRootOwner.HasValue && (reader.FieldCount!=(supplier?8:4) ||
                    reader is not System.Data.Common.DbDataReader native || !IsOrdinaryQuantityRow(native,budget,extra) ||
                    target.SupplierProof is { } proof &&
                    proof.CatalogId!=(reader.IsDBNull(extra+1)?null:SqlInteger.ReadInt64(reader,extra+1)))) return false;
        }
        return !reader.Read() && !reader.NextResult();
    }

    private static bool MatchesSummaryPlanFact(IDataRecord reader,int ordinal,SummaryPlanClearTarget target)
    {
        if (!SqlWriteValue.From(target.SupplierProof?.NativeInvoiceFact).MatchesNative(
                reader.IsDBNull(ordinal+1)?null:reader.GetDouble(ordinal+1)) ||
            (reader.IsDBNull(ordinal)?(long?)null:SqlInteger.ReadInt64(reader,ordinal))!=target.ProcurementId) return false;
        if (target.SupplierProof is not { } proof) return true;
        if (reader.FieldCount<ordinal+5 || reader.IsDBNull(ordinal) || reader.IsDBNull(ordinal+3)) return false;
        return proof.MatchesProcurement(SqlInteger.ReadInt64(reader,ordinal),
            SqlWriteValue.From(reader.IsDBNull(ordinal+2)?null:SqlInteger.ReadInt64(reader,ordinal+2)),
            SqlWriteValue.From(reader.GetString(ordinal+3)),
            reader.IsDBNull(ordinal+4)?null:reader.GetString(ordinal+4));
    }

    private static void RequireSummaryPlanClearFacts(SqlConnection conn, SqlTransaction tx, SummaryPlanClearTarget[] targets)
    {
        if (!ReadSummaryPlanClearFacts(conn, tx, targets, default, snapshot: false))
            throw new SqlWriteDependencyException("Появился факт по счёту или изменилась строка закупки. Цены не сохранены.");
    }

    internal bool MatchesSummaryPlanClearReadback(SqlConnection conn, SqlTransaction tx, CancellationToken token, SqlFinancialGraphOriginal? captured = null)
    {
        if (summaryPlanClear is null) return true;
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (original.SummaryLink is not null)
        {
            try
            {
                if (captured is null) RequirePlanIdentity(conn, tx, token);
                else if (captured.Identity != original.Identity || captured.SummaryLink != original.SummaryLink ||
                    captured.FixtureNonce != FixtureNonce) return false;
            }
            catch (SqlWriteDependencyException) { return false; }
        }
        else if (IsSummaryAddendumPlanClear)
            try
            {
                if (SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn, tx, original.Identity.ContractId, token,
                    ordinaryAddendumBase: true) != original.Identity) return false;
            }
            catch (SqlWriteDependencyException) { return false; }
        return ReadSummaryPlanClearFacts(conn, tx, summaryPlanClear, token, snapshot: true) &&
            (mixedTransport is null || mixedTransport.Command.MatchesLegalMixedTransportReadback(conn,tx,mixedTransport.After,token));
    }

    internal bool MatchesSummaryPlanClearProjection(CostSummaryData data)
    {
        if (summaryPlanClear is null) return false;
        var rows = data.Rows.ToLookup(row => row.Id);
        var children = data.PlanComponents.ToLookup(c => c.Id);
        return summaryPlanClear.All(target => target.Parent is long parent
            ? children[target.Row.Position].Take(2).ToArray() is [{ Fact: false } child] &&
                child.Parent == parent && child.System == target.Row.System && child.Procurement == target.ProcurementId
            : rows[target.Row.Position].Take(2).ToArray() is
            [{ ProcurementIdentityKnown: true } row] && row.NativeProcurementId == target.ProcurementId &&
                row.Fact==(target.SupplierProof?.NativeInvoiceFact.HasValue==true) &&
                SqlSummaryPriceExchange.MatchesMixedFactPrice(target.SupplierProof?.NativeInvoiceFact,row.FactPrice) &&
                (target.SupplierProof is null || row.Supplier==(target.SupplierProof.SupplierName??"")));
    }
}
