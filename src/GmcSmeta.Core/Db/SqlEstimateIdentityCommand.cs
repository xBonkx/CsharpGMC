using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

// Name/unit own the catalog assignment, never the dictionary entry. Area
// writes also own the changed summary quantity, rather than a document copy.
internal sealed partial class SqlEstimateIdentityCommand : ISqlWriteAdapter
{
    public string Kind => this.field is "qty" or "area_manual" ? SqlPurchasePriceKeyCommand.FixtureKind : SqlSchema32NoteCommand.CommandKind;
    internal string Nonce => original.Nonce;
    internal SqlWriteIntent Intent { get; }
    private readonly SqlEstimateIdentityOriginal original;
    private readonly string field;
    private readonly long[] selected;
    private readonly HashSet<long> selectedIds;
    private readonly HashSet<long> summaryParents;
    private readonly IReadOnlyDictionary<long, Row> before;
    private readonly IReadOnlyDictionary<long, Row> after;
    private readonly string? groupKey;
    private readonly (string Name, string Unit)? summaryGroupKey;
    internal bool IsSummaryGroupText { get; }
    internal bool IsCostTabRootText { get; }
    internal bool IsCostTabFamilyText => IsCostTabRootText && excelReplacementFamily is not null;
    internal long? RetainedCatalogId { get; }
    private bool IsCostTabKindChange => IsCostTabRootText && this.field=="name" &&
        EstimateStatistics.IsWorkName(before[selected[0]].Name.Value as string ?? "") !=
        EstimateStatistics.IsWorkName(after[selected[0]].Name.Value as string ?? "");
    // The existing independent-company DML/readback guard also owns a typed
    // same-kind label whose financial Snapshot proved procurement absence.
    // Do not infer this role from an arbitrary cost-tab text command.
    internal bool RequiresCompanyAbsentProcurement { get; }
    internal bool RequiresCompanyCostTabLeaf => (IsCostTabKindChange || RequiresCompanyAbsentProcurement) && !IsCostTabFamilyText &&
        original.Owner.CompanyId is >0 && original.Owner.Form is ("" or "kp");
    internal bool RequiresStandaloneCostTabLeaf => IsCostTabKindChange && !IsCostTabFamilyText &&
        original.Owner.CompanyId is null && original.Owner.Form is ("" or "kp");
    // Forward DML reuses the already validated editor literal/formula; native FLOAT
    // remains the authoritative value in the intent, SQL parameter and receipt.
    internal string? ForwardQuantityInput { get; private init; }
    private readonly SqlWriteGeneratedIds.RequestIdentity? previous;
    private readonly ScopedExcelQuantityBatchEvidence? excelQuantity;
    private bool IsExcelReplacement => this.field == ExcelReplaceKind;
    internal bool IsExcelReplacementHistory => IsExcelReplacement || resize is not null;
    internal bool MatchesExcelReplacementOwner(SqlEstimateIdentityOriginal current) => IsExcelReplacementHistory &&
        current.Nonce==original.Nonce && current.Owner==original.Owner;
    private readonly SqlSectionOrderOriginal? excelReplacementSections;
    private readonly ExcelReplacementFamily? excelReplacementFamily;
    private readonly IReadOnlyDictionary<long,ExcelReplacementFamily>? summaryGroupFamilies;
    private readonly SummaryGroupDraftWitness? summaryGroupDraft;
    private bool SummaryGroupKindChange => IsSummaryGroupText && this.field=="name" && selected.Any(id=>
        EstimateStatistics.IsWorkName(before[id].Name.Value as string??"")!=EstimateStatistics.IsWorkName(after[id].Name.Value as string??""));

    private SqlEstimateIdentityCommand(SqlEstimateIdentityOriginal original, string field, long[] selected,
        IReadOnlyDictionary<long, Row> before, IReadOnlyDictionary<long, Row> after, string? groupKey,
        Guid operation, Guid session, SqlWriteGeneratedIds.RequestIdentity? previous = null,
        bool costTabRootText = false, ScopedExcelQuantityBatchEvidence? excelQuantity = null,
        SqlSectionOrderOriginal? excelReplacementSections = null, ExcelReplacementFamily? excelReplacementFamily = null,
        LinkedQuantitySeries? linkedQuantity = null, (string Name, string Unit)? summaryGroupKey = null,
        bool summaryGroupText = false,ExcelReplacementTerms? excelReplacementTerms=null,
        IReadOnlyDictionary<long,ExcelReplacementFamily>? summaryGroupFamilies=null,SummaryGroupDraftWitness? summaryGroupDraft=null,
        bool retainCatalog=false,bool companyAbsentProcurement=false,LinkedRetainedLabelWitness? linkedRetainedLabel=null,LinkedExistingKeyLabelWitness? linkedExistingKeyLabel=null,LinkedNewKeyLabelWitness? linkedNewKeyLabel=null)
    {
        this.linkedQuantity=linkedQuantity;
        this.linkedRetainedLabel=linkedRetainedLabel;
        this.linkedExistingKeyLabel=linkedExistingKeyLabel;
        this.linkedNewKeyLabel=linkedNewKeyLabel;
        this.original = original; this.field = field; this.selected = selected;
        this.before = before; this.after = after; this.groupKey = groupKey; this.previous = previous;
        this.summaryGroupKey = summaryGroupKey; IsSummaryGroupText = summaryGroupText;
        this.excelQuantity = excelQuantity;
        this.excelReplacementSections = excelReplacementSections;
        this.excelReplacementFamily = excelReplacementFamily;
        this.excelReplacementTerms = excelReplacementTerms;
        this.summaryGroupFamilies = summaryGroupFamilies;
        this.summaryGroupDraft=summaryGroupDraft;
        IsCostTabRootText = costTabRootText;
        RequiresCompanyAbsentProcurement=companyAbsentProcurement;
        if(companyAbsentProcurement && (!RequiresCompanyCostTabLeaf || !original.EstimateCells || selected.Length!=1 ||
            !IsCostTabRootText || field is not ("name" or "unit")))
            throw new SqlWriteDependencyException("Exact independent company label required.");
        selectedIds = selected.ToHashSet();
        summaryParents = selected.Select(id => before[id].Parent).OfType<long>()
            .Where(id => SqlEstimateIdentityOriginal.Summary(before[id])).ToHashSet();
        var changes = before.Values.SelectMany(row => OwnedFields(row.Id).Select(f =>
            new SqlWriteChange(Target(row.Id, f), Value(row, f), Value(after[row.Id], f))))
            .Concat(excelReplacementTerms?.ActChanges??[]).ToArray();
        var dependencies = original.Owner.Dependencies().Concat(before.Values.SelectMany(row =>
            EvidenceFields(row.Id).Where(f => !OwnedFields(row.Id).Contains(f) &&
                !(f == "catalog_item_id" && previous is not null && selectedIds.Contains(row.Id)))
                .Select(f => new SqlWriteExpectation(Target(row.Id, f), Value(row, f)))));
        if (IsSummaryGroupText)
            dependencies = dependencies.Concat(selected.Select(id => summaryGroupFamilies is {} families && families.TryGetValue(id,out var familyProof)
                ? new SqlWriteExpectation(Target(id,"summary_identity_family"),SqlWriteValue.From(familyProof.Digest))
                : new SqlWriteExpectation(Target(id, "summary_identity_leaf"), SqlWriteValue.From(true))));
        if(summaryGroupDraft is {} draft)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,original.Owner.ContractId,"summary_identity_draft_acts"),SqlWriteValue.From(draft.Digest)));
        if (IsCostTabRootText && !IsCostTabFamilyText)
            dependencies = dependencies.Append(new(Target(selected[0], "cost_tab_identity_leaf"), SqlWriteValue.From(true)));
        if (retainCatalog)
        {
            if (!IsCostTabRootText || field!="name" || selected is not [var id] || !PlainTextNumberOwner(original) ||
                before[id] is not {Manual.Value:null,Catalog.Value:long bound,Name.Value:string oldName} row || bound<=0 ||
                after[id].Name.Value is not string newName || string.IsNullOrWhiteSpace(oldName) ||
                Catalog.Key(oldName,row.Unit.Value as string)!=Catalog.Key(newName,row.Unit.Value as string) ||
                EstimateStatistics.IsWorkName(oldName) || EstimateStatistics.IsWorkName(newName) ||
                Area.AutoArea(oldName,row.Unit.Value as string).Value is not null ||
                Area.AutoArea(newName,row.Unit.Value as string).Value is not null)
                throw new SqlWriteDependencyException("Изменение номенклатуры требует обновления Материалов.");
            RetainedCatalogId=bound;
            dependencies=dependencies.Append(new(Target(id,"cost_tab_retained_catalog"),row.Catalog));
        }
        if(linkedRetainedLabel is {} retained)
        {
            if(retainCatalog||costTabRootText||companyAbsentProcurement||selected is not [var id]||before.Count!=1||after.Count!=1||
                groupKey is not null||summaryGroupText||summaryGroupKey is not null||summaryGroupFamilies is not null||summaryGroupDraft is not null||
                excelQuantity is not null||excelReplacementSections is not null||excelReplacementFamily is not null||excelReplacementTerms is not null||
                linkedQuantity is not null||field is not ("name" or "unit")||!retained.Matches(original,field,before[id],after[id]))
                throw new SqlWriteDependencyException("Exact linked retained spelling required.");
            RetainedCatalogId=retained.Bound;
            dependencies=dependencies.Append(new(Target(id,"estimate_linked_retained_catalog"),SqlWriteValue.From(retained.Bound)))
                .Append(new(Target(id,"estimate_linked_retained_pair"),SqlWriteValue.From(retained.Digest())));
        }
        if(linkedExistingKeyLabel is {} existingKey)
        {
            if(retainCatalog||linkedRetainedLabel is not null||costTabRootText||companyAbsentProcurement||selected is not [var id]||before.Count!=1||after.Count!=1||
                groupKey is not null||summaryGroupText||summaryGroupKey is not null||summaryGroupFamilies is not null||summaryGroupDraft is not null||
                excelQuantity is not null||excelReplacementSections is not null||excelReplacementFamily is not null||excelReplacementTerms is not null||
                linkedQuantity is not null||field is not ("name" or "unit")||!existingKey.Matches(original,field,before[id],after[id]))
                throw new SqlWriteDependencyException("Exact linked existing-key name required.");
            dependencies=dependencies.Append(new(Target(id,"estimate_linked_existing_old_catalog"),SqlWriteValue.From(existingKey.OldId)))
                .Append(new(Target(id,"estimate_linked_existing_new_catalog"),SqlWriteValue.From(existingKey.NewId)))
                .Append(new(Target(id,"estimate_linked_existing_pair"),SqlWriteValue.From(existingKey.Digest())));
        }
        if(linkedNewKeyLabel is {} newKey)
        {
            if(retainCatalog||linkedRetainedLabel is not null||linkedExistingKeyLabel is not null||costTabRootText||companyAbsentProcurement||
                selected is not [var id]||before.Count!=1||after.Count!=1||groupKey is not null||summaryGroupText||summaryGroupKey is not null||
                summaryGroupFamilies is not null||summaryGroupDraft is not null||excelQuantity is not null||excelReplacementSections is not null||
                excelReplacementFamily is not null||excelReplacementTerms is not null||linkedQuantity is not null||field!="name"||
                !newKey.Matches(original,field,before[id],after[id],history:previous is not null))
                throw new SqlWriteDependencyException("Exact linked new-key name required.");
            dependencies=dependencies.Append(new(Target(id,"estimate_linked_new_key_old_catalog"),SqlWriteValue.From(newKey.OldId)))
                .Append(new(Target(id,"estimate_linked_new_key_name"),SqlWriteValue.From(newKey.NewKey)))
                .Append(new(Target(id,"estimate_linked_new_key_pair"),SqlWriteValue.From(newKey.Digest())))
                .Append(new(Target(id,newKey.CreatedId is not null?"estimate_linked_new_key_created_catalog":"estimate_linked_new_key_absent"),
                    newKey.CreatedId is long created?SqlWriteValue.From(created):SqlWriteValue.From(true)));
        }
        if (RequiresCompanyCostTabLeaf)
            dependencies = dependencies.Append(new(Target(selected[0],"cost_tab_company_independent_leaf"),SqlWriteValue.From(true)));
        if (RequiresStandaloneCostTabLeaf)
            dependencies = dependencies.Append(new(Target(selected[0],"cost_tab_standalone_independent_leaf"),SqlWriteValue.From(true)));
        if (IsCostTabKindChange && !IsCostTabFamilyText)
        {
            if (!RequiresCompanyCostTabLeaf && !RequiresStandaloneCostTabLeaf)
                throw new SqlWriteDependencyException("Изменить вид можно только у проверенной обычной позиции КП.");
            dependencies = dependencies.Append(new(Target(selected[0],"cost_tab_kind_empty_components"),SqlWriteValue.From(true)))
                .Append(new(Target(selected[0],"cost_tab_kind_empty_procurement"),SqlWriteValue.From(true)));
        }
        if (excelQuantity is { } excel)
            dependencies = dependencies.Append(new(new(SqlWriteEntity.Contract, original.Owner.ContractId, "excel_quantity_file"),
                    SqlWriteValue.From(excel.FileFingerprint)))
                .Append(new(new(SqlWriteEntity.Contract, original.Owner.ContractId, "excel_quantity_plan"),
                    SqlWriteValue.From(excel.PlanId)));
        if(excelQuantity?.ReviewedFamilyDigest is {} reviewedExcel)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,original.Owner.ContractId,"excel_reviewed_family"),
                SqlWriteValue.From(reviewedExcel)));
        if (excelReplacementSections is { } sections)
            dependencies = dependencies.Concat(sections.Entries.SelectMany(entry => new SqlWriteExpectation[]
            {
                new(new(SqlWriteEntity.System,entry.Id,"order"),SqlWriteValue.From(entry.Order)),
                new(new(SqlWriteEntity.System,entry.Id,"parent_id"),SqlWriteValue.From(entry.ParentId)),
                new(new(SqlWriteEntity.System,entry.Id,"stage_sys_src"),SqlWriteValue.From(entry.StageSource))
            }));
        if(excelReplacementTerms is { } replacementTerms)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,original.Owner.ContractId,"excel_replace_terms"),
                SqlWriteValue.From(replacementTerms.Digest)));
        if (excelReplacementFamily is { } family)
            dependencies = dependencies.Append(new(Target(selected[0], "excel_replace_family"), SqlWriteValue.From(family.Digest)));
        if (linkedQuantity is not null)
        {
            if (field!="qty" || selected.Length!=1 || before.Count!=1 || after.Count!=1 || groupKey is not null ||
                costTabRootText || excelQuantity is not null || excelReplacementSections is not null || excelReplacementFamily is not null)
                throw new SqlWriteDependencyException("One exact linked independent quantity required.");
            dependencies=dependencies.Concat(linkedQuantity.Dependencies(selected[0]));
        }
        if (previous is { } history)
            dependencies = dependencies.Append(new(Target(selected[0], "identity_history_operation"), SqlWriteValue.From(history.OperationId.ToString("N"))))
                .Append(new(Target(selected[0], "identity_history_fingerprint"), SqlWriteValue.From(history.RequestFingerprint)));
        Intent = new(operation, session, Kind, changes, dependencies,
            selected.Length > 1 ? Guid.NewGuid() : null, original.Owner.ProtocolEpoch);
    }

    private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Position, id, field);
    private static SqlWriteValue Value(Row row, string field) => field switch
    {
        "name" => row.Name, "unit" => row.Unit, "catalog_item_id" => row.Catalog,
        "price" => row.Price, "purchase_price" => row.Purchase, "order" => row.Order,
        "work_cost" => row.WorkCost, "work_sell" => row.WorkSell,
        "qty" => row.Quantity, "area_manual" => row.Manual, "extra_json" => row.Extra,
        "formulas" => row.Formulas,
        "formula_qty" => SqlFormulaKeyEvidence.Read(row.Formulas, "qty"),
        "system_id" => SqlWriteValue.From(row.System), "parent_id" => SqlWriteValue.From(row.Parent),
        "stage_src" => SqlWriteValue.From(row.StageSource), "out_of_kp" => SqlWriteValue.From(row.Outside),
        "stage_source_owner" => SqlWriteValue.From(row.SourceOwner),
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    private IEnumerable<string> OwnedFields(long id)
    {
        if (IsExcelReplacement)
        {
            foreach (var column in ReplacementFields(before[id]))
                if (!(column=="catalog_item_id" && GeneratedExcelCatalog(id)) &&
                    !Value(before[id], column).Equals(Value(after[id], column))) yield return column;
            yield break;
        }
        if (excelQuantity is not null)
        {
            yield return "qty";
            yield return "extra_json";
            yield break;
        }
        if (selectedIds.Contains(id)) yield return field;
        if (selectedIds.Contains(id) && field == "qty") yield return "formula_qty";
        if (!(selectedIds.Contains(id) && field == "qty") && !before[id].Quantity.Equals(after[id].Quantity)) yield return "qty";
    }

    private IEnumerable<string> EvidenceFields(long id)
    {
        foreach (var f in new[] { "system_id", "parent_id", "stage_src", "stage_source_owner", "out_of_kp", "name", "unit", "extra_json" })
            yield return f;
        if (IsExcelReplacement)
        {
            foreach (var field in ReplacementFields(before[id])) if (field is not ("name" or "unit")) yield return field;
            yield return "order";
            yield return "area_manual";
            yield break;
        }
        if (excelQuantity is not null)
        {
            yield return "catalog_item_id";
            yield return "area_manual";
            yield return "formulas";
            yield return "qty";
            yield break;
        }
        if (selectedIds.Contains(id) && field is ("name" or "unit")) yield return "catalog_item_id";
        // Only a summary calculation depends on sibling quantities/overrides.
        if (before[id].Parent is long parent && summaryParents.Contains(parent) || summaryParents.Contains(id))
        {
            yield return "qty"; yield return "area_manual";
        }
        else if (selectedIds.Contains(id) && field == "area_manual") yield return "area_manual";
        if (selectedIds.Contains(id) && field == "qty") { yield return "qty"; yield return "formula_qty"; }
        // The narrow linked literal must keep the actual catalog, area and
        // physical map, even though its receipt owns only qty/formula_qty.
        if (linkedQuantity is not null && selectedIds.Contains(id))
        { yield return "catalog_item_id"; yield return "area_manual"; yield return "formulas"; }
        if (IsCostTabRootText || IsSummaryGroupText) yield return "formulas";
        if (IsCostTabFamilyText || IsSummaryGroupText && (summaryGroupFamilies?.ContainsKey(id)==true || summaryGroupDraft?.Linked==true)) yield return "qty";
    }

    internal static SqlEstimateIdentityCommand Create(SqlEstimateIdentityOriginal original, string field,
        IEnumerable<long> targets, string input, Guid operation, Guid session, string? groupKey = null) =>
        CreateCore(original, field, targets, input, operation, session, groupKey, costTabRootText: false);

    // Selected-cell presentation only. The same identity command may also
    // own an area parent's quantity; never project that or advance Undo from
    // this display token. A forward literal/formula is the real intent.
    internal SqlWriteChange? PreparedEstimateQuantity(SqlEstimateIdentityOriginal displayed,EstimateDocument source,EstimateRow row)
    {
        if(field!="qty" || previous is not null || ForwardQuantityInput is null || excelQuantity is not null ||
            !ReferenceEquals(displayed,original) || selected is not [var id] || id!=row.Id || groupKey is not null ||
            Intent.AtomicGroupId is not null || source.ContractId!=original.Owner.ContractId || source.Locked || original.Owner.Locked ||
            row.IsSystem || row.OutOfKp || row.IsAreaSummary || row.SortKey<0 || row.SortKey>=source.Rows.Count ||
            !ReferenceEquals(source.Rows[row.SortKey],row) ||
            !original.Rows.TryGetValue(id,out var native) || native!=before[id] ||
            row.SystemId!=native.System || row.IsSub!=native.Parent.HasValue || (long?)row.ParentPositionId!=native.Parent ||
            row.Name!=(native.Name.Value as string??"") || row.Unit!=(native.Unit.Value as string??"") ||
            Intent.Changes.SingleOrDefault(c=>c.Target==Target(id,"qty")) is not {} quantity ||
            Intent.Changes.SingleOrDefault(c=>c.Target==Target(id,"formula_qty")) is not {} formula ||
            !quantity.Expected.Equals(native.Quantity) || !quantity.Desired.Equals(after[id].Quantity) ||
            row.NativeReadValues is not {} raw || !raw.MatchesSaleBefore("qty",quantity.Expected) ||
            quantity.Expected.Value is not (null or double) || quantity.Desired.Value is not (null or double) ||
            (quantity.Expected.Value is double old ? Money.FromDouble(old) : 0m)!=row.Qty)return null;
        try
        {
            return SqlFormulaKeyEvidence.Read(native.Formulas,"qty").Equals(formula.Expected) &&
                SqlFormulaKeyEvidence.Read(SqlWriteValue.From(row.Formulas),"qty").Equals(formula.Expected) &&
                SqlFormulaKeyEvidence.Read(after[id].Formulas,"qty").Equals(formula.Desired) ? quantity : null;
        }
        catch(InvalidDataException) { return null; }
    }

    internal static bool SupportsCostTabRootText(SqlEstimateIdentityOriginal original, long position, string field) =>
        field is ("name" or "unit") &&
        original.Owner is { Schema32Fixture: true, Kind: "kp", Locked: false, StageOf: null,
            AgreementId: null, BaseContractId: null, AnnexNumber: "" } &&
        original.Supports(position, field) &&
        original.Rows[position] is { Parent: null, StageSource: null, SourceOwner: null } source &&
        !SqlEstimateIdentityOriginal.Summary(source);

    internal bool MatchesCompanyRenamePreview(SqlFinancialGraphOriginal company,CostSummaryRow row) =>
        RequiresCompanyCostTabLeaf && selected[0]==row.Id &&
        SqlServerCostSummary.MatchesSummaryCompanyRenameSource(original,company,row.Id,row.SystemId,row.Name,row.Unit) &&
        row.Qty==(original.Rows[row.Id].Quantity.Value is double q ? Money.FromDouble(q) : 0m);

    // The existing estimate writer includes a component's parent as a read witness.
    // Two sibling edits only share that read; an area-summary family instead owns
    // sibling quantities and may rewrite the parent, so keep its single-command route.
    internal static bool SupportsEstimateTextBurst(SqlEstimateIdentityOriginal original, long id, string field)
    {
        if (!original.EstimateCells || field is not ("name" or "unit") ||
            original.Owner is not { Schema32Fixture: true, Locked: false, Kind: "kp" or "main" or "dop" } ||
            !original.Supports(id, field) || original.HasChildren(id)) return false;
        var row = original.Rows[id];
        return !SqlEstimateIdentityOriginal.Summary(row) &&
            (row.Parent is not long parent || !SqlEstimateIdentityOriginal.Summary(original.Rows[parent]));
    }

    internal static SqlEstimateIdentityCommand CreateCostTabRootText(SqlEstimateIdentityOriginal original, long position,
        string field, string input, Guid operation, Guid session, bool retainCatalog=false)
    {
        if (!SupportsCostTabRootText(original, position, field) || original.HasChildren(position))
            throw new SqlWriteDependencyException("Изменить название или единицу можно только у отдельной строки КП.");
        return CreateCore(original, field, [position], input, operation, session, null, costTabRootText: true,retainCatalog:retainCatalog);
    }

    // No absent-procurement capability can be requested by the generic text
    // writer. Only the exact FinancialRootSeries/native owner issues it.
    internal static SqlEstimateIdentityCommand CreateFinancialRootText(SqlEstimateIdentityOriginal original,
        SqlFinancialGraphOriginal graph,SqlFinancialGraphCommand.FinancialRootSeries series,long position,string field,
        string input,Guid operation,Guid session)
    {
        if(!series.MatchesIdentityOriginal(graph,original,position,field))
            throw new SqlWriteDependencyException("Exact financial root identity required.");
        var absent=series.Operands[position].ProcurementId is null;
        return CreateCore(original,field,[position],input,operation,session,null,costTabRootText:true,
            companyAbsentProcurement:absent);
    }

    private static SqlEstimateIdentityCommand CreateCore(SqlEstimateIdentityOriginal original, string field,
        IEnumerable<long> targets, string input, Guid operation, Guid session, string? groupKey, bool costTabRootText,
        ExcelReplacementFamily? family = null,LinkedQuantitySeries? linkedQuantity = null,Row? confirmedRoot=null,
        (string Name, string Unit)? summaryGroupKey = null,IReadOnlyDictionary<long,ExcelReplacementFamily>? summaryGroupFamilies=null,SummaryGroupDraftWitness? summaryGroupDraft=null,
        bool retainCatalog=false,bool companyAbsentProcurement=false,LinkedRetainedLabelWitness? linkedRetainedLabel=null,LinkedExistingKeyLabelWitness? linkedExistingKeyLabel=null,LinkedNewKeyLabelWitness? linkedNewKeyLabel=null)
    {
        var selected = targets.Take(EstimateDragPlan.MaxPositions + 1).Order().ToArray();
        if (selected.Length is < 1 or > EstimateDragPlan.MaxPositions || selected.Distinct().Count() != selected.Length ||
            selected.Any(id => !original.Supports(id, field)) || field is ("area_manual" or "qty") && selected.Length != 1)
            throw new SqlWriteDependencyException("Недоступен полный исходный состав правки КП.");
        if (groupKey is not null && !original.Group(groupKey).SequenceEqual(selected))
            throw new SqlWriteDependencyException("Изменился состав отображённой группы КП.");
        if (selected.Length > 1 && groupKey is null && summaryGroupKey is null)
            throw new SqlWriteDependencyException("Групповой ввод требует точную отображённую группу.");
        var rows = selected.ToDictionary(id => id, id => original.Rows[id]);
        if(confirmedRoot is {} root)
        {
            if(selected is not [var rootId] || root.Id!=rootId || root.Parent is not null || field is not ("name" or "unit") ||
                groupKey is not null || family is not null || linkedQuantity is not null)
                throw new SqlWriteDependencyException("Exact detached ordinary root required.");
            rows[rootId]=root;
        }
        foreach (var parent in selected.Select(id => original.Rows[id].Parent).OfType<long>().Distinct())
        {
            rows.TryAdd(parent, original.Rows[parent]);
            if (SqlEstimateIdentityOriginal.Summary(original.Rows[parent]))
                foreach (var child in original.Rows.Values.Where(r => r.Parent == parent)) rows.TryAdd(child.Id, child);
        }
        var next = rows.ToDictionary(p => p.Key, p => p.Value);
        foreach (var id in selected)
        {
            var row = rows[id];
            if (field == "qty")
            {
                var previousKey = SqlFormulaKeyEvidence.Read(row.Formulas, "qty");
                var desired = SqlPositionNumericPolicy.Prepare(SqlPositionNumericField.Quantity, row.Quantity, previousKey, input);
                next[id] = row with { Quantity = desired.Value,
                    Formulas = SqlFormulaKeyEvidence.Patch(row.Formulas, "qty", previousKey, desired.Formula) };
            }
            else if (field == "area_manual")
            {
                if (!AreaCellPresentation.TryParseManual(input, out var manual)) throw new ArgumentException("Некорректная площадь м².");
                // Match SaveSpecialCell's explicit clear and epsilon no-op.
                var desired = SqlWriteValue.From(manual is decimal m ? (double)m : null);
                var changed = row.Manual.Value is null != (desired.Value is null) ||
                    row.Manual.Value is double old && desired.Value is double value && Math.Abs(old - value) > 1e-9;
                next[id] = changed ? row with { Manual = desired } : row;
            }
            else
            {
                var error = SqlServerDatabase.ValidateCellInput(field, input, out _, out var trimmed, out _);
                if (error is not null) throw new ArgumentException(error);
                var old = field == "name" ? row.Name : row.Unit;
                var desired = (old.Value as string ?? "") == trimmed ? old : SqlWriteValue.From(trimmed);
                var changed = field == "name" ? row with { Name = desired } : row with { Unit = desired };
                if (Catalog.Key(changed.Name.Value as string ?? "", changed.Unit.Value as string ?? "").Length > 600)
                    throw new ArgumentException("Слишком длинное название для справочника.");
                next[id] = changed;
            }
        }
        foreach (var parent in selected.Select(id => rows[id].Parent).OfType<long>().Distinct())
        {
            var summary = rows[parent];
            if (!SqlEstimateIdentityOriginal.Summary(summary) ||
                selected.All(id => Value(rows[id], field).Equals(Value(next[id], field)) &&
                    (field != "qty" || Value(rows[id], "formula_qty").Equals(Value(next[id], "formula_qty"))))) continue;
            var quantity = AreaCellPresentation.SummaryQuantity(next.Values.Where(r => r.Parent == parent).OrderBy(r => r.Id)
                .Select(r => (r.Name.Value as string ?? "", r.Unit.Value as string ?? "",
                    r.Quantity.Value as double? ?? 0d, r.Manual.Value as double?)));
            var old = summary.Quantity.Value is null ? 0m : Convert.ToDecimal(summary.Quantity.Value, System.Globalization.CultureInfo.InvariantCulture);
            if (Math.Abs(old - quantity) > 0.0000005m)
                next[parent] = next[parent] with { Quantity = SqlWriteValue.From((double)quantity) };
        }
        return new(original, field, selected, rows, next, groupKey, operation, session, costTabRootText: costTabRootText,
            excelReplacementFamily: family,linkedQuantity:linkedQuantity,summaryGroupKey:summaryGroupKey,
            summaryGroupText:summaryGroupKey is not null,summaryGroupFamilies:summaryGroupFamilies,summaryGroupDraft:summaryGroupDraft,
            retainCatalog:retainCatalog,companyAbsentProcurement:companyAbsentProcurement,linkedRetainedLabel:linkedRetainedLabel,linkedExistingKeyLabel:linkedExistingKeyLabel,linkedNewKeyLabel:linkedNewKeyLabel)
            { ForwardQuantityInput = field == "qty" ? input : null };
    }

    internal SqlEstimateIdentityCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation)
    {
        _ = SqlWriteUndoStep.FromConfirmed(session, Intent, result);
        if(IsLinkedRetainedCatalogText&&(result.Receipt is not {} receipt||!MatchesLinkedRetainedCatalogArtifact(receipt)))
            throw new SqlWriteDependencyException("Exact retained spelling history catalog required.");
        if(IsLinkedExistingKeyText&&(result.Receipt is not {} existingReceipt||!MatchesLinkedExistingKeyArtifact(existingReceipt)))
            throw new SqlWriteDependencyException("Exact existing-key name history catalog required.");
        if (IsPermanentSectionDelete) throw new InvalidOperationException("Удаление раздела необратимо.");
        if (resize is not null) return InvertResize(session,operation);
        // Group membership and the document order were inputs to the forward
        // gesture. Undo owns those exact position IDs/native cells, not a
        // new selection or unrelated edits to the section tree.
        return new(original, field, selected, after, before, null, operation, session, new(Intent), IsCostTabRootText, excelQuantity,
            excelReplacementFamily: excelReplacementFamily,linkedQuantity:linkedQuantity,summaryGroupText:IsSummaryGroupText,
            excelReplacementTerms:excelReplacementTerms?.Reverse(),summaryGroupFamilies:summaryGroupFamilies,summaryGroupDraft:summaryGroupDraft,companyAbsentProcurement:RequiresCompanyAbsentProcurement,linkedRetainedLabel:linkedRetainedLabel,linkedExistingKeyLabel:linkedExistingKeyLabel,linkedNewKeyLabel:NewKeyInverseWitness(result));
    }

    private void Require(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint) throw new ArgumentException("Exact identity command required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        Require(intent);
        if (IsPermanentSectionDelete) return SectionDeleteScope();
        if (resize is not null) return new(original.Owner.IdentityScopes(exclusiveContract:true)
            .Concat(resize.Systems.Select(id=>new SqlWriteScopeRequest(
                new(SqlWriteEntity.System,id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive)))
            .Concat(ExcelReplacementLegalScopes()),false,financialSelection:true);
        var fields = before.Values.SelectMany(row => EvidenceFields(row.Id).Select(f =>
            SqlPlainPositionRead.FieldScope(Target(row.Id, f),
                OwnedFields(row.Id).Contains(f) || IsExcelReplacement && f=="catalog_item_id" && GeneratedExcelCatalog(row.Id) || selectedIds.Contains(row.Id) && field is ("name" or "unit") && f == "catalog_item_id"
                    ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared)));
        var membership = field is "name" or "unit" ? new[] { new SqlWriteScopeRequest(
            new(SqlWriteEntity.Contract, original.Owner.ContractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive) } : [];
        var formulaLocks = field == "qty" ? selected.Select(id =>
            SqlPlainPositionRead.FieldScope(Target(id, "formulas"), SqlWriteLockMode.Exclusive)) : [];
        return new(original.Owner.IdentityScopes(exclusiveContract: excelQuantity is not null || IsExcelReplacement).Concat(fields)
            .Concat(linkedQuantity?.Scopes(selected[0]) ?? [])
            .Concat(linkedRetainedLabel?.Scopes() ?? [])
            .Concat(linkedExistingKeyLabel?.Scopes() ?? [])
            .Concat(linkedNewKeyLabel?.Scopes() ?? [])
            .Concat(summaryGroupDraft?.Acts.SelectMany(act=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Act,act,role),SqlWriteLockMode.Shared)))??[])
            .Concat(summaryGroupDraft?.Links.Select(link=>link.PeerOwner).Distinct().SelectMany(peer=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,peer,role),SqlWriteLockMode.Shared)))??[])
            .Concat(summaryGroupDraft?.Links.Select(link=>link.Peer).Distinct().SelectMany(peer=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Structure}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Position,peer,role),SqlWriteLockMode.Shared)))??[])
            .Concat(IsExcelReplacement ? ExcelReplacementCatalogScopes() : []).Concat(ExcelReplacementLegalScopes()).Concat(membership).Concat(formulaLocks).Concat(
            before.Keys.SelectMany(id => new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership }
                .Select(role => new SqlWriteScopeRequest(new(SqlWriteEntity.Position, id, role),
                    selectedIds.Contains(id) && field is ("name" or "unit") && role is (SqlWriteScopeRole.Identity or SqlWriteScopeRole.Membership)
                        ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared)))), false, financialSelection: true);
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => Require(intent);
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Identity/area requires terminal journal proof.");
}
