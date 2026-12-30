using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Вкладка «Материалы» КП — перенос python\smeta\ui\cost_view.py (section 0, mat_page):
/// таблица закуп-розница по позициям с редактированием закупа/цены/наценки/факта,
/// поставщика и пометок, группировки и сортировки, плитки «Цена клиенту /
/// Себестоимость / Транспорт / Маржа». Записи идут теми же сервисами, что и вкладка
/// «Смета» (SaveCell) и «Закупки» (SetProc), массовые — SqlServerCostOperations.
/// </summary>
public partial class EstimateView
{
    // ------------------------------------------------------------------ row model
    /// <summary>Строка таблицы «Материалов» (cost_view._pos_item или шапка системы/группы).</summary>
    public sealed partial class MaterialsRow : INotifyPropertyChanged
    {
        internal CostMaterialsPosition? LinkedSaleSource => _linkedMoney?.Source;
        internal MaterialsRow? Parent { get; set; }
        public string? SupplierBranch { get; init; }
        public bool HasChildren { get; internal set; }
        private bool _expanded = true;
        public bool IsExpanded
        {
            get => _expanded;
            internal set
            {
                if (_expanded == value) return;
                _expanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDisplayedExpanded)));
            }
        }
        private bool? _searchExpansion;
        public bool IsDisplayedExpanded => _searchExpansion ?? IsExpanded;
        internal void SetSearchExpansion(bool? value)
        {
            var before = IsDisplayedExpanded;
            _searchExpansion = value;
            if (before != IsDisplayedExpanded)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDisplayedExpanded)));
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public Thickness NameIndent => new(Parent is null ? 0 : Parent.Parent is null ? 12 : 24, 0, 0, 0);
        public bool IsSystemHeader { get; init; }
        public bool IsGroup { get; init; }
        public bool IsSub { get; init; }
        public bool IsWork { get; init; }
        public bool HasFact { get; init; }
        public bool CostMissing { get; init; }
        public bool CostWork { get; init; }
        public bool MarkupWarn { get; init; }
        public bool NoCostFlag { get; init; }
        public bool NoPriceFlag { get; init; }
        public long SystemId { get; init; }
        public long PositionId { get; init; }
        public long[] MemberIds { get; init; } = Array.Empty<long>();
        public string Num { get; set; } = "";
        internal void NotifyOrderNumber() => PropertyChanged?.Invoke(this, new(nameof(Num)));
        public string Name { get; init; } = "";
        public string Unit { get; init; } = "";
        public string QtyText { get; init; } = "";
        public string QtyRaw { get; init; } = "";
        public string PriceText { get; init; } = "";
        public string PriceRaw { get; init; } = "";
        internal OrdinarySaleEvidence? OrdinarySaleDisplay { get; set; }
        internal OrdinarySaleForecast? OrdinarySaleForecast { get; set; }
        private string _amountText = "";
        public string AmountText { get => _amountText; init => _amountText = value; }
        public string CostText { get; init; } = "";
        public string CostRaw { get; init; } = "";
        private string _costSumText = "";
        public string CostSumText { get => _costSumText; init => _costSumText = value; }
        public string MarkupText { get; init; } = "";
        public string MarkupRaw { get; init; } = "";
        private string _marginText = "";
        public string MarginText { get => _marginText; init => _marginText = value; }
        public bool MarginNegative { get; init; }
        public string FactText { get; init; } = "";
        public string FactRaw { get; init; } = "";
        public string Supplier { get; init; } = "";
        public string NoteText { get; init; } = "";
        private readonly string _rowBackground = "White";
        public string RowBackground { get => Display(MaterialDisplayCell.Color, _rowBackground); init => _rowBackground = value; }
        public string SystemLabel { get; init; } = "";
        public decimal? UnitCost { get; init; }
        public decimal? Plan { get; init; }
        public decimal Price { get; init; }

        // Only called while constructing an unpublished section header. Its passive prefix
        // contains identity and unit prices only; the live header always has exact amounts.
        internal void PrepareKpHeaderAmounts((decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts)
        {
            var (rev, cost, cov, _, _) = counts;
            _amountText = MatMoney(rev);
            _costSumText = cost != 0m ? MatMoney(Money.Round2(cost)) : "";
            _marginText = cost != 0m ? MatMoney(Money.Round2(cov - cost)) : "";
        }

        public string NameTooltip => IsGroup
            ? $"{PreviewIdentityName}\n{MemberIds.Length} одинаковых строк — изменения группы относятся ко всем её позициям, включая скрытые фильтром. Для изменения отдельных позиций раскройте группу."
            : $"{PreviewIdentityName}\n{SystemLabel}\nДвойной щелчок — поправить наименование (меняется и в смете)";
        public string CostTooltip => HasFact
            ? $"Фактическая цена по счёту. План был: {(Plan is decimal plan ? Money.Format(plan) : "—")}"
            : CostWork ? "Строка работ («Монтаж …») — закупать нечего"
            : CostMissing && Source is { ParentId: null, IsAreaSummary: false, NativeProcurementId: > 0 }
                ? "Плановая закупочная цена не указана"
            : CostMissing ? "Закупочная цена не указана — двойной щелчок, чтобы вписать"
            : "";
        public string MarkupTooltip => PendingMarkupWarn ? "Необычная наценка — проверьте закупочную цену" : "";
        public string NoteTooltip => (PendingNoteText.Length == 0 ? "" : PendingNoteText + "\n\n") +
            "Наши пометки — двойной щелчок, чтобы вписать. Заказчик их не видит";
    }

    // ------------------------------------------------------------------ state
    private CostMaterialsData? _materialsData;
    private MaterialsPreparedProjection? _materialsPreparedProjection;
    private List<CostMaterialsPosition> _materialsTop = new();
    private IReadOnlyList<CostMaterialsPosition>? _materialsCachedPositions;
    private Dictionary<long, CostMaterialsPosition> _materialsById = new();
    private Dictionary<long, int> _materialsTopIndices = new();
    private List<MaterialsRow> _materialsBuilt = new();
    private MaterialsVisibleRows _materialsVisibleRows = new(Array.Empty<MaterialsRow>());
    private bool _materialsUpdatingSystemFilter;
    private GmcSmeta.Core.Domain.MaterialsOrder _materialsOrder = new();
    private long _materialsOrderVersion;
    private string _materialsMode = "kp";
    private string _materialsSort = "kp";
    private bool _materialsLoading;
    private bool _materialsLoadingAsPrewarm; // meaningful only while this load owns _materialsLoading
    private int _materialsLoadVersion;
    private readonly GridSearchRequestSlot _materialsLoadRequest = new();
    private GridSearchDebounce? _materialsSearchDebounce;
    private bool _materialsSearchDirty;
    private bool _materialsBusy;
    private string _materialsRevision = "";
    private ScopedCells? _scopedMaterialsCells;
    private SqlWriteFeedCursor? _scopedMaterialsCursor;

    // Separate admission from the legacy toolbar/queue. Unsupported scoped
    // commands stay disabled instead of falling through to meta.rev writers.
    private static string? ScopedMaterialsField(string column) => column switch
    {
        "Наименование" => "name",
        "Ед." => "unit",
        "Кол-во" => "qty",
        "Цена клиенту" => "price",
        "Наценка, %" => "material_fact_markup",
        "Факт по счёту" => "cost_price",
        "Закуп за ед." => "purchase_price",
        "Пометки" => "cost_note",
        "Поставщик" => "supplier",
        _ => null
    };

    private sealed record ScopedMaterialsEditor(MaterialsRow Row, DataGridColumn Column, string Field,
        ScopedCells? Originals, SqlWriteFeedCursor Cursor, string Nonce, int Contract, long[] Ids, string Input,
        ScopedMaterialsSupplierBasis? SupplierBasis, ScopedMaterialsInvoiceFactBasis? InvoiceFactBasis,
        int Visit, CostMaterialsData Snapshot, ScopedFinancialBasis? FinancialSale,
        (ScopedFinancialBasis Financial, ScopedMaterialsMarkupBasis Snapshot, SqlMaterialMarkupOriginal Original, SqlFinancialGraphCommand.DerivedMaterialsPlan? Derived)? FinancialPlan, SqlEstimateIdentityOriginal? CostTabIdentity = null)
    {
        internal string? NativeLiteral { get; set; }
        internal ScopedFormulaOriginal? NativeRetailOriginal { get; set; }
        internal bool PreserveUntouchedRetail { get; set; }
        internal ScopedCellInput? RepeatQuantity { get; init; }
        internal bool IsComplexGroup { get; init; }
        internal SqlWriteFeedCursor? ParentCursor { get; init; }
        internal SqlWriteFeedCursor? Observed { get; init; }
        internal string Connection { get; init; } = "";
        internal Guid Session { get; init; }
        internal string RecoveryLabel { get; init; } = "";
        internal string? RecoveredDraft { get; set; }
        internal bool GroupPriceHandoff { get; init; }
        internal long[]? GroupDisplayOrder { get; init; }
        internal CostMaterialsPosition? GroupSingletonSource { get; init; }
        internal CostGroupKey? GroupSelector { get; init; }
        internal bool GroupPhysicalScalar { get; init; }
        internal SqlProcurementFieldOriginal? GroupPhysicalFact { get; init; }
        internal SqlScopedNumericCell? GroupCompanyPhysicalCell { get; init; }
        internal bool GroupStandaloneCompanyPhysical { get; init; }
        internal IReadOnlyDictionary<long,SqlCostGroupOriginal.SummarySupplierMember>? GroupSupplierMembers { get; init; }
        internal bool GroupReservationAccepted { get; set; }
        internal bool NativeTextResolved { get; set; }
        internal string? HandedOffInput { get; set; }
        internal DiscountNoteOffer? DiscountNote { get; init; }
        internal SupplierNoteInput? SupplierNote { get; init; }
        internal CostMaterialsPosition? OpenedSale { get; init; }
        internal ScopedFinancialBasis? CompanyQuantityBasis { get; init; }
        internal LinkedCostQuantityOffer? LinkedQuantity { get; init; }
        internal CostCurrentMaterialsQuantityRole? CostCurrentQuantity { get; init; }
        internal ScopedFinancialBasis? GroupFinancialBasis { get; init; }
        internal ScopedCells? GroupOriginals { get; init; }
        internal (ScopedFinancialBasis Financial,ScopedMaterialsMarkupBasis Snapshot,SqlMaterialMarkupOriginal Original,
            SqlFinancialGraphCommand.FinancialRootSeries.Reservation? Previous)? FinancialRoot { get; init; }
    }
    private ScopedMaterialsEditor? _scopedMaterialsEditor;
    private readonly GridEditInteraction.EditorOrigins<ScopedMaterialsEditor> _materialsEditorOrigins=new();

    private static bool TracksMaterialsTextEditor(ScopedMaterialsEditor editor) =>
        editor.SupplierNote is null && editor.DiscountNote is null &&
        editor.Field is ("name" or "unit" or "cost_note" or "supplier");

    private static bool TracksMaterialsEditor(ScopedMaterialsEditor editor) =>
        editor.GroupPriceHandoff || editor.Field is ("qty" or "price" or "purchase_price") || TracksMaterialsTextEditor(editor);

    private bool MaterialsEditorRecoveryOwner(ScopedMaterialsEditor editor) =>
        TracksMaterialsEditor(editor) && editor.Contract==_contractId && editor.Nonce==_scopedReadNonce &&
        editor.Connection==_sqlConnectionString && editor.Session==_scopedSession;

    private static bool MaterialsEditorUnchanged(ScopedMaterialsEditor editor,string input) =>
        editor.NativeRetailOriginal is {} sale ? editor.PreserveUntouchedRetail && NativeSaleEditorUnchanged(sale,input) :
            CostEditorUnchanged(editor.NativeLiteral,editor.Input,input);

    // Fixed, privacy-safe evidence for a blocked readback watchdog. Distinguish
    // a genuine new draft from the old already handed-off editor generation.
    private string MaterialsReadbackEditorDiagnostic()
    {
        if(MaterialsGrid is not {} grid)return "_materials_editor_unmounted";
        var content=GridEditInteraction.EditingCellContent(grid);
        var box=GridEditInteraction.FindTextEditor(content);
        var origin=content is null?null:_materialsEditorOrigins.Current(grid,content,box);
        var active=_scopedMaterialsEditor;
        var native=GridEditInteraction.NativeReadbackEditorFlags(grid,content);
        uint flags=0;
        void B(int bit,bool value){if(value)flags|=1u<<bit;}
        B(0,origin is not null);B(1,active is not null);B(2,origin is not null && ReferenceEquals(origin,active));
        B(3,origin is not null && MaterialsEditorRecoveryOwner(origin));
        B(4,origin is not null && origin.Visit==_materialsFeedVisit && ReferenceEquals(origin.Cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(origin.ParentCursor,_scopedCursor) && ReferenceEquals(origin.Snapshot,_materialsData) &&
            ReferenceEquals(origin.Originals,_scopedMaterialsCells));
        if(origin is not null && box is not null)
        {
            var unchanged=MaterialsEditorUnchanged(origin,box.Text);
            B(5,unchanged);B(6,!unchanged);B(7,box.Text==(origin.NativeLiteral??origin.Input));
            B(8,origin.HandedOffInput is not null);B(9,origin.HandedOffInput==box.Text);
            B(10,origin.NativeTextResolved);B(11,origin.GroupReservationAccepted);
            B(12,origin.GroupPriceHandoff);B(13,origin.IsComplexGroup);
        }
        if(_addressedMaterialsPurchase is {} purchase && ReferenceEquals(purchase.Row,grid.CurrentCell.Item) &&
            ReferenceEquals(purchase.Column,grid.CurrentCell.Column))
        { B(14,true);B(15,box is not null && box.Text==purchase.OpenText); }
        B(16,box is not null);B(17,active is not null && ReferenceEquals(active.Row,grid.CurrentCell.Item) &&
            ReferenceEquals(active.Column,grid.CurrentCell.Column));
        var field=ScopedMaterialsField(grid.CurrentCell.Column?.Header?.ToString()??"")??"other";
        return $"_materials_native{native:X4}_origin{flags:X8}_field_{field}";
    }

    // The old realized editor retains its own physical IDs, not the next
    // cursor's group. An already reserved input is not a second write.
    private bool FinishRetiredMaterialsEditor(ScopedMaterialsEditor editor,string input)
    {
        if(editor.HandedOffInput==input)return true;
        if(!MaterialsEditorRecoveryOwner(editor))return false;
        if(editor.HandedOffInput is null && MaterialsEditorUnchanged(editor,input))return true;
        if(!PreserveComplexCostDraft(editor.Ids,editor.Field,input,editor.RecoveryLabel,editor.RecoveredDraft,
            value=>editor.RecoveredDraft=value,"Правка не отправлена: исходный редактор Материалов был заменён."))return false;
        SetStatus("Ввод не отправлен; значение сохранено в «Несохранённых правках».",true);
        return true;
    }

    private bool PreserveSettledMaterialsGroupDraft(ScopedMaterialsEditor editor,string input)
    {
        // A genuine complete prefix may no longer admit this group (limit,
        // overlapping members). Its readback must not wait for a valid draft
        // that is itself waiting for that readback. Never replay the draft.
        if(!MaterialsEditorRecoveryOwner(editor) || !MaterialsGroupEditorCurrent(editor) ||
            !GridSelectionScope.IsCurrentRow(MaterialsGrid,editor.Row) ||
            _scopedCellBurst is not {} terminal || !(CompleteIdleCostGroupLane(terminal,"materials") || ExactSoleMaterialsPhysicalInput(terminal,confirmed:true) is not null) ||
            !ReferenceEquals(terminal.Cursor,editor.ParentCursor) || terminal.Nonce!=editor.Nonce || terminal.Connection!=editor.Connection ||
            MaterialsGroupPriceAvailable(editor.Row,editor.Field))return false;
        if(CostEditorUnchanged(editor.NativeLiteral,editor.Input,input))return true;
        if(!SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(editor.Field,input) ||
            MaterialsEditPolicy.Validate(editor.Column.Header?.ToString()??"",input) is not {Handled:true,Allowed:true} ||
            !PreserveComplexCostDraft(editor.Ids,editor.Field,input,editor.RecoveryLabel,editor.RecoveredDraft,
                value=>editor.RecoveredDraft=value,"Правка не отправлена: ожидается сверка предыдущей группы Материалов."))return false;
        SetStatus("Ввод не отправлен; значение сохранено в «Несохранённых правках». Повторите после сверки.",true);
        return true;
    }

    private bool MaterialsGroupEditorCurrent(ScopedMaterialsEditor editor) =>
        editor.Nonce == _scopedReadNonce && editor.Connection == _sqlConnectionString && editor.Session == _scopedSession &&
        editor.Contract == _contractId && editor.Visit == _materialsFeedVisit &&
        ReferenceEquals(editor.ParentCursor, _scopedCursor) && ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) &&
        ReferenceEquals(editor.Snapshot, _materialsData) && ReferenceEquals(editor.Originals, _scopedMaterialsCells) &&
        ReferenceEquals(editor.SupplierBasis, _scopedMaterialsSupplier) && ReferenceEquals(editor.InvoiceFactBasis, _scopedMaterialsInvoiceFact) &&
        (ReferenceEquals(editor.Observed, _materialsFeedObserved) || editor.Observed is { } before &&
            _materialsFeedObserved is { } now && now.Version == before.Version && now.IsCompletedContinuationOf(before)) &&
        // The opened row may be color/supplier sorted. An exact unchanged
        // display order needs no sort on every FIFO owner callback. A real
        // reorder still takes the existing exact canonical membership check.
        (editor.GroupSelector is null || MaterialsGroupKey(editor.Row,_materialsMode)==editor.GroupSelector) &&
        (editor.GroupSingletonSource is null || !editor.Row.IsGroup && editor.Ids is [var singleton] &&
            editor.Row.PositionId==singleton && ReferenceEquals(editor.Row.Source,editor.GroupSingletonSource) &&
            ReferenceEquals(_materialsById.GetValueOrDefault(singleton),editor.GroupSingletonSource)) &&
        (editor.GroupSingletonSource is not null || editor.GroupDisplayOrder is {} order && editor.Row.MemberIds.AsSpan().SequenceEqual(order) ||
            editor.Row.MemberIds.Order().SequenceEqual(editor.Ids)) && editor.Input == ScopedMaterialsInput(editor.Row, editor.Field);

    private bool PreserveRetiredMaterialsGroupDraft(ScopedMaterialsEditor editor, MaterialsRow row, DataGridColumn column,
        string input, bool force = false)
    {
        if (!editor.IsComplexGroup || !ReferenceEquals(editor.Row, row) || !ReferenceEquals(editor.Column, column) ||
            CostEditorUnchanged(editor.NativeLiteral, editor.Input, input) || !force && MaterialsGroupEditorCurrent(editor)) return false;
        return PreserveComplexCostDraft(editor.Ids, editor.Field, input, editor.RecoveryLabel, editor.RecoveredDraft,
            value => editor.RecoveredDraft = value, "Правка не отправлена: исходная группа Материалов изменилась во время ввода.");
    }

    private static string ScopedMaterialsInput(MaterialsRow row, string field) => field switch
    {
        "name" => row.Name, "unit" => row.Unit, "qty" => row.QtyRaw,
        "price" => row.PriceRaw, "material_fact_markup" => row.MarkupRaw, "cost_price" => row.FactRaw, "cost_note" => row.NoteText, "supplier" => row.Supplier, _ => row.CostRaw
    };

    private ScopedFinancialBasis? ScopedMaterialsFinancialSale(MaterialsRow row, string field, SqlWriteFeedCursor cursor)
    {
        if (field != "price" || row.IsGroup || row.IsSub ||
            row.Source is not { ParentId: null, Work: false } source ||
            row.PositionId <= 0 || source.Id != row.PositionId ||
            (source.NativeProcurementId is > 0
                ? ScopedExistingMaterialsPrice(row, field, cursor) is not null
                : _scopedMaterialsCells?.Numbers.ContainsKey((row.PositionId, field)) == true) ||
            _scopedMaterialsFinancial is not { } basis || !FinancialBasisCurrent(basis, cursor) ||
            basis.Original.Identity is not { Kind: "kp", StageOf: null, Locked: false } ||
            !SqlFinancialGraphCommand.TryGetEditorEvidence(basis.Original, row.PositionId, field, out var native, out _))
            return null;
        // The area parent price uses the already mounted full financial
        // graph only when idle; never admit its children into an independent
        // FIFO, or use this as a quantity/name/unit or repair route.
        if(source.IsAreaSummary && (_scopedCellBurst is not null || _inputReadback is not null ||
            _materialsMode!="kp" || !row.HasChildren || _estimate is not {Locked:false,MoneyFromStages:false} document ||
            !ScopedEstimateReady(document) || !OrdinaryEstimateMoneyOwner ||
            _scopedCursor is not {IsPartial:false} owner || !cursor.IsSameCompletedCheckpoint(owner) ||
            !ReferenceEquals(cursor,_materialsFeedBasis) || _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true ||
            !ReferenceEquals(_scopedIdentityCursor,owner) || _scopedEstimateIdentity is not {} identity ||
            !_materialsById.TryGetValue(source.Id,out var retained) || !ReferenceEquals(source,retained) ||
            !SqlFinancialGraphCommand.SupportsMaterialsDerivedRootSale(basis.Original,identity,source,allowLegacyWithoutProcurement:true)))return null;
        bool Match(string name, object? value) =>
            basis.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position, row.PositionId, name), out var cell) &&
            cell.MatchesNative(value);
        return Match("parent_id", null) && Match("stage_src", null) && Match("out_of_kp", false) &&
            Match("system_id", source.SystemId) && Match("name", source.Name) && Match("unit", source.Unit) &&
            (native.Value switch
            {
                null => source.Price == 0m,
                double raw when double.IsFinite(raw) => Money.FromDouble(raw) == source.Price,
                _ => false
            }) && row.Price == source.Price && row.PriceRaw == MaterialsSaleInput(source) ? basis : null;
    }

    private (ScopedFinancialBasis Financial, ScopedMaterialsMarkupBasis Snapshot, SqlMaterialMarkupOriginal Original, SqlFinancialGraphCommand.DerivedMaterialsPlan? Derived)?
        ScopedMaterialsFinancialPlan(MaterialsRow row, string field, SqlWriteFeedCursor cursor)
    {
        if (field != "purchase_price" || row.IsGroup || row.IsSub || row.HasFact ||
            row.Source is not { ParentId: null, Work: false, Fact: null } source ||
            row.PositionId != source.Id ||
            (source.NativeProcurementId is > 0
                ? ScopedExistingMaterialsPrice(row, field, cursor) is not null
                : _scopedMaterialsCells?.Numbers.ContainsKey((row.PositionId, field)) == true) ||
            _scopedMaterialsFinancial is not { } financial || !FinancialBasisCurrent(financial, cursor) ||
            _scopedMaterialsMarkup is not { } snapshot || !ReferenceEquals(snapshot.Cursor, cursor) ||
            !snapshot.Originals.TryGetValue(row.PositionId, out var original) ||
            !_materialsById.TryGetValue(row.PositionId, out var shown) || !ReferenceEquals(shown, source) ||
            !MatchesScopedMaterialsMarkup(row.PositionId, snapshot) ||
            row.Plan != source.Plan || row.UnitCost != source.Plan || row.CostRaw != MaterialsPlanInput(source))
            return null;
        if(!source.IsAreaSummary)
            return SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(financial.Original,original) ||
                SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(financial.Original,original) &&
                SqlFinancialGraphCommand.MatchesLinkedPlanNative(original,source.NativeProcurementId,source.NativeReadValues,source.NativeCostValues)
                ? (financial,snapshot,original,null):null;
        if(_scopedCellBurst is not null || _inputReadback is not null || _scopedWritePending || _scopedConfirmedReadback is not null ||
            _materialsMode!="kp" || !row.HasChildren || _estimate is not {Locked:false,MoneyFromStages:false} document ||
            !ScopedEstimateReady(document) || !OrdinaryEstimateMoneyOwner ||
            _scopedCursor is not {IsPartial:false} owner || !cursor.IsSameCompletedCheckpoint(owner) ||
            !ReferenceEquals(cursor,_materialsFeedBasis) || _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true ||
            !ReferenceEquals(_scopedIdentityCursor,owner) || _scopedEstimateIdentity is not {} identity ||
            _materialsData is not {} data || !ReferenceEquals(data,_materialsKpPublished) ||
            financial.DerivedMaterialsGraph?.Matches(_scopedEstimateFinancial,owner,financial,_scopedFeedKinds,_materialsFeedKinds)!=true)return null;
        var children=data.Positions.Where(p=>p.ParentId==source.Id).ToArray();
        var derived=new SqlFinancialGraphCommand.DerivedMaterialsPlan(identity,source,children);
        return SqlFinancialGraphCommand.SupportsDerivedMaterialsPlannedPurchase(financial.Original,original,derived)
            ? (financial,snapshot,original,derived):null;
    }

    // Per-operation terminal proof for the complete, distinct note series; raw SQL
    // NULL, text, identity and both images are checked by the existing note adapter.
    internal static IReadOnlySet<Guid>? ConfirmMaterialNoteSeries(
        (SqlSchema32NoteCommand Command,SqlWriteReceipt Receipt)[] notes,
        IReadOnlyDictionary<(long,string),SqlNoteWriteBaseline>? originals, string nonce,
        SqlWriteFeedCursor cursor, Guid session, bool enabled)
    {
        if (!enabled || cursor.IsPartial || originals is null || notes.Length is 0 or > SqlWriteQueueMode.MaxPendingCommands)
            return null;
        var operations = new HashSet<Guid>();
        var ids = new HashSet<long>();
        foreach (var (note,receipt) in notes)
            if (!note.IsSingleMaterialNote || note.Nonce!=nonce || note.Intent.ClientSessionId!=session ||
                note.Intent.ProtocolEpoch!=cursor.ProtocolEpoch || receipt.Changes is not [var delta] ||
                delta.Target is not { Entity:SqlWriteEntity.Position, Field:"cost_note" } ||
                !ids.Add(delta.Target.Id) || !operations.Add(receipt.OperationId) ||
                !note.MatchesSingleMaterialNoteReadback(receipt,originals)) return null;
        return operations;
    }

    // A peer may have advanced Materials while the hidden parent is still at
    // an older cut. The parent FIFO and its sparse projection remain closed.
    // The exact mounted cost role can still prepare ONE addressed native price;
    // the existing exclusive submission performs its full authoritative ACK.
    private (ScopedFinancialBasis Cost,ScopedMaterialsMarkupBasis Markup,SqlFinancialGraphCommand.FinancialRootSeries.Reservation Ticket)?
        CaptureCostCurrentLiteralPrice(ScopedMaterialsEditor editor,string input)
    {
        var sale=editor.Field=="price";
        var quantity=editor.Field=="qty";
        var basis=quantity?editor.CostCurrentQuantity?.Financial:sale?editor.FinancialSale:editor.FinancialPlan?.Financial;
        if(editor.Field is not ("price" or "purchase_price" or "qty") || editor.FinancialRoot is not null ||
            (quantity?editor.FinancialSale is not null || editor.FinancialPlan is not null || editor.CompanyQuantityBasis is not null:
                editor.CostCurrentQuantity is not null || (sale?editor.FinancialPlan is not null:editor.FinancialSale is not null || editor.FinancialPlan is not {Derived:null})) ||
            _materialsSalePreviews.Count!=0 || _materialsLoading || _materialsBusy || _materialsFilterDeferred ||
            _materialsMode!="kp" || _materialsSort!="kp" || ExportFilter() is not {NoCost:false,NoPrice:false,SystemId:null} ||
            _visibleEstimateMode!="materials" || basis is not {} cost ||
            !ReferenceEquals(cost,_scopedMaterialsFinancial) || editor.Ids is not [var id] ||
            editor.Row is not {PositionId:var rowId,IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,HasFact:false,
                Source:{ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:>0} source} ||
            rowId!=id || source.Id!=id || !_materialsById.TryGetValue(id,out var shown) || !ReferenceEquals(shown,source) ||
            !ReferenceEquals(editor.Snapshot,_materialsData) ||
            !ReferenceEquals(editor.Originals,_scopedMaterialsCells) || !ReferenceEquals(editor.SupplierBasis,_scopedMaterialsSupplier) ||
            !ReferenceEquals(editor.InvoiceFactBasis,_scopedMaterialsInvoiceFact) ||
            _scopedMaterialsMarkup is not {} markup || !ReferenceEquals(markup.Cursor,editor.Cursor) ||
            !markup.Originals.TryGetValue(id,out var operand) || !MatchesScopedMaterialsMarkup(id,markup))return null;
        if(quantity)
        {
            if(editor.CostCurrentQuantity is not {} opened ||
                !opened.Matches(CostCurrentMaterialsQuantity(editor.Row,editor.Field,editor.Cursor)) ||
                !ReferenceEquals(opened.Snapshot,markup) || !ReferenceEquals(opened.Original,operand))return null;
            if(string.IsNullOrWhiteSpace(input))input="0";
        }
        else if(sale)
        {
            if(!ReferenceEquals(cost,ScopedMaterialsFinancialSale(editor.Row,editor.Field,editor.Cursor)))return null;
        }
        else if(editor.FinancialPlan is not {} plan || !ReferenceEquals(plan.Snapshot,markup) || !ReferenceEquals(plan.Original,operand) ||
            ScopedMaterialsFinancialPlan(editor.Row,editor.Field,editor.Cursor) is not {} current || current.Derived is not null ||
            !ReferenceEquals(current.Financial,cost) || !ReferenceEquals(current.Snapshot,markup) || !ReferenceEquals(current.Original,operand))return null;
        if(CaptureCostCurrentPriceTicket(cost,editor.Cursor,editor.ParentCursor,editor.Observed,_materialsFeedBasis,_materialsFeedObserved,
                _materialsFeedKinds,editor.Nonce,editor.Connection,editor.Session,id,operand,source.NativeProcurementId,source.Qty,editor.Field,input) is not {} ticket)return null;
        return (cost,markup,ticket);
    }

    private async Task SubmitScopedMaterialsFinancialPriceAsync(ScopedMaterialsEditor editor, string input)
    {
        var row = editor.Row;
        var plan = editor.FinancialPlan;
        var quantity = editor.CostCurrentQuantity;
        var source = row.Source;
        var grid = MaterialsGrid;
        var items = grid?.ItemsSource;
        // The committed cell belongs to this editor even when Enter/Tab moves focus.
        var observed = _materialsFeedObserved;
        var owner = _scopedCursor;
        var connection = _sqlConnectionString;
        var load = _materialsLoadVersion;
        var order = _materialsOrderVersion;
        var session = _scopedSession;
        (ScopedFinancialBasis Cost,ScopedMaterialsMarkupBasis Markup,SqlFinancialGraphCommand.FinancialRootSeries.Reservation Ticket)? selected=null;
        bool Current() => grid is not null && !_detached && _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible &&
            editor.Nonce == _scopedReadNonce && session == _scopedSession && editor.Contract == _contractId &&
            connection == _sqlConnectionString && ReferenceEquals(owner, _scopedCursor) && _materialsRevision == _serverRevision &&
            editor.Visit == _materialsFeedVisit && load == _materialsLoadVersion && order == _materialsOrderVersion &&
            (plan is { } purchase
                ? ReferenceEquals(purchase.Financial, _scopedMaterialsFinancial) &&
                  ReferenceEquals(purchase.Snapshot, _scopedMaterialsMarkup) &&
                  (purchase.Derived is null || _scopedCellBurst is null && _inputReadback is null &&
                    ReferenceEquals(purchase.Derived.Identity,_scopedEstimateIdentity) && ReferenceEquals(_scopedIdentityCursor,owner) &&
                    ReferenceEquals(purchase.Derived.Source,source) && editor.Cursor.IsSameCompletedCheckpoint(owner) &&
                    purchase.Financial.DerivedMaterialsGraph?.Matches(_scopedEstimateFinancial,owner,purchase.Financial,_scopedFeedKinds,_materialsFeedKinds)==true)
                : quantity is {} selectedQuantity
                    ? ReferenceEquals(selectedQuantity.Financial,_scopedMaterialsFinancial) &&
                      ReferenceEquals(selectedQuantity.Snapshot,_scopedMaterialsMarkup)
                    : ReferenceEquals(editor.FinancialSale, _scopedMaterialsFinancial)) &&
            ReferenceEquals(source, row.Source) && ReferenceEquals(editor.Snapshot, _materialsData) &&
            ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) && ReferenceEquals(observed, _materialsFeedObserved) &&
            (selected is not {} exact || ReferenceEquals(exact.Markup,_scopedMaterialsMarkup) &&
                _materialsMode=="kp" && _materialsSort=="kp" && ExportFilter() is {NoCost:false,NoPrice:false,SystemId:null} &&
                ReferenceEquals(editor.Originals,_scopedMaterialsCells) && ReferenceEquals(editor.SupplierBasis,_scopedMaterialsSupplier) &&
                ReferenceEquals(editor.InvoiceFactBasis,_scopedMaterialsInvoiceFact) &&
                ReferenceEquals(exact.Cost,_scopedMaterialsFinancial) && exact.Ticket.Field==editor.Field &&
                CostCurrentPriceOwner(exact.Cost,editor.Cursor,editor.ParentCursor,editor.Observed,
                    _materialsFeedBasis,_materialsFeedObserved,_materialsFeedKinds,editor.Nonce,editor.Connection,editor.Session) &&
                _materialsById.TryGetValue(exact.Ticket.Position,out var shown) &&
                ReferenceEquals(shown,source) && exact.Cost.FinancialRoots?.OwnsReservation(exact.Cost.Original,exact.Ticket,null)==true) &&
            ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(items, grid.ItemsSource) &&
            GridSelectionScope.IsCurrentRow(grid, row) && row.PositionId == editor.Ids[0] &&
            !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending;
        var recovery = _cellRecovery.Begin(editor.Ids, editor.Field, input, row.Name);
        Action<PendingCellOutcome>? pricePreview = null;
        var preparing = false;
        try
        {
            if (!Current()) throw new SqlWriteDependencyException("Изменился исходный редактор цены материалов.");
            selected=CaptureCostCurrentLiteralPrice(editor,input);
            if(quantity is not null && selected is null)
                throw new SqlWriteDependencyException("Current Materials quantity original is no longer admitted.");
            _scopedWritePending = true;
            preparing = true;
            if(quantity is not null)
            {
                if(selected is not {} exact || source is null ||
                    ProjectFinancialRootMaterialMoney([exact.Ticket.Change],"qty",source,row) is not {} paint ||
                    BeginMaterialsCellDisplay(editor,paint.QtyText,MaterialDisplayCell.Quantity,paint) is not {} money)
                    throw new SqlWriteDependencyException("Current Materials quantity preview is no longer admitted.");
                pricePreview=money;
                if(!Current())throw new SqlWriteDependencyException("Current Materials quantity owner is no longer admitted.");
                var qty=BeginCostTabIdentityPreview(row,"qty",paint.QtyText);
                pricePreview=outcome=>{qty(outcome);money(outcome);};
            }
            else pricePreview = BeginMaterialsSalePreview(editor, input);
            var position = editor.Ids[0];
            var prepared = await Task.Run(async () =>
            {
                SqlFinancialGraphCommand? rest=null;
                if(selected is null && plan is null && quantity is null && editor.Field=="price")
                {
                    rest=await TryPrepareRestCopyPriceAsync(editor.FinancialSale,editor.Cursor,editor.Nonce,connection,position,input,session);
                    if(rest is not null)StartupTrace.Mark("materials_addressed_rest_copy_sale");
                }
                if(selected is null && quantity is null && plan is {Derived:null} linked &&
                    SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(linked.Financial.Original,linked.Original))
                {
                    rest=await TryPrepareRestCopyPriceAsync(linked.Financial,editor.Cursor,editor.Nonce,connection,position,input,session,
                        field:"purchase_price",costPlan:linked.Original);
                    if(rest is null)throw new SqlWriteDependencyException("Linked Materials literal plan proof changed.");
                    StartupTrace.Mark("materials_addressed_rest_copy_purchase");
                }
                var command = rest ?? (selected is {} exact
                    ? exact.Cost.FinancialRoots!.Prepare(exact.Cost.Original,exact.Ticket,Guid.NewGuid(),session)
                    : plan is { } purchase
                        ? SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(purchase.Financial.Original,
                            purchase.Original, input, Guid.NewGuid(), session, purchase.Derived)
                        : SqlFinancialGraphCommand.CreateCells(editor.FinancialSale!.Original, "price",
                            new Dictionary<long, string> { [position] = input }, Guid.NewGuid(), session));
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            _scopedWritePending = false;
            preparing = false;
            if (!Current()) throw new SqlWriteDependencyException("Материалы изменились во время подготовки. Запись не отправлена.");
            await SubmitScopedCellAsync(prepared, editor.Ids, "Материалы: " + row.Name, editor.Field, input,
                ownerBeforeAdmission: Current, cellOutcome: outcome => pricePreview?.Invoke(outcome),
                displayAccepted: () =>
                {
                    if(quantity is not null) return; // the selected native ticket already painted both exact tokens
                    if (PreparedMaterialMoneyRow(row, editor.Ids, prepared, editor.Field) is not { } next) return;
                    var sale = editor.Field == "price";
                    pricePreview = BeginMaterialsCellDisplay(editor, sale ? next.PriceText : next.CostText,
                        sale ? MaterialDisplayCell.Sale : MaterialDisplayCell.Cost, next) ?? pricePreview;
                });
        }
        catch (Exception ex)
        {
            NotifyPendingCellOutcome(pricePreview, PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(recovery, false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
        finally { if (preparing) _scopedWritePending = false; }
    }

    // One admission/target planner at both edit start and commit. A group
    // represents every matching top position, not just its visible children.
    private long[]? ScopedMaterialsTargets(MaterialsRow row, string field, bool inline = false,
        bool clearExistingPlan = false, IReadOnlySet<MaterialsRow>? visibleRows = null, bool supplierGroupCreation = false,
        bool probeReadback = false, bool pendingKnownFirstSupplier = false, bool companySupplierBatch = false,
        MaterialsGroupPriceProbe? groupPrice = null,
        Func<(string Name, string Unit), string?, IEnumerable<long>>? supplierGroupMembership = null)
    {
        if (_scopedCellBurst is {AdoptedPrefix:not null} adopted && (!inline && !probeReadback || field!="price" &&
            // A warm price→quantity prefix may retain only a proved distinct
            // pending scalar tail. Leave menu/group/readback probes gated.
            !(inline && field=="qty" && adopted.Accepted.Count is 2 or 3 &&
                ExactWarmSaleQuantityTail(adopted) && !adopted.Accepted.Any(a=>a.Id==row.PositionId) &&
                adopted.Accepted.All(a=>!a.Completion.IsCompleted && a.ConfirmedReceipt is null)))) return null;
        var groupLane = _scopedCellBurst?.GroupLane;
        var inlineGroupPrice=(inline || probeReadback && !row.IsGroup && _scopedCellBurst?.FinancialRootBasis is not null && _materialsMode=="same") &&
            (row.IsGroup || MaterialsGroupKey(row,_materialsMode) is not null || groupLane?.Mode=="materials") && field is ("price" or "purchase_price") ||
            (inline || probeReadback) && CompanyMaterialsGroupQuantityCandidate(row,field);
        if(inlineGroupPrice)groupPrice??=new();
        var typedGroup=inlineGroupPrice && MaterialsGroupPriceAvailable(row,field,groupPrice,readingOwn:probeReadback && _inputReadback is not null);
        if(groupLane is not null && !typedGroup || row.IsGroup && inlineGroupPrice && (_doc.CompanyId is >0 || _materialsMode=="sup_same") && !typedGroup)return null;
        if (_estimate is not { } estimate ||
            !(typedGroup || groupLane is not null || ScopedEstimateReady(estimate) || field=="supplier" && pendingKnownFirstSupplier &&
                PendingFirstMaterialSupplier(row) is not null || inline && (MaterialNoteAfterDiscount(row,field,
                ReferenceEquals(row,_scopedMaterialsEditor?.Row) ? _scopedMaterialsEditor.DiscountNote : null) is not null ||
                _scopedCellBurst is {} active && (active.CostTabOwner is not null || field=="price" ||
                     field=="qty" && active.Accepted is [{Field:"price"} kpSale] && kpSale.Id!=row.PositionId &&
                        NavigableCellTab is {Navigated:true,InputPrefix:WarmInputPrefix} saleTab && ReferenceEquals(saleTab.Burst,active) ||
                     field=="purchase_price" && active.Accepted is [{Field:"work_price"}] &&
                        NavigableCellTab is {InputPrefix:WarmInputPrefix {WorkPlan:not null}} planTab && ReferenceEquals(planTab.Burst,active) ||
                     CrossTabNoteEditor(active,row,row.PositionId,field,"materials") is not null ||
                     _scopedMaterialsFinancial is {} crossTab && CrossFinancialRootOffer("materials",crossTab) is not null) &&
                MaterialsBurstScalarReady(row, field)) ||
                probeReadback && MaterialsBurstScalarReady(row,field,probeReadback:true)) ||
            (estimate.Locked && field is not ("purchase_price" or "cost_note" or "cost_color" or "supplier")) ||
            _visibleEstimateMode != "materials" || _materialsLoading || _materialsBusy ||
            _materialsSearchDirty || _materialsViewProjection.IsPending ||
            _materialsSearchProjection.IsPending || _materialsProjection.IsPending ||
            _materialsRevision != _serverRevision || _materialsData is not { } data ||
            data.Locked != estimate.Locked ||
            _scopedMaterialsCursor is not { } cursor || _scopedCursor is not { } owner ||
            !cursor.IsCompletedContinuationOf(owner) ||
            _materialsFeedObserved?.IsCompletedContinuationOf(cursor) != true ||
            row.IsSystemHeader || row.IsWork && field is not ("cost_note" or "supplier") ||
            row.IsSub && field is not ("unit" or "qty" or "purchase_price" or "cost_price" or "cost_note" or "cost_color" or "supplier") ||
            (visibleRows is null ? MaterialsGrid?.Items.Contains(row) != true : !visibleRows.Contains(row)))
            return null;
        // Group-only originals (company or procurement-backed plain roots)
        // are never added to the published scalar Materials map.
        // A genuine one-member same selector already proved its complete
        // membership in MaterialsGroupPriceAvailable; keep the physical ID.
        if(typedGroup && !row.IsGroup)return [row.PositionId];
        if(typedGroup && groupPrice?.Key is {} numericGroupKey &&
            (groupPrice.UsesPrivateOperands || numericGroupKey.Mode==SqlCostGroupMode.SupplierSame))
        {
            var groupIds=row.MemberIds.Order().ToArray();
            return _materialsTop.Where(p=>numericGroupKey.Matches(p.SystemId,p.Name,p.Unit,p.Supplier))
                .Select(p=>p.Id).Order().SequenceEqual(groupIds)?groupIds:null;
        }
        // A single visible plan with an existing procurement row uses the same
        // exact NULL-invoice witness as typing an empty value. No group fallback.
        if (clearExistingPlan)
            return field == "purchase_price" && ScopedExistingMaterialsPrice(row, field, cursor) is { } direct &&
                (direct.Cell.Value.Value is not null || direct.Cell.FormulaEvidence.Value is not null)
                ? [row.PositionId] : null;
        // Only this frozen typed root may reopen or extend a financial-series read.
        if ((inline || probeReadback) && MaterialsFinancialRootOperand(row,field,cursor) is not null) return [row.PositionId];
        if(inline && _materialsMode=="same" && field is ("name" or "unit"))
        {
            if(MaterialsEstimateLabel(row,field,cursor) is not null)
                return MaterialsGroupMemberIds(row);
            if(_doc.CompanyId is >0 || row.IsGroup)return null;
        }
        // This extra typed original belongs only to a literal single inline price,
        // never the name/unit alias, menu clear, percent or grouped operations.
        if (inline && CaptureMaterialsLinkedQuantity(row,field,cursor) is not null) return [row.PositionId];
        if (inline && CostCurrentMaterialsQuantity(row,field,cursor) is not null) return [row.PositionId];
        if (inline && ScopedMaterialsCompanyQuantityBasis(row, field, cursor) is not null) return [row.PositionId];
        if (inline && ScopedMaterialsFinancialSale(row, field, cursor) is not null) return [row.PositionId];
        if (inline && ScopedMaterialsFinancialPlan(row, field, cursor) is not null) return [row.PositionId];
        if (inline && field is ("price" or "purchase_price") && row.Source?.NativeProcurementId is > 0)
            return ScopedExistingMaterialsPrice(row, field, cursor) is null ? null : [row.PositionId];
        if (field == "supplier") return inline ? ScopedInlineMaterialSupplierTargets(row, cursor)
            : ScopedMaterialsSupplierTargets(row, cursor, supplierGroupCreation, companySupplierBatch, supplierGroupMembership);
        if (field == "cost_price") return ScopedMaterialsInvoiceFactTarget(row, cursor);
        if (field == "material_fact_markup")
            return ScopedMaterialFactMarkupTarget(row, cursor) ?? ScopedMaterialPlanMarkupTarget(row) ??
                (ScopedMaterialNullFactPlanMarkup(row, cursor) is not null ? [row.PositionId] : null);
        if (inline && field is ("name" or "unit") && _scopedWritePending && !MaterialsBurstScalarReady(row, field)) return null;
        if (inline && MaterialsCostTabIdentity(row, field, cursor) is not null) return [row.PositionId];
        if (_scopedMaterialsCells is not { } originals) return null;

        // Identity text is already captured in the same native sale-price original.
        // Reuse its exact single-root admission; changing a group key needs a
        // separate proof of both old and new membership. Do not fetch a new baseline.
        if (field is "name" or "unit")
        {
            if (row.IsGroup || row.IsSub && (field != "unit" ||
                _materialsFeedKinds?.Contains(SqlMaterialComponentUnitCommand.FixtureKind) != true) || !_materialsById.TryGetValue(row.PositionId, out var identitySource) ||
                !string.Equals(row.Name, identitySource.Name, StringComparison.Ordinal) ||
                !string.Equals(row.Unit, identitySource.Unit, StringComparison.Ordinal)) return null;
            field = row.IsSub ? "qty" : "price"; // admission only; the captured editor field remains name/unit.
        }

        bool Eligible(long id)
        {
            if (id <= 0 || !_materialsById.TryGetValue(id, out var source) ||
                (source.Work || source.IsAreaSummary) && field != "cost_note") return false;
            if (source.ParentId is long parent &&
                (!_materialsById.TryGetValue(parent, out var root) || root.ParentId is not null ||
                 root.SystemId != source.SystemId || field == "qty" && root.IsAreaSummary)) return false;
            if (field is not ("cost_note" or "cost_color"))
            {
                if (!originals.Numbers.TryGetValue((id, field), out var number) ||
                    number.Identity.ComponentNumeric != source.ParentId.HasValue)
                    return false;
                var expectedField = field switch
                {
                    "qty" => SqlPositionNumericField.Quantity,
                    "price" when source.ParentId is null => SqlPositionNumericField.SalePrice,
                    "purchase_price" => SqlPositionNumericField.PurchasePrice,
                    _ => (SqlPositionNumericField?)null
                };
                // Use the display conversion only for admission, never as the
                // SQL CAS baseline. A purchase edit changes plan, not fact.
                return number.Field == expectedField &&
                    number.Identity.ProtocolEpoch == cursor.ProtocolEpoch &&
                    number.ContractId == _contractId && number.PositionId == id &&
                    number.Identity.SystemId == source.SystemId &&
                    number.Identity.ParentId == source.ParentId &&
                    string.Equals(number.Identity.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) &&
                    string.Equals(number.Identity.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal) &&
                    (number.Value.Value switch
                    {
                        null => field switch { "qty" => source.Qty == 0m, "price" => source.Price == 0m, _ => source.Plan is null },
                        double native => field switch
                        {
                            "qty" => source.Qty == Money.FromDouble(native),
                            "price" => source.Price == Money.FromDouble(native),
                            _ => source.Plan == Money.FromDouble(native)
                        },
                        _ => false
                    });
            }
            if (!originals.AdditionalText.TryGetValue((id, field), out var original)) return false;
            // Keep SQL NULL distinct in the original and the inverse; only
            // the displayed projection maps NULL to empty text.
            return original.ProtocolEpoch == cursor.ProtocolEpoch && original.ContractId == _contractId &&
                original.PositionId == id && original.SystemId == source.SystemId &&
                original.ParentId == source.ParentId &&
                string.Equals(original.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) &&
                string.Equals(original.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal) &&
                string.Equals(original.OriginalNote.Value as string ?? "",
                    field == "cost_note" ? source.CostNote : source.CostColor, StringComparison.Ordinal);
        }

        if (!row.IsGroup)
            return Eligible(row.PositionId) && Equals(row.Source, _materialsById[row.PositionId]) &&
                row.IsSub == (_materialsById[row.PositionId].ParentId is not null) &&
                (field != "cost_note" || string.Equals(row.NoteText, _materialsById[row.PositionId].CostNote, StringComparison.Ordinal)) &&
                (field != "qty" || string.Equals(row.QtyRaw,
                    _materialsById[row.PositionId].Qty.ToString("0.############################", Ru), StringComparison.Ordinal)) &&
                (field != "price" || row.Price == _materialsById[row.PositionId].Price &&
                    string.Equals(row.PriceRaw, MaterialsSaleInput(_materialsById[row.PositionId]), StringComparison.Ordinal) &&
                    string.Equals(row.PriceText, MatMoney(_materialsById[row.PositionId].Price), StringComparison.Ordinal)) &&
                (field != "purchase_price" || row.Plan == _materialsById[row.PositionId].Plan &&
                    row.HasFact == (_materialsById[row.PositionId].Fact is not null) &&
                    row.UnitCost == _materialsById[row.PositionId].UnitCost &&
                    string.Equals(row.CostRaw, MaterialsPlanInput(_materialsById[row.PositionId]), StringComparison.Ordinal))
                ? new[] { row.PositionId } : null;

        // Filtering changes visibility, never the displayed aggregate's member IDs.
        // Keep legacy full-group semantics, including collapsed/filtered children.
        // The SQL adapter still proves the entire identity group at execution.
        // Supplier-dependent groups need separate supplier ownership evidence.
        var maxGroupSize = field is ("price" or "purchase_price")
            ? SqlPurchasePriceKeyCommand.MaxOwnedPositions : SqlPurchasePriceWriteCommand.MaxPositions;
        if (_materialsMode != "same" || field is not ("price" or "purchase_price" or "cost_note" or "cost_color") ||
            row.MemberIds.Length < 2 || row.MemberIds.Length > maxGroupSize ||
            !row.MemberIds.All(Eligible))
            return null;
        var key = MaterialsMerge.IdentityKey(row.Name, row.Unit);
        var ids = row.MemberIds.Order().ToArray();
        if (!_materialsTop.Where(p => MaterialsMerge.IdentityKey(p.Name, p.Unit) == key)
            .Select(p => p.Id).Order().SequenceEqual(ids)) return null;
        if (field == "cost_note")
        {
            if(ids.Any(id=>originals.AdditionalText[(id,field)].IsIndependentCompanyRootMaterialNote))return null;
            var first = _materialsById[ids[0]].CostNote;
            var shown = ids.Any(id => !string.Equals(_materialsById[id].CostNote, first, StringComparison.Ordinal))
                ? "разные" : first;
            if (!string.Equals(row.NoteText, shown, StringComparison.Ordinal)) return null;
        }
        if (field == "price")
        {
            var prices = ids.Select(id => Money.Round2(_materialsById[id].Price)).ToHashSet();
            if (row.PriceRaw.Length != 0 ||
                !string.Equals(row.PriceText, MaterialsMergedPriceText(prices), StringComparison.Ordinal)) return null;
        }
        if (field == "purchase_price")
        {
            var costs = ids.Select(id => _materialsById[id].UnitCost is decimal unit
                ? (decimal?)Money.Round2(unit) : null).ToHashSet();
            if (row.CostRaw.Length != 0 ||
                !string.Equals(row.CostText, MaterialsMergedCostText(costs), StringComparison.Ordinal)) return null;
        }
        return ids;
    }

    private IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? KnownFirstSummarySupplierWitness(
        ScopedCellBurst burst,ScopedCellInput supplier,SqlEstimateIdentityOriginal identity,long nextId)
    {
        var display=burst.SummaryPrices??(_firstSupplierPeers.TryGetValue(burst,out var peers)?peers.Display:null);
        if(display is null || !ReferenceEquals(display,_summarySalePreviewOwner) ||
            supplier.Command.Adapter is not SqlMaterialSupplierCreateCommand {IsKnownFirstSummaryRoot:true} creation ||
            _scopedSummaryCursor is not {} cursor || !cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
            _summaryFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true ||
            _scopedSummarySuppliers?.TryGetValue(supplier.Id,out var witness)!=true)return null;
        var summary=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{supplier.Id,witness}};
        return creation.MatchesIndependentFirstSummary(identity,summary,nextId)?summary:null;
    }

    // One typed known first-supplier ticket may share its FIFO with unrelated
    // literal roots. Supplier creation owns its generated receipt, never the
    // incoming price. Both cost tabs use the same exact independent-prefix
    // proof, whether the supplier was the first or an intervening operation.
    private bool KnownFirstSupplierPriceLane(ScopedCellBurst burst,long id,string? field,string mode,
        SqlWritePreparedCommand? prepared=null,bool accepted=false,bool readingOwn=false)
    {
        var count=burst.Accepted.Count-(accepted?1:0);
        var ownReader=readingOwn && _inputReadback is {Count:1} lease && lease.Mode==mode &&
            ReferenceEquals(lease.Burst,burst) && InputVisitCurrent(lease) &&
            ExactSoleKnownFirstSupplier(burst,mode) is not null && CanContinueInputReadback(lease.Request,lease.Read,burst);
        var continued=OwnFirstSupplierReadPrefix(burst,mode);
        if(field is not ("price" or "purchase_price") || mode is not ("materials" or "summary") ||
            readingOwn && !ownReader || _scopedEstimateIdentity is not {} identity ||
            !OrdinaryMixedRootLane(burst,identity,mode) || !ScopedCellBurstCurrent(burst,mode,readingOwn:readingOwn) ||
            burst.SupersededOwnRead is not null && !continued || burst.CrossNoteSeries is not null ||
            count<1 || count>=SqlWriteQueueMode.MaxPendingCommands ||
            !accepted && (_inputReadback is not null && !ownReader ||
                (burst.Running ? _saveAwaitingReadback :
                    !_saveAwaitingReadback || burst.Next!=burst.Accepted.Count || burst.Pending.Count!=0 ||
                    !burst.Accepted.All(a=>OwnCellReceipt(burst,a)))))return false;
        var suppliers=burst.Accepted.Take(count).Where(a=>a.Command.Adapter is SqlMaterialSupplierCreateCommand).ToArray();
        if(suppliers is not [var supplier] || supplier.Field!="supplier" || supplier.Id==id ||
            supplier.Command.Adapter is not SqlMaterialSupplierCreateCommand creation || !CurrentReceipt(supplier,generated:true))return false;
        SqlMaterialSupplierAbsence? absence=null;
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? summary=null;
        if(mode=="materials")
        {
            if(_scopedMaterialsSupplier is not {Locked:false,CanCreateSupplierRow:true} basis ||
                !ReferenceEquals(basis.Cursor,_scopedMaterialsCursor) || !basis.Cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
                _materialsFeedObserved?.IsSameCompletedCheckpoint(basis.Cursor)!=true ||
                !basis.Absent.TryGetValue(supplier.Id,out absence) ||
                !creation.MatchesFrozenIndependentFirstMaterial(identity,absence))return false;
        }
        else if((summary=KnownFirstSummarySupplierWitness(burst,supplier,identity,id)) is null)return false;
        bool Compatible(SqlEstimateIdentityCommand.IndependentRootInput proof)=>
            absence is not null?proof.CanPrecedeFirstMaterialSupplier(supplier.Command,absence):
                summary is not null && proof.CanPrecedeFirstSummarySupplier(supplier.Command,summary);
        var prefix=SqlEstimateIdentityCommand.IndependentRootInput.Prefix.Empty;
        foreach(var entry in burst.Accepted.Take(count))
        {
            if(ReferenceEquals(entry,supplier))continue;
            if(entry.Id==id || entry.Id==supplier.Id || !DirectInput(entry.Command) || !CurrentReceipt(entry) ||
                !(entry.Field is "qty" or "price" or "purchase_price" || mode=="materials" && entry.Field=="cost_note") ||
                IndependentRootInput(identity,mode,entry.Command,entry.Id,entry.Field) is not {} proof ||
                !Compatible(proof) || prefix.Append(proof) is not {} advanced ||
                entry.Completion.IsCompleted && !proof.Confirmed(entry.Completion.Result.ScopedResult,_scopedSession))return false;
            prefix=advanced;
        }
        if(MixedRootNumber(mode,id,field) is not {FormulaEvidence.Value:null} number ||
            !SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,number))return false;
        if(accepted && (burst.Accepted[^1] is not {} last || last.Id!=id || last.Field!=field ||
            !ReferenceEquals(last.Command,prepared) || !CurrentReceipt(last)))return false;
        if(prepared is null)return !accepted; // editor offer, not admission
        if(!DirectInput(prepared) || !IsDirectCostBurstScalarCommand(prepared,id,field) ||
            !ScopedQueueIntentCurrent(prepared,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            IndependentRootInput(identity,mode,prepared,id,field,number) is not {} next ||
            !Compatible(next) || prefix.Append(next) is null)return false;
        return !accepted || !burst.Accepted[^1].Completion.IsCompleted ||
            next.Confirmed(burst.Accepted[^1].Completion.Result.ScopedResult,_scopedSession);

        bool CurrentReceipt(ScopedCellInput entry,bool generated=false) =>
            ScopedQueueIntentCurrent(entry.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            PendingOrConfirmedPrice(entry) && (!entry.Completion.IsCompleted ||
                OwnFinancialRootReceipt(burst,entry,recorded:entry.ConfirmedReceipt is not null,out var own) &&
                (!generated || own?.GeneratedIdentity is not null));
    }

    // Only the literal, native root value can follow another row through the КП
    // FIFO. The ordinary target planner still proves the displayed value and ID.
    // The verified warm visit can retain a real pending Materials slot,
    // but its original editor owner still points at the visit before КП.
    // Reattach that very same physical row/token to the observed return,
    // only when a distinct native literal editor is actually opening.
    private void RebindWarmMaterialsOrigin(MaterialsRow candidate,string field)
    {
        if(field is not ("qty" or "price") || _inputReadback is not null || _saveAwaitingReadback ||
            _refreshing || _reloadCancellation is not null || _doc.CompanyId is not null || !OrdinaryEstimateMoneyOwner ||
            _visibleEstimateMode!="materials" || _materialsMode!="kp" || _materialsSort!="kp" ||
            _scopedCellBurst is not {Running:true,Arrival:null,CostTabOwner:{} oldOwner,CostTabReadOwner:null,
                SupersededOwnRead:null,GroupLane:null,PurchasePair:null,FinancialRootBasis:null,Accepted:[var first]} burst ||
            oldOwner() || first.Field is not ("qty" or "price") || first.Id==candidate.PositionId ||
            first.Completion.IsCompleted || first.ConfirmedReceipt is not null || first.PricePreview is null ||
            !DirectInput(first.Command) || !IndependentRootCandidate(burst,candidate.PositionId,field,"materials") ||
            NavigableCellTab is not {Mode:"materials",Navigated:true,EstimateArrival:not null,MaterialsOriginReturn:{} returning,Row:MaterialsRow origin} tab ||
            !ReferenceEquals(tab.Burst,burst) || !returning() ||
            origin.PositionId!=first.Id || origin.IsGroup || origin.IsSub || origin.IsSystemHeader || origin.HasChildren ||
            candidate is not {IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,HasFact:false,
                Source:{ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} target} ||
            candidate.PositionId!=target.Id || !ReferenceEquals(target,_materialsById.GetValueOrDefault(target.Id)) ||
            _scopedMaterialsCells is not {} native || _scopedCells is not {} kp ||
            !SameWarmRootNumbers(kp,native,target.Id,burst.Cursor.ProtocolEpoch) ||
            _materialsSalePreviews.Count!=1 || MaterialsGrid is not {} grid ||
            !GridSelectionScope.IsCurrentRow(grid,candidate) || !GridSelectionScope.IsCurrentRow(grid,origin))return;
        var scalar=first.Field=="price"?(MaterialDisplayCell?)MaterialDisplayCell.Sale:null;
        if(!_materialsSalePreviews.TryGetValue((origin,scalar),out var paint) ||
            paint.SettledAfter!=long.MaxValue || paint.Visit==_materialsFeedVisit ||
            !CurrentMaterialMoneyPair(paint,origin,first,out var before,out var after,displayOnly:true) ||
            (first.Field=="price" ? !SqlServerCostSummary.MatchesRootSaleSnapshot(first.Command,before,after) ||
                !origin.OwnsLiteralPriceToken(MaterialDisplayCell.Sale,paint.Token,false) :
                !MaterialMoneyBatch.MatchesLiteralRootNumber(first.Command,before,after,"qty") ||
                !QuantityPreviews.TryGetValue(origin,out var slot) ||
                _costTabPreviews.GetValueOrDefault(slot) is not {} quantity || !ReferenceEquals(quantity.Row,origin) ||
                !slot.OwnsPaint(quantity.Edit,false) || origin.PreviewQtyText!=quantity.Edit.Text))return;
        var owner=new MaterialPaintOwner(_materialsFeedVisit,_contractId,burst.Nonce,_materialsData);
        var rows=grid.ItemsSource; var cursor=_scopedMaterialsCursor; var observed=_materialsFeedObserved;
        var parent=origin.Parent; var order=_materialsOrderVersion; var load=_materialsLoadVersion;
        bool Owns()=>owner.Current(this) && OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && _materialsMode=="kp" &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(rows,grid.ItemsSource) &&
            ReferenceEquals(native,_scopedMaterialsCells) && ReferenceEquals(kp,_scopedCells) &&
            ReferenceEquals(cursor,_scopedMaterialsCursor) && ReferenceEquals(cursor,_materialsFeedBasis) &&
            ReferenceEquals(observed,_materialsFeedObserved) && cursor?.IsSameCompletedCheckpoint(burst.Cursor)==true &&
            observed?.IsSameCompletedCheckpoint(burst.Cursor)==true && order==_materialsOrderVersion && load==_materialsLoadVersion &&
            ReferenceEquals(origin.Parent,parent) && ReferenceEquals(origin.Source,before) && GridSelectionScope.IsCurrentRow(grid,origin);
        if(!Owns() || !returning() || first.Completion.IsCompleted || first.ConfirmedReceipt is not null)return;
        // No new operation, projection, receipt or queue: the old callback
        // still settles this exact token. The next editor and FIFO independently
        // recheck its own native target and the ordinary independent prefix.
        paint.Visit=owner.Visit;
        burst.CostTabOwner=Owns;
    }

    // A settled ordinary root can lend only its actual mandatory readback
    // to the observed return. Capture the original display tokens before ACK;
    // do not install a read owner while RebindWarmMaterialsOrigin can run.
    private Action<PendingCellOutcome>? RetainReturnedMaterialsScalarReader(ScopedCellBurst burst,ScopedMaterialsEditor editor,
        SqlWritePreparedCommand prepared,Action<PendingCellOutcome>? complete)
    {
        var row=editor.Row;var field=editor.Field;
        if(complete is null || field is not ("qty" or "price") || _doc.CompanyId is not null || !OrdinaryEstimateMoneyOwner ||
            _materialsMode!="kp" || _materialsSort!="kp" || ExportFilter() is not {Query.Length:0,NoCost:false,NoPrice:false,SystemId:null} filter ||
            burst is not {Running:true,CostTabOwner:{} writer,CostTabReadOwner:null,Arrival:null,GroupLane:null,CompanyRows:null,
                PurchasePair:null,FinancialRootBasis:null,AddressedPurchaseLane:false,CrossNotesJoined:false,Accepted:[var first]} ||
            first.Field!=field || first.Id!=row.PositionId || !ReferenceEquals(first.Command,prepared) || !DirectInput(prepared) ||
            prepared.Adapter is not SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} ||
            row.IsGroup || row.IsSub || row.IsSystemHeader || row.HasChildren || row.HasFact ||
            row.Source is not {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} source || first.Id!=source.Id ||
            first.Id is <=0 or >int.MaxValue || _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows) ||
            index.MountedPosition((int)first.Id) is not {IsVirtual:false,IsGroup:false,IsSub:false,IsAreaSummary:false,OutOfKp:false} estimateRow ||
            _scopedMaterialsCells is not {} native || !ReferenceEquals(editor.Originals,native) || _scopedCells is not {} kp ||
            !SameWarmRootNumbers(kp,native,first.Id,burst.Cursor.ProtocolEpoch) ||
            estimateRow.Source.SystemId!=source.SystemId || estimateRow.Source.Name!=source.Name || estimateRow.Source.Unit!=source.Unit ||
            estimateRow.Source.Qty!=source.Qty || estimateRow.Source.Price!=source.Price ||
            _scopedMaterialsCursor is not {IsPartial:false} cursor || !ReferenceEquals(editor.Cursor,cursor) ||
            !ReferenceEquals(cursor,_materialsFeedBasis) || !cursor.IsSameCompletedCheckpoint(burst.Cursor) ||
            _materialsFeedObserved is not {IsPartial:false} observed || !observed.IsSameCompletedCheckpoint(burst.Cursor) ||
            MaterialsGrid is not {ItemsSource:{} items} grid || _acceptedCellTab is not {Mode:"materials",Row:MaterialsRow origin} tab ||
            !ReferenceEquals(tab.Burst,burst) || !ReferenceEquals(tab.Grid,grid) || !ReferenceEquals(tab.Rows,items) || !ReferenceEquals(row,origin))return complete;
        var scalar=field=="price"?(MaterialDisplayCell?)MaterialDisplayCell.Sale:null;
        if(_materialsSalePreviews.Count!=1 || _materialsSalePreviews.GetValueOrDefault((row,scalar)) is not {} paint ||
            paint.SettledAfter!=long.MaxValue || paint.Visit!=editor.Visit ||
            !CurrentMaterialMoneyPair(paint,row,first,out var before,out var after,displayOnly:true) || !ReferenceEquals(before,source))return complete;
        CostTabIdentityPreview? quantity=null;
        if(field=="price")
        {
            if(!SqlServerCostSummary.MatchesRootSaleSnapshot(prepared,before,after) || !row.OwnsLiteralSaleToken(paint.Token,false))return complete;
        }
        else
        {
            if(!MaterialMoneyBatch.MatchesLiteralRootNumber(prepared,before,after,"qty") || !row.OwnsQuantityMoneyToken(paint.Token,false) ||
                !QuantityPreviews.TryGetValue(row,out var slot) || _costTabPreviews.GetValueOrDefault(slot) is not {} qty ||
                !ReferenceEquals(qty.Row,row) || qty.Settled || !slot.OwnsPaint(qty.Edit,false) || row.PreviewQtyText!=qty.Edit.Text)return complete;
            quantity=qty;
        }
        var session=_scopedSession;var order=_materialsOrderVersion;var load=_materialsLoadVersion;var parent=row.Parent;
        var estimateSource=estimateRow.Source;var data=editor.Snapshot;
        bool ReturnedFrame()=>ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.CostTabOwner,writer) && !writer() &&
            burst.Accepted is [var accepted] && ReferenceEquals(accepted,first) && burst.Next==1 && burst.Pending.Count==0 &&
            ExactInputReceipt(burst,first) && OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && _visibleEstimateMode=="materials" &&
            MaterialsPanel.IsVisible && _materialsMode=="kp" && _materialsSort=="kp" && filter==ExportFilter() &&
            !_materialsBusy && !_materialsLoading && !_materialsSearchDirty && !_materialsFilterDeferred &&
            !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            session==_scopedSession && order==_materialsOrderVersion && load==_materialsLoadVersion &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) && ReferenceEquals(data,_materialsData) &&
            ReferenceEquals(native,_scopedMaterialsCells) && ReferenceEquals(kp,_scopedCells) && ReferenceEquals(cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(cursor,_materialsFeedBasis) && ReferenceEquals(observed,_materialsFeedObserved) &&
            ReferenceEquals(estimateSource,estimateRow.Source) && ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            ReferenceEquals(row.Parent,parent) && GridSelectionScope.IsCurrentRow(grid,row) &&
            ReferenceEquals(tab,NavigableCellTab) && tab.Navigated && tab.MaterialsOriginReturn?.Invoke()==true &&
            _materialsSalePreviews.Count==1 && RetainedMaterialsScalarPaintCurrent(row,first,scalar,paint,before,after,quantity);
        return outcome=>
        {
            complete(outcome);
            if(outcome!=PendingCellOutcome.Confirmed || burst.CostTabReadOwner is not null || !ReturnedFrame())return;
            var visit=_materialsFeedVisit;
            // Exactly this settled paint now belongs to the returned visit so
            // the existing authoritative reader can retire it. A new editor,
            // stale receipt, different token or unknown COMMIT cannot retag it.
            paint.Visit=visit;
            burst.CostTabReadOwner=()=>!burst.Running && _saveAwaitingReadback && !_scopedWritePending &&
                visit==_materialsFeedVisit && paint.Visit==visit && ReturnedFrame();
        };
    }

    private bool RetainedMaterialsScalarPaintCurrent(MaterialsRow row,ScopedCellInput first,MaterialDisplayCell? scalar,
        MaterialsSalePreview paint,CostMaterialsPosition before,CostMaterialsPosition after,CostTabIdentityPreview? quantity) =>
        ReferenceEquals(paint,_materialsSalePreviews.GetValueOrDefault((row,scalar))) && paint.SettledAfter!=long.MaxValue &&
        CurrentMaterialMoneyPair(paint,row,first,out var currentBefore,out var currentAfter,displayOnly:true) &&
        ReferenceEquals(currentBefore,before) && ReferenceEquals(currentAfter,after) &&
        (quantity is null ? row.OwnsLiteralSaleToken(paint.Token,true) : quantity.Settled && row.OwnsQuantityMoneyToken(paint.Token,true) &&
            ReferenceEquals(quantity,_costTabPreviews.GetValueOrDefault(quantity.Display)) && quantity.Display.OwnsPaint(quantity.Edit,true) &&
            row.PreviewQtyText==quantity.Edit.Text);

    // Only the exact returned A reader can lend its unpublished reconciliation
    // to B's ordinary native editor. The original writer remains retired.
    private ScopedMaterialsEditor? ContinueReturnedMaterialsScalarReadback(object sender,DataGridBeginningEditEventArgs e,
        ScopedCellBurst burst,InputReadback lease)
    {
        if(_doc.CompanyId is not null || !OrdinaryEstimateMoneyOwner || _visibleEstimateMode!="materials" || !MaterialsPanel.IsVisible ||
            _materialsMode!="kp" || _materialsSort!="kp" || ExportFilter() is not {Query.Length:0,NoCost:false,NoPrice:false,SystemId:null} filter ||
            !ReferenceEquals(sender,MaterialsGrid) || MaterialsGrid is not {IsReadOnly:false,ItemsSource:{} items} grid ||
            GridEditInteraction.EditingCellContent(grid) is not null || new[]{EstimateGrid,SummaryGrid,TotalsGrid}.Any(HasGridEdit) ||
            ScopedMaterialsField(e.Column.Header?.ToString()??"") is not {} field || field is not ("qty" or "price") ||
            e.Row.Item is not MaterialsRow {IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,HasFact:false,
                Source:{ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} source} row ||
            row.PositionId!=source.Id || !ReferenceEquals(grid.ItemContainerGenerator.ItemFromContainer(e.Row),row) ||
            !GridSelectionScope.IsCurrentRow(grid,row) || !ReferenceEquals(source,_materialsById.GetValueOrDefault(source.Id)) ||
            lease.Count!=1 || !InputVisitCurrent(lease) || burst is not {Running:false,CostTabOwner:{} oldWriter,CostTabReadOwner:{} oldReader,
                SupersededOwnRead:null,GroupLane:null,CompanyRows:null,Arrival:null,AdoptedPrefix:null,PurchasePair:null,FinancialRootBasis:null,
                LinkedPriceSeries:null,AddressedPurchaseLane:false,CrossNotesJoined:false,Accepted:[var first]} ||
            !ReferenceEquals(lease.Burst,burst) || oldWriter() || !oldReader() || first.Id==source.Id || first.Field is not ("qty" or "price") ||
            !ExactInputReceipt(burst,first) || NavigableCellTab is not {Mode:"materials",Navigated:true,MaterialsOriginReturn:{} returning,Row:MaterialsRow origin} tab ||
            !ReferenceEquals(tab.Burst,burst) || !ReferenceEquals(tab.Grid,grid) || !ReferenceEquals(tab.Rows,items) || !returning() ||
            origin.PositionId!=first.Id || !GridSelectionScope.IsCurrentRow(grid,origin) ||
            _scopedReadNonce is not {} nonce || _scopedMaterialsCursor is not {IsPartial:false} cursor ||
            _scopedCursor is not {IsPartial:false} parent || _materialsFeedObserved is not {IsPartial:false} seen ||
            !cursor.IsSameCompletedCheckpoint(parent) || !seen.IsSameCompletedCheckpoint(parent) || !ReferenceEquals(cursor,_materialsFeedBasis) ||
            _scopedMaterialsCells is not {} native || _scopedCells is not {} kp || _materialsData is not {} data ||
            !SameWarmRootNumbers(kp,native,source.Id,parent.ProtocolEpoch) || !IndependentRootCandidate(burst,source.Id,field,"materials",confirmed:true) ||
            native.Numbers.GetValueOrDefault((source.Id,field)) is not {FormulaEvidence.Value:null} ||
            _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows) || first.Id is <=0 or >int.MaxValue || source.Id is <=0 or >int.MaxValue ||
            index.MountedPosition((int)first.Id) is not {IsVirtual:false,IsGroup:false,IsSub:false,IsAreaSummary:false,OutOfKp:false} estimateA ||
            index.MountedPosition((int)source.Id) is not {IsVirtual:false,IsGroup:false,IsSub:false,IsAreaSummary:false,OutOfKp:false} estimateB ||
            estimateB.Source.SystemId!=source.SystemId || estimateB.Source.Name!=source.Name || estimateB.Source.Unit!=source.Unit ||
            estimateB.Source.Qty!=source.Qty || estimateB.Source.Price!=source.Price ||
            ScopedMaterialsTargets(row,field,probeReadback:true) is not [var id] || id!=source.Id ||
            CaptureMaterialsEdit(row,e.Column,field,cursor,nonce,[id],null) is not {IsComplexGroup:false,GroupPriceHandoff:false,
                FinancialRoot:null,FinancialSale:null,FinancialPlan:null,CompanyQuantityBasis:null,CostCurrentQuantity:null,
                CostTabIdentity:null,RepeatQuantity:null,DiscountNote:null} fresh)return null;
        var scalar=first.Field=="price"?(MaterialDisplayCell?)MaterialDisplayCell.Sale:null;
        var visit=_materialsFeedVisit;
        if(_materialsSalePreviews.Count!=1 || _materialsSalePreviews.GetValueOrDefault((origin,scalar)) is not {} paint || paint.Visit!=visit ||
            !CurrentMaterialMoneyPair(paint,origin,first,out var before,out var after,displayOnly:true))return null;
        CostTabIdentityPreview? quantity=null;
        if(first.Field=="qty")
        {
            if(!QuantityPreviews.TryGetValue(origin,out var slot) || _costTabPreviews.GetValueOrDefault(slot) is not {} qty ||
                !ReferenceEquals(qty.Row,origin))return null;
            quantity=qty;
        }
        var order=_materialsOrderVersion;var load=_materialsLoadVersion;var originParent=origin.Parent;var targetParent=row.Parent;
        var built=_materialsBuilt;
        var sourceA=estimateA.Source;var sourceB=estimateB.Source;
        bool Owner()=>ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) &&
            OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible &&
            _materialsMode=="kp" && _materialsSort=="kp" && filter==ExportFilter() && !_materialsBusy && !_materialsLoading &&
            !_materialsSearchDirty && !_materialsFilterDeferred && !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            MaterialsEditorRecoveryOwner(fresh) && visit==_materialsFeedVisit && paint.Visit==visit && order==_materialsOrderVersion && load==_materialsLoadVersion &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) && ReferenceEquals(data,_materialsData) &&
            ReferenceEquals(built,_materialsBuilt) && _materialsRevision==_serverRevision &&
            ReferenceEquals(native,_scopedMaterialsCells) && ReferenceEquals(kp,_scopedCells) && ReferenceEquals(parent,_scopedCursor) &&
            ReferenceEquals(cursor,_scopedMaterialsCursor) && ReferenceEquals(cursor,_materialsFeedBasis) && ReferenceEquals(seen,_materialsFeedObserved) &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) && ReferenceEquals(sourceA,estimateA.Source) && ReferenceEquals(sourceB,estimateB.Source) &&
            ReferenceEquals(row.Source,source) && ReferenceEquals(source,_materialsById.GetValueOrDefault(id)) && ReferenceEquals(row.Parent,targetParent) &&
            ReferenceEquals(origin.Parent,originParent) && GridSelectionScope.IsCurrentRow(grid,origin) && GridSelectionScope.IsCurrentRow(grid,row) &&
            ExactInputReceipt(burst,first) && RetainedMaterialsScalarPaintCurrent(origin,first,scalar,paint,before,after,quantity);
        return TryRebindReturnedCostScalarReadback(lease,oldWriter,oldReader,Owner)?fresh:null;
    }

    private bool MaterialsBurstScalarReady(MaterialsRow row, string field, bool probeReadback = false)
    {
        if (_scopedCellBurst is {CrossNotesJoined:true} joined &&
            (field is not ("cost_note" or "qty" or "price" or "purchase_price") || row.IsGroup || row.IsSub ||
             !CrossNoteMaterialsPrefix(joined,readingOwn:probeReadback) ||
             !IndependentRootCandidate(joined,row.PositionId,field,"materials",confirmed:probeReadback) ||
             field!="cost_note" && MixedRootNumber("materials",row.PositionId,field) is not {FormulaEvidence.Value:null})) return false;
        if (!probeReadback && _scopedCellBurst is {} noteBurst && CrossTabNoteEditor(noteBurst,row,row.PositionId,field,"materials") is not null)return true;
        // A new price can use only a DIFFERENT proved root; never the
        // now-obsolete vacant procurement witness or an unpublished readback.
        if (_scopedCellBurst is {CompanyFirstMaterial:not null} companySupplier)
            return CompanyFirstMaterialEditorAvailable(companySupplier,row.PositionId,"materials",field) &&
                _scopedMaterialsCursor is { } companyCursor && MaterialsFinancialRootOperand(row,field,companyCursor) is not null;
        if (_scopedCellBurst is {} supplierBurst &&
            supplierBurst.Accepted.Any(a=>a.Command.Adapter is SqlMaterialSupplierCreateCommand) &&
            !KnownFirstSupplierPriceLane(supplierBurst,row.PositionId,field,"materials",readingOwn:probeReadback)) return false;
        var noteProbe=field=="cost_note";
        bool MixedNote(ScopedCellBurst burst)=>ConfirmedMixedNoteEditor(burst,row.PositionId,noteProbe?"cost_note":field,"materials") ||
            IndependentRootCandidate(burst,row.PositionId,noteProbe?"cost_note":field,"materials",confirmed:probeReadback);
        if (_scopedCellBurst is {} textBurst && (probeReadback || textBurst.SupersededOwnRead is not null) &&
            OrdinaryIdentityTextPrefix(textBurst) && field is not ("name" or "unit") &&
            !ConfirmedRootTextsBeforeNumber(textBurst,row.PositionId,field,"materials") && !MixedNote(textBurst)) return false;
        if (_scopedCellBurst?.FinancialRootBasis is not null)
            return _scopedMaterialsCursor is { } financialCursor && MaterialsFinancialRootOperand(row,field,financialCursor) is not null;
        if (_scopedCellBurst?.LinkedQuantities is not null)
            return !probeReadback && _scopedMaterialsCursor is { } linkedCursor &&
                CaptureMaterialsLinkedQuantity(row,field,linkedCursor) is not null;
        if (_scopedCellBurst?.CompanyRows is not null)
            return !probeReadback && CompanyQuantityAvailable(row.PositionId, "materials") &&
                _scopedMaterialsCursor is { } cursorForQuantity && ScopedMaterialsCompanyQuantityBasis(row, field, cursorForQuantity) is not null;
        if (field == "cost_note")
        {
            // The note itself comes from its own typed, immutable Materials original. A
            // matching ordinary price root on both views proves the narrow row family only.
            if (!OrdinaryEstimateMoneyOwner || _scopedMaterialsCursor is not { IsPartial:false } floor ||
                _materialsFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
                _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
                _scopedMaterialsCells is not { } native || !native.AdditionalText.TryGetValue((row.PositionId,field),out var note) ||
                note is not { Schema32Fixture:true, EstimateScalarOnly:false, ParentId:null, StageSourceId:null, ComponentNumeric:false } ||
                !native.Numbers.TryGetValue((row.PositionId,"price"),out var sale) ||
                !SqlPlainPositionRead.SameIdentity(note,sale.Identity) || note.Field != field ||
                note.ProtocolEpoch != floor.ProtocolEpoch || note.ContractId != _contractId ||
                _scopedCellBurst is { } prior && !MixedNote(prior) && (ContainsMaterialComponent(prior) ||
                    prior.Accepted.Any(a=>a.Id==row.PositionId || !DirectInput(a.Command) ||
                        !(a.Command.Adapter is SqlSchema32NoteCommand { IsSingleMaterialNote:true } ||
                          a.Field is ("qty" or "price" or "purchase_price") && IsDirectCostBurstScalarCommand(a.Command,a.Id,a.Field))))) return false;
            field="price";
        }
        // Confirmed ordinary note pairs have independent native values. Other
        // same-row/specialized shapes retain the existing exclusions.
        if (_scopedCellBurst is { } mixed && mixed.Accepted.Any(a=>a.Command.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true}) &&
            !MixedNote(mixed) && (field is not ("qty" or "price" or "purchase_price") || row.IsSub || mixed.Accepted.Any(a=>a.Id==row.PositionId)))
            return false;
        if (row.IsSub && field == "qty") return MaterialsComponentBurstReady(row);
        if (_scopedCellBurst is { } active && ContainsMaterialComponent(active) &&
            (field is not ("price" or "purchase_price") || !MaterialsMixedRootPriceSourceReady(active,row))) return false;
        if (field is "name" or "unit")
            return !_materialsFilterDeferred && MaterialsPanel.IsVisible && _scopedMaterialsCursor is { } visible &&
                (_materialsMode != "sup" || row.Parent is { } header && GridSelectionScope.IsCurrentRow(MaterialsGrid, header)) &&
                IdentityBurstReady(MaterialsCostTabIdentity(row, field, visible), row.PositionId, field, "materials",probeReadback);
        if (field is not ("qty" or "price" or "purchase_price") || _materialsMode != "kp" ||
            _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible || _inlineStagesOn || _doc.IsStage || !_isKp ||
            _materialsFilterDeferred || row.IsGroup || row.IsSub || row.IsSystemHeader || row.HasChildren || row.HasFact ||
            row.Source is not { ParentId: null, NativeProcurementId: null, Fact: null, Work: false, IsAreaSummary: false } source ||
            row.PositionId != source.Id || !_materialsById.TryGetValue(source.Id, out var shown) || !ReferenceEquals(source, shown) ||
            _estimate is not { Locked: false } document || _scopedCursor is not { IsPartial: false } owner ||
            _scopedMaterialsCursor is not { IsPartial: false } cursor || !cursor.IsCompletedContinuationOf(owner) ||
            _materialsFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            _scopedMaterialsCells is not { } originals || !originals.Numbers.TryGetValue((source.Id, field), out var cell) ||
            _scopedCells is not { } basis || !basis.Numbers.TryGetValue((source.Id, field), out var reference) ||
            cell.Identity is not { ParentId: null, ComponentNumeric: false } || cell.Identity.ProtocolEpoch != cursor.ProtocolEpoch ||
            !SqlPlainPositionRead.SameIdentity(cell.Identity, reference.Identity) ||
            !cell.Value.Equals(reference.Value) || !cell.FormulaEvidence.Equals(reference.FormulaEvidence)) return false;
        // A real BeginningEdit can retire an unpublished read only after the
        // typed original and its plain source have passed the ordinary checks.
        bool WarmMaterialNumber(ScopedCellBurst series,WarmInputPrefix frozen) =>
            field=="purchase_price" ? WarmMaterialPlanPeer(series,frozen,source) : field is ("qty" or "price") &&
            WarmSalePeer(series,source.Id,cell) is {} other &&
            other.Source.Qty==source.Qty && other.Source.Price==source.Price && other.Source.SystemId==source.SystemId &&
            (WarmOtherRootNumber(series,frozen,source.Id,field) && CostRowPriceInputReady(series,cell) ||
                ReferenceEquals(frozen.Row,row) && WarmOpposingNumber(series,frozen,source.Id,cell));
        if (probeReadback) return _scopedCellBurst is { Running:false, CostTabOwner:not null } held &&
            held.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands &&
            (cell.FormulaEvidence.Value is null || ConfirmedRootTextsBeforeNumber(held,source.Id,field,"materials") || MixedNote(held)) &&
            (held.Arrival is not null ? WarmSiblingInput(held,"materials",probeReadback:true) is WarmInputPrefix adopted && WarmMaterialNumber(held,adopted) &&
                ScopedMaterialsFinancialSale(row,field,cursor) is null : !held.Accepted.Any(a=>a.Id==source.Id) ||
                    ConfirmedRootTextsBeforeNumber(held,source.Id,field,"materials") || MixedNote(held) ||
                    RepeatMaterialQuantity(held,row,field,readingOwn:true) is not null);
        return _scopedCellBurst is { } burst
            ? burst.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands &&
                (ScopedCellBurstCurrent(burst, "materials") && (CostRowPriceInputReady(burst,cell) ||
                    RepeatMaterialQuantity(burst,row,field) is not null ||
                    burst.SupersededOwnRead is not null && (ConfirmedRootTextsBeforeNumber(burst,source.Id,field,"materials") || MixedNote(burst))) ||
                 WarmSiblingInput(burst,"materials") is WarmInputPrefix prefix && WarmMaterialNumber(burst,prefix))
            : ScopedEstimateReady(document);
    }

    private bool WarmMaterialPlanPeer(ScopedCellBurst burst,WarmInputPrefix prefix,CostMaterialsPosition source) =>
        burst.Accepted is [var first] && ReferenceEquals(prefix.First,first) && first.Field is ("price" or "work_price") && first.Id!=source.Id &&
        first.Command.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} && prefix.Basis() && prefix.Owns() &&
        (first.Field!="work_price" || _scopedCells is {} workCells && ExactKpWorkValue(burst,first,prefix.Source.Source,workCells,out var work) &&
            prefix.Source.OwnsRootNumberPreview("work_price",work)) &&
        source.Id is >0 and <=int.MaxValue && RowViewIndex.MountedPosition((int)source.Id) is {} peer &&
        !peer.IsVirtual && !peer.IsGroup && !peer.IsSub && !peer.OutOfKp && HasPublishedIndependentLeaf(source.Id,burst.Cursor,burst.Nonce) &&
        _scopedCells is {} kp && CanProjectIndependentLeaf(peer.Source,"price",kp) && SameWarmMaterialPlanNative(burst,peer.Source,source);

    private bool AcceptMaterialsScalar(ScopedMaterialsEditor editor, SqlWritePreparedCommand prepared, string input,Action? onReserved=null)
    {
        var row = editor.Row;
        if (_estimate is not { } document || _scopedCursor is not { } owner || MaterialsGrid is not { } grid ||
            !ReferenceEquals(editor, _scopedMaterialsEditor) || editor.Ids is not [var id] || row.PositionId != id ||
            !ScopedQueueIntentCurrent(prepared, _sqlConnectionString, editor.Nonce, owner.ProtocolEpoch)) return false;
        var mode = _materialsMode; var parent = row.Parent;
        if (mode != "kp" && (mode != "sup" || editor.CostTabIdentity is null ||
            !MaterialsIdentityVisualTarget(mode, row) || prepared.Adapter is not SqlEstimateIdentityCommand { IsCostTabRootText: true }))
            return false;
        var source = grid.ItemsSource; var original = row.Source; var observed = _materialsFeedObserved;
        var order = _materialsOrderVersion; var load = _materialsLoadVersion;
        bool Owns() => !_detached && _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible &&
            mode == _materialsMode && ReferenceEquals(parent, row.Parent) &&
            (mode != "sup" || MaterialsIdentityVisualTarget(mode, row) && parent is not null && GridSelectionScope.IsCurrentRow(grid, parent) &&
                ReferenceEquals(editor.CostTabIdentity, MaterialsCostTabIdentity(row, editor.Field, editor.Cursor))) &&
            editor.Visit == _materialsFeedVisit && editor.Contract == _contractId &&
            ReferenceEquals(editor.Snapshot, _materialsData) && ReferenceEquals(editor.Originals, _scopedMaterialsCells) &&
            ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) && ReferenceEquals(observed, _materialsFeedObserved) &&
            ReferenceEquals(original, row.Source) && ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(source, grid.ItemsSource) &&
            order == _materialsOrderVersion && load == _materialsLoadVersion && GridSelectionScope.IsCurrentRow(grid, row);
        if (!Owns() || row.IsSub && (!MaterialsComponentBurstReady(row) ||
            !MaterialsComponentIntentReady(row, prepared))) return false;
        if (!row.IsSub && _scopedCellBurst is { } active && ContainsMaterialComponent(active) &&
            (!MaterialsMixedRootPriceSourceReady(active,row) || !SqlServerCostSummary.IndependentMaterialComponentPrice(active.Accepted[0].Command,prepared) ||
             row.Source is not { } native || !SqlServerCostSummary.MatchesRootPriceSnapshot(prepared,native))) return false;
        var initial = _scopedCellBurst is null;
        var burst = _scopedCellBurst ?? new ScopedCellBurst(document, owner, editor.Nonce, _sqlConnectionString, null) { CostTabOwner = Owns };
        var afterFirstSupplier=burst.Accepted.Any(a=>a.Command.Adapter is SqlMaterialSupplierCreateCommand);
        if(afterFirstSupplier && !KnownFirstSupplierPriceLane(burst,id,editor.Field,"materials",prepared)) return false;
        if (CrossTabNoteEditor(burst,row,id,editor.Field,"materials") is {} noteArrival)
            return EnqueueScopedBurstInput(burst,id,editor.Field,input,"Материалы: "+row.Name,prepared,
                ()=>
                {
                    var settle=editor.Field=="qty"?BeginPreparedCostTabQuantityPreview(row,editor.Ids,prepared):
                        BeginMaterialsPreparedPreview(editor,input,prepared,scalarPair:true);
                    return editor.Field=="cost_note" && settle is not null
                        ? outcome=>settle(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome):settle;
                },CaptureCostGridIdleRow(grid,row,Owns),noteHandoff:noteArrival,noteTargetOwner:Owns,onAccepted:onReserved);
        if ((burst.CostTabOwner is null || burst.AdoptedPrefix is not null) && burst.Accepted.Count!=0)
        {
            var field=editor.Field;
            if (field is not ("price" or "qty" or "purchase_price") || WarmSiblingInput(burst,"materials") is not WarmInputPrefix prefix ||
                source is null || row.Source is not {} targetNative ||
                PreparedMaterialMoneyRow(row,editor.Ids,prepared,field) is not {PreparedMoneyBatch:{} incoming} money ||
                !incoming.After.TryGetValue(id,out var after) ||
                (field=="purchase_price" ? !SqlServerCostSummary.MatchesRootPriceSnapshot(prepared,targetNative,after) ||
                    !WarmMaterialPlanPeer(burst,prefix,targetNative) || prepared.Adapter is not SqlPurchasePriceKeyCommand purchase ||
                    prefix.First.Command.Adapter is not SqlPurchasePriceKeyCommand estimateSale || !purchase.AllowsEstimatePriceAfterMaterialPurchase(estimateSale) ||
                    prefix.First.Command.DomainScope.ConflictsWith(prepared.DomainScope) :
                    field=="price" ? !SqlServerCostSummary.MatchesRootSaleSnapshot(prepared,targetNative,after) :
                    !MaterialMoneyBatch.MatchesLiteralRootNumber(prepared,targetNative,after,"qty"))) return false;
            if(ExactWarmSaleQuantityTail(burst) && !WarmMaterialScalarAfter(burst,burst.Accepted.Count,id,field,prepared))return false;
            var dependent=prefix.First.Id==id;
            SqlScopedNumericCell? sameField=null;
            MaterialsRow? combined=null;
            var firstBatch=prefix.Batch;
            var incomingCell=field=="purchase_price"?MaterialDisplayCell.Cost:field=="price"?MaterialDisplayCell.Sale:MaterialDisplayCell.Quantity;
            incoming.Scalar=incomingCell; incoming.NativeWriter=prepared;
            if (dependent)
            {
                if (!ReferenceEquals(prefix.Row,row) || editor.Originals?.Numbers.GetValueOrDefault((id,field)) is not {} dependentNative ||
                    !WarmOpposingNumber(burst,prefix,id,dependentNative) || prefix.First.Command.Adapter is not SqlPurchasePriceKeyCommand firstScalar ||
                    prepared.Adapter is not SqlPurchasePriceKeyCommand nextScalar || !nextScalar.FollowsLiteralEstimateField(firstScalar,dependentNative)) return false;
                sameField=incoming.OtherFieldOriginal=dependentNative;
                firstBatch=prefix.Batch with { Scalar=prefix.First.Field=="qty"?MaterialDisplayCell.Quantity:MaterialDisplayCell.Sale };
                combined=row.ComposeScalarPrice(firstBatch,incoming);
                if (combined is null) return false;
            }
            else if (prefix.First.Field=="price" && field is ("purchase_price" or "qty"))
            {
                if(field=="qty" && (!WarmOtherRootNumber(burst,prefix,id,field) ||
                    !WarmSaleQuantityCommands(prefix.First,id,prepared)))return false;
                firstBatch=prefix.Batch with {Scalar=MaterialDisplayCell.Sale};
            }
            else if (field=="purchase_price" && prefix.First.Field=="work_price") { } // no Materials work slot
            else if (!WarmOtherRootNumber(burst,prefix,id,field)) return false;
            var adopt=burst.AdoptedPrefix is null;
            return EnqueueScopedBurstInput(burst,id,editor.Field,input,"Материалы: "+row.Name,prepared,()=>
            {
                // CaptureAcceptedCellTab has now retired the borrowed visual prefix.
                // Adopt its already prepared row on the same display and settle it
                // with A's actual receipt; both native changes enter one aggregate.
                if(adopt && prefix.First.Field=="work_price") prefix.RetainWork(this,burst);
                else if (adopt)
                {
                    var paintOwner=new MaterialPaintOwner(editor.Visit,_contractId,editor.Nonce,editor.Snapshot);
                    prefix.Money.PreparedMoneyBatch=firstBatch;
                    var firstSale=prefix.First.Field=="price";
                    var first=PaintMaterialsCell(prefix.Row,firstSale?prefix.Money.PriceText:prefix.Money.MarkupText,
                        firstBatch.Scalar ?? MaterialDisplayCell.Markup,paintOwner,prefix.Money);
                    if(first is null) { InvalidateScopedBurstMoney(burst); return null; }
                    prefix.First.PricePreview+=first;
                    if(!firstSale) prefix.First.PricePreview+=BeginCostTabIdentityPreview(prefix.Row,"qty",prefix.Money.QtyText);
                    prefix.Retain(this,prefix.Row,firstBatch.Scalar);
                }
                var settle=BeginMaterialsCellDisplay(editor,field=="purchase_price"?money.CostText:field=="price"?money.PriceText:money.MarkupText,incomingCell,money,combined);
                if(settle is null) return null;
                if(field=="qty") settle+=BeginCostTabIdentityPreview(row,"qty",money.QtyText);
                prefix.Retain(this,row,incomingCell);
                return settle;
            },CaptureCostGridIdleRow(grid,row,Owns),handoff:(prefix,Owns),
                predecessor:dependent?prefix.First:null,otherFieldOriginal:sameField,onAccepted:onReserved);
        }
        if (!afterFirstSupplier && burst.Accepted.Count != 0 && (editor.Field=="cost_note" ||
            burst.Accepted.Any(a=>a.Command.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true})) &&
            !ScopedInputLaneAllows(burst,prepared)) return false;
        if(editor.RepeatQuantity is {} repeat)
        {
            var paint=PrepareMaterialQuantityRepeat(editor,burst,prepared,Owns);
            return paint is not null && EnqueueScopedBurstInput(burst,id,editor.Field,input,"Материалы: "+row.Name,prepared,
                paint,CaptureCostGridIdleRow(grid,row,Owns),predecessor:repeat,onAccepted:onReserved);
        }
        Func<Action<PendingCellOutcome>?>? pairPaint = null;
        if (!(burst.SupersededOwnRead is not null && (editor.CostTabIdentity is not null ||
                (ConfirmedRootTextsBeforeNumber(burst,id,editor.Field,"materials") || ConfirmedMixedNoteEditor(burst,id,editor.Field,"materials"))) && ScopedInputLaneAllows(burst,prepared)) &&
            !CostRowPriceIntentReady(burst, id, prepared, () => (pairPaint = PrepareMaterialsPricePair(editor, prepared, burst, Owns)) is not null)) return false;
        Action<PendingCellOutcome>? BeginScalar()
        {
            var complete=editor.Field is ("name" or "unit") ? BeginCostTabIdentityPreview(row,editor.Field,(string?)prepared.Intent.Changes[0].Desired.Value??"") :
                editor.Field=="qty" ? BeginPreparedCostTabQuantityPreview(row,editor.Ids,prepared) :
                pairPaint is null ? BeginMaterialsPreparedPreview(editor,input,prepared,scalarPair:true) : pairPaint();
            return initial?RetainReturnedMaterialsScalarReader(burst,editor,prepared,complete):complete;
        }
        return EnqueueScopedBurstInput(burst, id, editor.Field, input, "Материалы: " + row.Name, prepared,
            BeginScalar, CaptureCostGridIdleRow(grid, row, () =>
                    Owns() && ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor) &&
                    ScopedQueueIntentCurrent(prepared, burst.Connection, burst.Nonce, owner.ProtocolEpoch)),onAccepted:onReserved);
    }

    // The edit uses the actual Materials original, never the projected money as an editor basis.
    private abstract record StandaloneMaterialTail(AcceptedCellTab Tab, ScopedCellInput Prefix, ContractCellSaveQueue Queue)
    {
        internal ScopedCellBurst? Tail;
    }
    private sealed record DiscountNoteOffer(AcceptedCellTab Tab, ScopedCellInput Prefix, ContractCellSaveQueue Queue,
        AcceptedMoneyImage Image, Func<bool> Owner) : StandaloneMaterialTail(Tab,Prefix,Queue)
    {
        internal CancellationTokenSource? Painted;
        internal MaterialMoneyBatch? Sales;
    }
    private DiscountNoteOffer? _discountNoteOffer;
    private StandaloneMaterialTail? _submittedMaterialTail;
    private DiscountNoteOffer? _submittedDiscountNote => _submittedMaterialTail as DiscountNoteOffer;

    private DiscountNoteOffer? MaterialNoteAfterDiscount(MaterialsRow row,string field,DiscountNoteOffer? editing=null)
    {
        var offer=editing ?? _discountNoteOffer;
        var kind=field=="cost_price" ? SqlProcurementFieldCommand.FixtureKind : SqlSchema32NoteCommand.CommandKind;
        if (field is not ("cost_note" or "cost_price") || _materialsSalePreviews.Count!=0 || offer is null || offer.Tail is not null || !offer.Owner() || !OrdinaryEstimateMoneyOwner ||
            _visibleEstimateMode!="materials" || !MaterialsPanel.IsVisible || _scopedCellBurst is not null ||
            !ReferenceEquals(offer.Queue,_scopedQueue) || offer.Queue.Blocked || _serverConflict || _scopedUnresolved is not null ||
            _saveError is not null || _refreshing || _reloadCancellation is not null || _estimateReadbackPublicationPending ||
            _materialsFeedKinds?.Contains(kind)!=true || _scopedFeedKinds?.Contains(kind)!=true ||
            !offer.Tab.Navigated || row.IsSub || row.IsGroup || row.IsSystemHeader || row.HasChildren ||
            row.Source is not { ParentId:null, Work:false, IsAreaSummary:false } source || source.Id!=row.PositionId ||
            !_materialsById.TryGetValue(row.PositionId,out var own) || !ReferenceEquals(own,source) ||
            !PendingOrConfirmedPrice(offer.Prefix)) return null;
        if (field=="cost_price" && (offer.Sales is null || offer.Image.Positions.ContainsKey(row.PositionId) ||
            source is not {NativeProcurementId:>0,NativeSaleInputs:not null,Fact:null} ||
            _scopedMaterialsInvoiceFact?.DirectRoots?.Contains(row.PositionId)!=true ||
            _scopedMaterialsCursor is not {} cursor || ScopedMaterialsInvoiceFactTarget(row,cursor) is not [ _ ])) return null;
        if (offer.Image.Positions.ContainsKey(row.PositionId))
        {
            var linked=row.LinkedSaleSource;
            if (editing is not null)
            {
                if (_scopedMaterialsEditor is not {OpenedSale:{} opened} edit || !ReferenceEquals(row,edit.Row) ||
                    !ReferenceEquals(edit.DiscountNote,editing) || (linked is null ? !offer.Prefix.Completion.IsCompleted :
                        !ReferenceEquals(linked,opened))) return null;
                linked=opened; // only the exact captured editor may outlive withdrawal of the graph frame
            }
            if (!offer.Image.IsDiscountedMaterialSale(source,linked)) return null;
        }
        if (editing is null && (!ReferenceEquals(offer.Tab,NavigableCellTab) || offer.Prefix.Completion.IsCompleted ||
            offer.Painted is null || !ReferenceEquals(offer.Painted,offer.Tab.Display))) return null;
        if (_scopedWritePending && Volatile.Read(ref _pendingWrites)==1 && _scopedConfirmedReadback is null && !_saveAwaitingReadback)
            return offer;
        // Enter may occur after the graph ACK while the same editor held back publication.
        return editing is not null && !_scopedWritePending && Volatile.Read(ref _pendingWrites)==0 && _saveAwaitingReadback &&
            _scopedConfirmedReadback is {} ack && ReferenceEquals(ack.Command,offer.Prefix.Command) &&
            offer.Prefix.Completion.IsCompletedSuccessfully && ReferenceEquals(ack.Receipt,offer.Prefix.Completion.Result.ScopedResult?.Receipt)
            ? offer : null;
    }

    private bool SubmitDiscountMaterialNote(DiscountNoteOffer offer,ScopedMaterialsEditor editor,string input,SqlWritePreparedCommand note)
    {
        if (!ReferenceEquals(offer,MaterialNoteAfterDiscount(editor.Row,editor.Field,offer)) ||
            !ReferenceEquals(editor,_scopedMaterialsEditor) || !GridSelectionScope.IsCurrentRow(MaterialsGrid,editor.Row) ||
            editor.Ids is not [var id] || editor.Originals is not {} cells ||
            !ScopedQueueIntentCurrent(note,offer.Tab.Burst.Connection,offer.Tab.Burst.Nonce,offer.Tab.Burst.Cursor.ProtocolEpoch)) return false;
        MaterialsRow? frame=null;
        AcceptedMoneyImage? combined=null;
        if (editor.Field=="cost_price")
        {
            frame=PreparedMaterialMoneyRow(editor.Row,editor.Ids,note,"cost_price");
            if (editor.InvoiceFactBasis is not {} basis || !ReferenceEquals(basis,_scopedMaterialsInvoiceFact) ||
                !basis.Originals.TryGetValue(id,out var fact) || basis.MarkupPlans is not {} plans || !plans.TryGetValue(id,out var nativePlan) ||
                nativePlan.Field!=SqlPositionNumericField.PurchasePrice || nativePlan.PositionId!=id || nativePlan.ContractId!=_contractId ||
                nativePlan.Identity.ProtocolEpoch!=fact.ProtocolEpoch || nativePlan.FormulaEvidence.Value is not null || editor.Row.Source is not {} source ||
                frame?.PreparedMoneyBatch is not {} money || !ReferenceEquals(source,money.Before.GetValueOrDefault(id)) ||
                !money.After.TryGetValue(id,out var result) || offer.Sales is not {} sales || sales.After.ContainsKey(id) ||
                !offer.Image.AllowsFirstInvoice(offer.Prefix.Command,note,fact,source,result,nativePlan.Value)) return false;
            combined=offer.Image.WithFirstInvoice(offer.Prefix.Command,note,fact,editor.Snapshot,money.Before,money.After,nativePlan.Value,default);
        }
        else if (!cells.AdditionalText.TryGetValue((id,"cost_note"),out var original) ||
            !offer.Image.AllowsMaterialNote(offer.Prefix.Command,note,original,editor.Row.Source,editor.OpenedSale)) return false;
        return EnqueueStandaloneMaterialTail(offer,editor,input,note,(entry,completion)=>
        {
            if (frame?.PreparedMoneyBatch is {} factBatch && offer.Sales is {} sales)
            {
                factBatch.DiscountPrefix=(sales,offer.Image.Document.Totals,() => !completion.IsCompleted && !offer.Prefix.Completion.IsCompleted &&
                    offer.Owner() && offer.Painted is {IsCancellationRequested:false} && ReferenceEquals(offer.Painted,offer.Tab.Display) &&
                    _visibleEstimateMode=="materials" && !_serverConflict && _scopedUnresolved is null);
                entry.PricePreview=BeginMaterialsCellDisplay(editor,frame.FactText,MaterialDisplayCell.Fact,frame);
                if (combined is not null) CaptureAdmittedDiscountFact(offer,entry,editor.Row,factBatch,combined);
            }
            else entry.PricePreview=BeginMaterialsPreparedPreview(editor,input,note);
        });
    }

    private bool EnqueueStandaloneMaterialTail(StandaloneMaterialTail offer,ScopedMaterialsEditor editor,string input,
        SqlWritePreparedCommand note,Action<ScopedCellInput,Task<ContractCellSaveQueue.Receipt>> paint)
    {
        var id=editor.Ids[0];
        var lead=offer.Tab.Burst;
        var tail=new ScopedCellBurst(lead.Document,lead.Cursor,lead.Nonce,lead.Connection,null);
        var recovery=_cellRecovery.Begin([id],editor.Field,input,editor.Row.Name);
        var ticket=_scopedOrder.Reserve();
        Task<ContractCellSaveQueue.Receipt> completion;
        try
        {
            completion=offer is SupplierNotePrefix
                ? offer.Queue.EnqueueMaterialInputAfterSupplier(note,ticket,offer.Prefix.Command,offer.Prefix.Completion,editor.CostTabIdentity)
                : offer.Queue.EnqueueScoped(note,ticket);
        }
        catch(Exception ex)
        {
            ticket.DiscardIfUnused();
            if (!ticket.HasQueueAdmission) throw;
            completion=Task.FromResult(ContractCellSaveQueue.Receipt.Reject(ex.Message,unknownCommit:true) with {ScopedIntent=note.Intent});
        }
        var entry=new ScopedCellInput(id,editor.Field,note,recovery,completion);
        tail.Accepted.Add(entry);
        offer.Tail=tail; _submittedMaterialTail=offer;
        try { paint(entry,completion); }
        catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        // Already confirmed prefix: its history is installed. Otherwise its existing owner
        // hands off on settlement, in FIFO order, including rejection/unknown COMMIT.
        if (!_scopedWritePending) CollectDiscountNoteAfter(offer.Prefix.Command);
        return true;
    }

    private bool CollectDiscountNoteAfter(SqlWritePreparedCommand graph)
    {
        if (_submittedMaterialTail is not {Tail:{} tail} offer || !ReferenceEquals(offer.Prefix.Command,graph)) return false;
        _submittedMaterialTail=null;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        tail.Running=true; _scopedWritePending=true;
        Interlocked.Increment(ref _pendingWrites);
        _=CollectScopedCellReceiptsAsync(tail,offer.Queue);
        return true;
    }

    private bool TrySubmitScopedMaterialsCell(ScopedMaterialsEditor editor, MaterialsRow row,
        DataGridColumn column, string input, Action? onGroupReserved = null)
    {
        if (editor.DiscountNote is {} opened && ReferenceEquals(editor.Row,row) && ReferenceEquals(editor.Column,column) &&
            MaterialNoteAfterDiscount(row,editor.Field,opened) is null)
        {
            // The one-time WPF editor may survive an unknown graph receipt. Retain its actual input,
            // not a re-baselined or automatically retried note. Never strand an editor blocking recovery.
            if (input!=editor.Input)
            {
                const string reason="Правка не отправлена: исходный снимок скидки изменился. Ввод сохранён для восстановления.";
                _cellRecovery.RecordFailure(_cellRecovery.Begin(editor.Ids,editor.Field,input,row.Name),false,reason);
                SetStatus(reason,true);
                ScheduleCellRecoveryReport();
            }
            return true;
        }
        var groupPrice=(row.IsGroup || editor.GroupPriceHandoff) &&
            (editor.Field is ("price" or "purchase_price") || editor.Field=="qty" && editor.GroupPriceHandoff) ? new MaterialsGroupPriceProbe() : null;
        if (!ReferenceEquals(editor.Row, row) || !ReferenceEquals(editor.Column, column) ||
            !ReferenceEquals(editor.Originals, _scopedMaterialsCells) ||
            // A reused row, cursor or native basis cannot confer ownership of a different visit or snapshot.
            editor.Visit != _materialsFeedVisit || !ReferenceEquals(editor.Snapshot, _materialsData) ||
            (editor.Field == "supplier" && !ReferenceEquals(editor.SupplierBasis, _scopedMaterialsSupplier)) ||
            ((editor.Field is "cost_price" or "material_fact_markup" || editor.Field is ("price" or "purchase_price") &&
                row.Source?.NativeProcurementId is > 0) &&
                !ReferenceEquals(editor.InvoiceFactBasis, _scopedMaterialsInvoiceFact)) ||
            editor.Cursor != _scopedMaterialsCursor || editor.Nonce != _scopedReadNonce ||
            editor.Contract != _contractId || ScopedMaterialsField(column.Header?.ToString() ?? "") != editor.Field ||
            !string.Equals(editor.Input, ScopedMaterialsInput(row, editor.Field), StringComparison.Ordinal) ||
            ScopedMaterialsTargets(row, editor.Field, inline: true,groupPrice:groupPrice) is not { } ids || !ids.SequenceEqual(editor.Ids))
            return false;
        var field = editor.Field;
        if(StartupTrace.LiveInputEnabled && field is ("price" or "purchase_price" or "qty"))
            StartupTrace.LiveMark(field=="price"?"ui_input_MaterialsGrid_branch_retail":
                field=="purchase_price"?"ui_input_MaterialsGrid_branch_plan":"ui_input_MaterialsGrid_branch_quantity");
        var nonce = editor.Nonce;
        var originals = editor.Originals;
        // A repeat is pinned to the same own projected input, not the
        // confirmed raw cell which the WPF row intentionally retains.
        if(editor.FinancialRoot is {} root &&
            (MaterialsFinancialRootOperand(row,field,editor.Cursor) is not {} rootCurrent ||
             !ReferenceEquals(root.Previous,rootCurrent.Previous)))return false;
        if(editor.RepeatQuantity is {} previous && (_scopedCellBurst is not {} repeatBurst ||
            !ReferenceEquals(previous,RepeatMaterialQuantity(repeatBurst,row,field))))return false;
        // The visible numeric editor has the same no-op rule as the legacy
        // grid, including a formatted zero or empty plan and retained formula.
        if ((field=="purchase_price" && editor.FinancialRoot is {} planRoot
                ? MaterialsEditorUnchanged(editor,input) && FinancialRootInputUnchanged(planRoot.Financial,row.PositionId,field,input)
                : MaterialsEditorUnchanged(editor,input)) ||
            field == "cost_price" && input.Trim() == editor.Input ||
            field == "supplier" && input.Trim().Length == 0 && editor.Input.Trim().Length == 0)
        {
            if(TracksMaterialsTextEditor(editor))onGroupReserved?.Invoke();
            return true;
        }
        // Ordinary native sale/plan inputs use the same canonical rule as
        // their writer before admission. Do not send a negative draft to an
        // exclusive graph worker; planning/other columns retain their policy.
        if (OrdinaryEstimateMoneyOwner && field is ("price" or "purchase_price") &&
            row is { IsGroup:false, IsSub:false, IsWork:false, Source:{ParentId:null,Work:false,IsAreaSummary:false} })
        {
            if (SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out _) is {} invalid)
            {
                SetStatus(invalid,true);
                return false;
            }
        }
        else
        {
            var validation = MaterialsEditPolicy.Validate(column.Header?.ToString() ?? "", input);
            if (!validation.Handled || !validation.Allowed)
            {
                if (validation.Error is { } error) SetStatus(error, true);
                return false;
            }
        }
        // Same-mode singleton literals share the existing full selector FIFO.
        // Any separately proved idle formula route remains below.
        if(!row.IsGroup && editor.GroupPriceHandoff && TryQueueMaterialsGroupPrice(editor,input,groupPrice,onGroupReserved) is bool singletonGroup)
            return singletonGroup;
        if(editor.LinkedQuantity is {} linked)
            return SubmitLinkedCostQuantity(linked,input,
                ()=>ReferenceEquals(editor.Row,row)&&ReferenceEquals(editor.Column,column)&&
                    ReferenceEquals(linked.Grid.CurrentCell.Item,row)&&ReferenceEquals(linked.Grid.CurrentCell.Column,column)&&linked.Owner());
        if (editor.FinancialRoot is not null)
        {
            if(TryQueueMaterialsFinancialRoot(editor,input,onReserved:onGroupReserved) is bool submitted)
            {
                // The text branch returns success only for an exact native
                // no-op or after its real typed text reservation was installed.
                if(submitted && TracksMaterialsTextEditor(editor))onGroupReserved?.Invoke();
                return submitted;
            }
            StartupTrace.LiveMark("ui_input_MaterialsGrid_branch_native_root_fallback");
        }
        if (editor.CostCurrentQuantity is {} currentQuantity)
        {
            if(!currentQuantity.Matches(CostCurrentMaterialsQuantity(row,field,editor.Cursor)))return false;
            _ = SubmitScopedMaterialsFinancialPriceAsync(editor,input);
            return true;
        }
        if (editor.CompanyQuantityBasis is not null)
        {
            if (!ReferenceEquals(editor.CompanyQuantityBasis, ScopedMaterialsCompanyQuantityBasis(row, field, editor.Cursor)))
                return false;
            _ = SubmitScopedMaterialsCompanyQuantityAsync(editor, input);
            return true;
        }
        if (editor.FinancialSale is not null)
        {
            if (!ReferenceEquals(editor.FinancialSale, ScopedMaterialsFinancialSale(row, field, editor.Cursor))) return false;
            _ = SubmitScopedMaterialsFinancialPriceAsync(editor, input);
            return true;
        }
        if (editor.FinancialPlan is { } plan)
        {
            if (ScopedMaterialsFinancialPlan(row, field, editor.Cursor) is not { } current ||
                !ReferenceEquals(plan.Financial, current.Financial) || !ReferenceEquals(plan.Snapshot, current.Snapshot) ||
                !ReferenceEquals(plan.Original, current.Original) ||
                (plan.Derived is null)!=(current.Derived is null) ||
                plan.Derived is {} held && current.Derived is {} now &&
                    (!ReferenceEquals(held.Identity,now.Identity) || !ReferenceEquals(held.Source,now.Source) ||
                     !held.Children.SequenceEqual(now.Children,ReferenceEqualityComparer.Instance))) return false;
            _ = SubmitScopedMaterialsFinancialPriceAsync(editor, input);
            return true;
        }
        try
        {
            if (row.IsGroup && field is ("price" or "purchase_price") &&
                TryQueueMaterialsGroupPrice(editor,input,groupPrice,onGroupReserved) is bool grouped) return grouped;
            if (_scopedCellBurst?.GroupLane is not null) return false;
            if(editor.RepeatQuantity is {ProjectedNumber:{} projected})
            {
                var command=CreateDirectScopedRootNumber(nonce,projected,Guid.NewGuid(),_scopedSession,input,
                    estimateFormula:true,protectCostQuantity:true);
                return AcceptMaterialsScalar(editor,SqlWriteExecutor.Prepare(command.Intent,command),input,onGroupReserved);
            }
            if (editor.CostTabIdentity is { } identity)
            {
                if(_materialsMode=="same" && field is ("name" or "unit"))
                {
                    if(!ReferenceEquals(identity,MaterialsEstimateLabel(row,field,editor.Cursor)) ||
                        !ReferenceEquals(editor.ParentCursor,_scopedCursor) || !ReferenceEquals(editor.Observed,_materialsFeedObserved) ||
                        !MaterialsEditorRecoveryOwner(editor))return false;
                    if(!ExactUnchangedEstimateGroupLabel(identity,ids,field,input))
                    {
                        StartupTrace.LiveMark(row.IsGroup?"live_ui_materials_same_label_group":"live_ui_materials_same_label_singleton");
                        QueueMaterialsCostTabIdentity(editor,identity,input);
                    }
                    onGroupReserved?.Invoke();
                    return true;
                }
                if (!ReferenceEquals(identity, MaterialsCostTabIdentity(row, field, editor.Cursor))) return false;
                if (field!="qty" && MaterialsBurstScalarReady(row, field))
                {
                    var command = CreateMixedAwareRootText(identity, row.PositionId, field, input, "materials");
                    return AcceptMaterialsScalar(editor, SqlWriteExecutor.Prepare(command.Intent, command), input,onGroupReserved);
                }
                QueueMaterialsCostTabIdentity(editor, identity, input);
                return true;
            }
            var prepared = PrepareConfirmedMixedNumber("materials",row.PositionId,field,input) ??
                PrepareScopedMaterialsEdit(originals, nonce, field, ids, input, row.IsGroup ? [row] : [], markupRow: row,
                unsignedMixedPlan: !row.IsSub && field == "purchase_price" && _scopedCellBurst is { } series && ContainsMaterialComponent(series),
                firstPlanOrigin: field == "purchase_price" &&
                    (MaterialsPlanSeriesOriginReady(row) || WarmOrdinaryMaterialPlanOriginReady(row)) ? _materialsData : null);
            if (editor.DiscountNote is {} prefix) return SubmitDiscountMaterialNote(prefix,editor,input,prepared);
            if(TryStartMaterialsPhysicalGroupScalar(editor,prepared,input) is bool physicalAnchor)return physicalAnchor;
            if (field=="cost_note" && prepared.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true} &&
                prepared.Intent.Changes is [{ Target: { Entity:SqlWriteEntity.Position, Field:"cost_note" } noteTarget }] &&
                noteTarget.Id==row.PositionId && MaterialsBurstScalarReady(row,field))
                return AcceptMaterialsScalar(editor,prepared,input,onGroupReserved);
            if (MaterialsBurstScalarReady(row, field) && IsDirectCostBurstScalarCommand(prepared, row.PositionId, field) &&
                (!row.IsSub || MaterialsComponentIntentReady(row, prepared)))
                return AcceptMaterialsScalar(editor, prepared, input,onGroupReserved);
            if (_scopedCellBurst?.CostTabOwner is not null) return false;
            if (field == "qty" && !row.IsSub && !row.IsGroup && ids is [var position] && position == row.PositionId)
            {
                var source = row.Source;
                bool Current() => !_detached && _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible &&
                    editor.Visit == _materialsFeedVisit && editor.Contract == _contractId && editor.Nonce == _scopedReadNonce &&
                    ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) && ReferenceEquals(editor.Snapshot, _materialsData) &&
                    ReferenceEquals(editor.Originals, _scopedMaterialsCells) && ReferenceEquals(source, row.Source) &&
                    row.PositionId == position && MaterialsGrid is { } grid && GridSelectionScope.IsCurrentRow(grid, row);
                _ = SubmitScalarCostTabQuantityAsync(prepared, ids, "Материалы: " + row.Name, input, row, Current);
                return true;
            }
            var componentQuantity = field == "qty" && row.IsSub;
            var invoiceFact = field == "cost_price" && !row.IsGroup && !row.IsSub &&
                prepared.Adapter is SqlProcurementFieldCommand { IsMaterialInvoiceFact: true };
            var allowsFocusHandoff = componentQuantity || invoiceFact || field is "purchase_price" or "cost_note" or "price";
            if (allowsFocusHandoff || field == "unit" && row.IsSub && prepared.Adapter is SqlMaterialComponentUnitCommand)
            {
                if (MaterialsGrid is not { } grid) return false;
                var kinds = _materialsFeedKinds;
                var order = _materialsOrderVersion;
                var rows = grid.ItemsSource;
                var observed = _materialsFeedObserved;
                // WPF can be committing the old cell on its way to a different cell.
                // Keep that handoff; reject a replacement during synchronous status callbacks.
                var source = row.Source;
                var parent = row.Parent;
                var handoffItem = allowsFocusHandoff ? grid.CurrentCell.Item : row;
                var handoffColumn = allowsFocusHandoff ? grid.CurrentCell.Column : column;
                var load = _materialsLoadVersion;
                var admitted = false;
                bool InlineOwnerCurrent() => admitted = !_detached && _visibleEstimateMode == "materials" &&
                    editor.Visit == _materialsFeedVisit && editor.Nonce == _scopedReadNonce &&
                    editor.Contract == _contractId && ReferenceEquals(editor, _scopedMaterialsEditor) &&
                    ReferenceEquals(editor.Snapshot, _materialsData) && ReferenceEquals(editor.Originals, _scopedMaterialsCells) &&
                    (!invoiceFact && prepared.Adapter is not SqlPurchasePriceKeyCommand { IsDirectExistingMaterialsPrice: true } ||
                        ReferenceEquals(editor.InvoiceFactBasis, _scopedMaterialsInvoiceFact) && ReferenceEquals(source,row.Source) &&
                        GridSelectionScope.IsCurrentRow(grid,row) && row.PositionId == ids[0]) &&
                    ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) && ReferenceEquals(observed, _materialsFeedObserved) &&
                    ReferenceEquals(kinds, _materialsFeedKinds) && order == _materialsOrderVersion &&
                    ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(rows, grid.ItemsSource) &&
                    (!allowsFocusHandoff || load == _materialsLoadVersion && _materialsRevision == _serverRevision &&
                        !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
                        !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending) &&
                    (!componentQuantity || !_materialsFilterDeferred && row.PositionId == ids[0] &&
                        ReferenceEquals(row.Source, source) && ReferenceEquals(row.Parent, parent) && GridSelectionScope.IsCurrentRow(grid, row)) &&
                    (field is not ("cost_note" or "price") || GridSelectionScope.IsCurrentRow(grid, row) &&
                        (row.IsGroup ? row.MemberIds.Order().SequenceEqual(ids) : row.PositionId == ids[0])) &&
                    ReferenceEquals(grid.CurrentCell.Item, handoffItem) && ReferenceEquals(grid.CurrentCell.Column, handoffColumn);
                var acceptedText = field is "cost_note" or "unit";
                var pricePreview = acceptedText ? null : invoiceFact ? BeginMaterialsInvoiceFactPreview(editor, prepared)
                    : componentQuantity ? BeginPreparedCostTabQuantityPreview(row, ids, prepared)
                    : BeginMaterialsPreparedPreview(editor, input, prepared);
                _ = SubmitScopedCellAsync(prepared, ids, "Материалы: " + row.Name, field, input,
                    ownerBeforeAdmission: InlineOwnerCurrent,
                    cellOutcome: acceptedText ? outcome=>pricePreview?.Invoke(outcome) : pricePreview,
                    displayAccepted: acceptedText ? () =>
                    {
                        onGroupReserved?.Invoke();
                        pricePreview=BeginMaterialsPreparedPreview(editor,input,prepared);
                    } : null);
                return admitted;
            }
            if (field == "supplier" && prepared.Adapter is SqlMaterialSupplierCreateCommand)
            {
                // WPF can move CurrentCell before committing the old supplier. Pin the
                // destination during admission and keep the original editor as the writer.
                if (MaterialsGrid is not { } inlineGrid) return false;
                var contextCurrent = CaptureScopedMaterialsSupplierContext();
                var markup = _scopedMaterialsMarkup;
                var parent = _scopedCursor;
                var handoff = inlineGrid.CurrentCell;
                bool SupplierOwnerCurrent() => !_detached && _visibleEstimateMode == "materials" &&
                    contextCurrent() && ReferenceEquals(editor, _scopedMaterialsEditor) &&
                    ReferenceEquals(editor.Cursor, _scopedMaterialsCursor) && ReferenceEquals(parent, _scopedCursor) &&
                    ReferenceEquals(markup, _scopedMaterialsMarkup) &&
                    ReferenceEquals(inlineGrid.CurrentCell.Item, handoff.Item) &&
                    ReferenceEquals(inlineGrid.CurrentCell.Column, handoff.Column) &&
                    GridSelectionScope.IsCurrentRow(inlineGrid, row);
                var accepted = false;
                void Reserved()
                {
                    accepted = true;
                    onGroupReserved?.Invoke();
                }
                if (_doc.CompanyId is (null or > 0) && editor.SupplierBasis is { } firstBasis &&
                    ScopedMaterialsSupplierFirstAssignment(firstBasis, ids) is { } firstAbsence &&
                    SqlSupplierChoice.TryResolveDirectoryName(firstBasis.Directory, input.Trim(), out var known) && known is not null &&
                    TryStartKnownFirstMaterialsSupplier(prepared, row, firstBasis, firstAbsence, known, SupplierOwnerCurrent,
                        inlineEditor: editor, onReserved: Reserved))
                    return accepted;

                _ = SubmitMaterialsMenuEditAsync(prepared, ids, "Материалы: " + row.Name, field, input, SupplierOwnerCurrent,
                    displayAccepted: Reserved);
                return accepted;
            }
            if (field == "cost_price" && row.IsSub || field == "supplier" && prepared.Adapter is SqlProcurementFieldCommand ||
                field == "material_fact_markup" && prepared.Adapter is SqlPurchasePriceKeyCommand)
            {
                // Paint only after the accepted FIFO ticket, never by changing native originals.
                Action<PendingCellOutcome>? settle = null;
                _ = SubmitScopedCellAsync(prepared, ids, "Материалы: " + row.Name, field, input,
                    cellOutcome: outcome => settle?.Invoke(outcome), displayAccepted: () =>
                    {
                        if(field=="supplier")onGroupReserved?.Invoke();
                        settle = field switch
                        {
                            "cost_price" => BeginMaterialsInvoiceFactPreview(editor, prepared),
                            "material_fact_markup" => BeginMaterialMarkupPreview(editor, prepared),
                            _ => BeginMaterialsSupplierPreview(editor, prepared)
                        };
                    });
                return true;
            }
            _ = SubmitScopedCellAsync(prepared, ids, "Материалы: " + row.Name, field, input,
                displayAccepted:TracksMaterialsTextEditor(editor)?onGroupReserved:null);
            return true;
        }
        catch (Exception ex) { SetStatus(ex.Message, true); return false; }
    }

    private SqlWritePreparedCommand PrepareScopedMaterialsEdit(ScopedCells? originals, string nonce,
        string field, long[] ids, string input, IReadOnlyList<MaterialsRow> groups, bool clearSalePrice = false, MaterialsRow? markupRow = null,
        bool unsignedMixedPlan = false, CostMaterialsData? firstPlanOrigin = null)
    {
        var operation = Guid.NewGuid();
        var value = input.Trim();
        if (field == "supplier") return PrepareScopedMaterialSupplier(nonce, ids, value, groups, markupRow);
        if (field == "cost_price") return groups.Count == 0
            ? PrepareScopedMaterialsInvoiceFact(nonce, ids, value)
            : PrepareScopedMaterialsInvoiceFactGroup(nonce, ids, value, groups.Single());
        var groupKeys = groups.Select(group => (group.Name, group.Unit)).ToArray();
        if (field == "material_fact_markup")
        {
            if (ids.Length != 1 || groups.Count != 0)
                throw new SqlWriteDependencyException("Наценка требует одиночную позицию Материалов.");
            var percent = NumberText.Parse(value) ?? throw new ArgumentException("Недопустимая наценка.");
            if (_materialsById[ids[0]] is { Fact: null, NativeProcurementId: null } && originals is not null &&
                originals.Numbers.TryGetValue((ids[0], "price"), out var plannedSale) &&
                originals.Numbers.TryGetValue((ids[0], "purchase_price"), out var plan))
            {
                var plannedMarkup = SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce,
                    plannedSale, plan, operation, _scopedSession, percent);
                return SqlWriteExecutor.Prepare(plannedMarkup.Intent, plannedMarkup);
            }
            if (markupRow is not null && _scopedMaterialsCursor is { } cursor &&
                ScopedMaterialNullFactPlanMarkup(markupRow, cursor) is { } nullFact)
            {
                var plannedMarkup = SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce, nullFact.Sale, nullFact.Plan,
                    operation, _scopedSession, percent, nullFact.Fact);
                return SqlWriteExecutor.Prepare(plannedMarkup.Intent, plannedMarkup);
            }
            if (_scopedMaterialsInvoiceFact is not { } factBasis ||
                !ReferenceEquals(factBasis.Cursor, _scopedMaterialsCursor) ||
                !factBasis.Originals.TryGetValue(ids[0], out var fact) ||
                factBasis.MarkupSales is not { } sales || !sales.TryGetValue(ids[0], out var sale))
                throw new SqlWriteDependencyException("Недоступен исходный факт для наценки Материалов.");
            var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialFactMarkup(nonce,
                sale, fact, operation, _scopedSession, percent);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }
        if (field is ("price" or "purchase_price") && markupRow?.Source?.NativeProcurementId is > 0)
        {
            if (clearSalePrice || groups.Count != 0 || ids.Length != 1 || ids[0] != markupRow.PositionId ||
                _scopedMaterialsCursor is not { } cursor || ScopedExistingMaterialsPrice(markupRow, field, cursor) is not { } direct)
                throw new SqlWriteDependencyException("Изменились исходные данные цены Материалов.");
            var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce, direct.Cell, operation, _scopedSession, value, direct.Fact);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }
        ArgumentNullException.ThrowIfNull(originals);
        if (field is "name" or "unit")
        {
            if (ids.Length != 1 || groups.Count != 0)
                throw new SqlWriteDependencyException("Изменение названия или единицы группы требует отдельного подтверждения состава.");
            if (field == "unit" && markupRow is { IsSub: true } child && child.PositionId == ids[0])
            {
                if (_materialsFeedKinds?.Contains(SqlMaterialComponentUnitCommand.FixtureKind) != true ||
                    !originals.Numbers.TryGetValue((ids[0], "qty"), out var componentUnit))
                    throw new SqlWriteDependencyException("Недоступен исходный снимок единицы комплектующей.");
                var unit = SqlMaterialComponentUnitCommand.Create(nonce, componentUnit, operation, _scopedSession, value);
                return SqlWriteExecutor.Prepare(unit.Intent, unit);
            }
            var original = originals.Numbers[(ids[0], "price")].Identity.WithProjectedIdentityText(field);
            var command = SqlSchema32NoteCommand.Create(nonce, original, operation, _scopedSession, value);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }
        if (field is "cost_note" or "cost_color")
        {
            var rows = ids.Select(id => originals.AdditionalText[(id, field)]).ToArray();
            var command = rows.Length > 1
                ? SqlSchema32NoteCommand.CreateGroup(nonce, rows, operation, _scopedSession,
                    ids.ToDictionary(id => id, _ => value), Guid.NewGuid(),
                    groupKeys.Length == 0 ? null : SqlCostGroupOriginal.FromOwnedMaterialNotes(rows, groupKeys))
                : SqlSchema32NoteCommand.Create(nonce, MixedNoteWriterOriginal("materials",rows[0]), operation, _scopedSession, value);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }
        else
        {
            var rows = ids.Select(id => originals.Numbers[(id, field)]).ToArray();
            var command = rows.Length > 1
                ? PrepareMaterialsNumberGroup(nonce, rows, operation, _scopedSession, value, groupKeys, clearSalePrice)
                : CreateDirectScopedRootNumber(nonce,rows[0],operation,_scopedSession,value,
                    directCostPrice:!clearSalePrice && rows[0].Identity is {ParentId:null,ComponentNumeric:false} &&
                        rows[0].Field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice),
                    estimateFormula:ProtectedOrdinaryCostQuantity(rows[0],"materials"),protectCostQuantity:true,clearPrice:clearSalePrice);
            if (unsignedMixedPlan) command = command.WithUnsignedComponentPlan();
            else if (firstPlanOrigin is not null) command = SqlServerCostSummary.ProtectMaterialPlanOrigin(command,firstPlanOrigin);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }
    }

    private static SqlPurchasePriceKeyCommand PrepareMaterialsNumberGroup(string nonce, SqlScopedNumericCell[] rows,
        Guid operation, Guid session, string value, (string Name, string Unit)[] groupKeys, bool clearPrice) =>
        SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, rows, operation, session,
            rows.ToDictionary(row => row.PositionId, _ => value), Guid.NewGuid(),
            groupKeys.Length == 0 ? null : SqlCostGroupOriginal.FromOwnedMaterials(rows, groupKeys),
            requireInEstimate: true, clearMaterialsPrice: clearPrice);

    private static bool ExistingMaterialsPlanClear(string field, long[] ids, MaterialsRow[] rows) =>
        field == "purchase_price" && ids.Length == 1 && rows.Length == 1 &&
        rows[0].Source?.NativeProcurementId is > 0;

    // Explicit rows and complete same-groups can share one atomic selection.
    // Each group is checked before the union is formed; hidden members remain included.
    private MaterialsRow[]? ScopedMaterialsSelection(string field, long[] ids, DataGridColumn? column = null,
        bool supplierGroupCreation = false)
    {
        var idLimit = field switch
        {
            "supplier" => SqlProcurementFieldCommand.MaxOwnedPositions,
            "price" or "purchase_price" => SqlFeedSnapshot.MaxLargeRows,
            _ => SqlNoteWriteBatchAdapter.MaxPositions
        };
        if (ids.Length is < 1 || ids.Length > idLimit || HasGridEdit(MaterialsGrid))
            return null;
        var rows = (column is null ? GridSelectionScope.Rows(MaterialsGrid) :
            GridSelectionScope.Rows(MaterialsGrid, column)).OfType<MaterialsRow>().ToArray();
        // A rectangle in the ungrouped KP view can cross a decorative system
        // heading. Only explicitly proved physical rows can become targets;
        // the dialog separately fences the entire raw selection. Delete/clear
        // and grouped or linked selections keep their own scopes.
        var hasSupplierHeading = field == "supplier" && supplierGroupCreation && _materialsMode == "kp" &&
            rows.Any(row => row.IsSystemHeader);
        var physicalRows = hasSupplierHeading ? rows.Where(row => !row.IsSystemHeader).ToArray() : rows;
        var companyBatch = field == "supplier" && supplierGroupCreation && _scopedMaterialsSupplier is { } companyBasis &&
            ScopedMaterialsCompanyFirstBatch(companyBasis, physicalRows, ids);
        if (companyBatch) rows = physicalRows;
        else if (hasSupplierHeading && _scopedMaterialsSupplier is { } componentBasis &&
            ScopedMaterialsOrdinaryComponentBatch(componentBasis, ids, physicalRows)) rows = physicalRows;
        else if (hasSupplierHeading && _scopedMaterialsSupplier is { Locked: false } headerBasis &&
            _doc is { Kind: "kp", Locked: false, IsStage: false, StageRest: false, BaseContractId: null } &&
            ids.Length > 1 && physicalRows.Length == ids.Length &&
            physicalRows.All(row => !row.IsGroup && !row.IsSub) &&
            (headerBasis.CanCreateSupplierRow && _doc.CompanyId is null &&
                ids.All(id => headerBasis.Absent.TryGetValue(id, out var missing) &&
                    missing is { ParentId: null, OrdinaryRootForm: not null }) ||
             ids.All(id => headerBasis.Originals.TryGetValue(id, out var existing) &&
                 existing is { NativeParentId: null, LegalOwner: null, LegalBase: null, DocumentLocked: false,
                     LegalOutOfKp: not true, Identity.StageSourceId: null, Identity.Form.Value: "" or "kp" } &&
                 existing.MaterialCompanyId == _doc.CompanyId) ||
             // Mixed ordinary roots still pass the full existing mixed proof
             // in ScopedMaterialsSupplierActionSelection after exact targets.
             _doc.CompanyId is null && headerBasis.CanCreateSupplierRow &&
                ids.Any(headerBasis.Originals.ContainsKey) && ids.Any(headerBasis.Absent.ContainsKey) &&
                ids.All(id => headerBasis.Originals.ContainsKey(id) || headerBasis.Absent.ContainsKey(id))))
            rows = physicalRows;
        if (field == "cost_color" && MaterialsColorRectangle(rows))
            rows = rows.Where(row => !row.IsSystemHeader).ToArray();
        // A merged row keeps its whole-group proof. An explicit multi-clear never expands groups or headers.
        if (rows.Length == 0 || field == "cost_price" && rows.Length != 1 &&
            (rows.Length != ids.Length || rows.Any(r => r.IsGroup || r.IsSystemHeader || r.IsWork || r.IsSub != rows[0].IsSub) ||
             _scopedMaterialsInvoiceFact is not { } facts || ids.Any(id => !facts.Originals.TryGetValue(id, out var fact) ||
                 fact.DocumentLocked || fact.LegalOutOfKp == true)))
            return null;
        if (field == "purchase_price" && CaptureMaterialsPlanClear(ids, rows) is not null) return rows;
        var largePrices = field is ("price" or "purchase_price") && ids.Length > SqlPurchasePriceWriteCommand.MaxPositions;
        if (largePrices && (rows.Length != ids.Length || rows.Any(row =>
                row.IsSub || row.IsGroup || row.IsSystemHeader || row.IsWork ||
                field == "purchase_price" && row.Source is not { NativeProcurementId: null, Fact: null }))) return null;
        // Rechecking membership for every selected row by scanning Items is quadratic.
        var visible = (largePrices || field=="supplier" && rows.Length>SqlPurchasePriceWriteCommand.MaxPositions)
            ? new HashSet<MaterialsRow>(MaterialsGrid.Items.OfType<MaterialsRow>(),
            ReferenceEqualityComparer.Instance) : null;
        var firstGroups = supplierGroupCreation && MultipleMaterialsSupplierGroups(rows, ids);
        var groupMembership = field == "supplier" ? ScopedMaterialsSupplierGroupMembership(rows) : null;
        var targets = new HashSet<long>();
        foreach (var row in rows)
        {
            if (ScopedMaterialsTargets(row, field, visibleRows: visible,
                    clearExistingPlan: ExistingMaterialsPlanClear(field, ids, rows),
                    supplierGroupCreation: firstGroups || supplierGroupCreation && rows.Length == 1,
                    supplierGroupMembership: groupMembership, companySupplierBatch: companyBatch) is not { } exact) return null;
            foreach (var id in exact) targets.Add(id);
        }
        return targets.SetEquals(ids) ? rows : null;
    }

    private async Task SubmitScopedMaterialsSelectionAsync(string field, long[] ids, string input,
        MaterialsRow[] selection, string caption, bool clearSalePrice = false, Func<bool>? ownerBeforeAdmission = null)
    {
        try
        {
            if (_scopedReadNonce is not { } nonce)
                throw new SqlWriteDependencyException("Недоступны точные исходные значения материалов.");
            if (field == "supplier" && input.Trim().Length == 0 &&
                _scopedMaterialsSupplier is { } supplierBasis &&
                ReferenceEquals(supplierBasis.Cursor, _scopedMaterialsCursor) &&
                ids.All(id => ScopedMaterialsSupplierAlreadyAbsent(supplierBasis, id)))
            {
                await SubmitScopedMaterialSupplierAbsentClearAsync(supplierBasis, ids);
                return;
            }
            if (field == "purchase_price" && input.Length == 0 && ownerBeforeAdmission is not null &&
                CaptureMaterialsPlanClear(ids, selection) is { } plan)
            {
                var parent = _scopedCursor;
                var session = _scopedSession;
                bool Current() => ReferenceEquals(parent, _scopedCursor) &&
                    ReferenceEquals(plan.Financial, _scopedMaterialsFinancial) &&
                    ReferenceEquals(plan.Markup, _scopedMaterialsMarkup) && ownerBeforeAdmission();
                await RunScopedPalettePreparationAsync(() =>
                {
                    var command = SqlFinancialGraphCommand.CreateSummaryPlanClear(plan.Financial.Original,
                        plan.Targets, Guid.NewGuid(), session);
                    return SqlWriteExecutor.Prepare(command.Intent, command);
                }, Current, cmd => SubmitMaterialsMenuEditAsync(cmd, ids, caption, field, input, Current), progress: null);
                return;
            }
            if ((clearSalePrice || field == "purchase_price" && input.Length == 0) &&
                ids.Length > SqlPurchasePriceWriteCommand.MaxPositions)
            {
                if (field != (clearSalePrice ? "price" : "purchase_price") || input != (clearSalePrice ? "0" : "") ||
                    ownerBeforeAdmission is null ||
                    _scopedMaterialsCells is not { } cells)
                    throw new SqlWriteDependencyException("Изменились исходные цены выделенных материалов.");
                var numbers = ids.Select(id => cells.Numbers[(id, field)]).ToArray();
                var session = _scopedSession;
                var parent = _scopedCursor;
                bool Current() => ReferenceEquals(parent, _scopedCursor) && ownerBeforeAdmission();
                await RunScopedPalettePreparationAsync(() =>
                {
                    var command = PrepareMaterialsNumberGroup(nonce, numbers, Guid.NewGuid(), session, input, [], true);
                    return SqlWriteExecutor.Prepare(command.Intent, command);
                }, Current, cmd => SubmitMaterialsMenuEditAsync(cmd, ids, caption, field, input, Current),
                    progress: null);
                return;
            }
            var existingPlanRow = input.Length == 0 && ExistingMaterialsPlanClear(field, ids, selection)
                ? selection[0] : null;
            var prepared = PrepareScopedMaterialsEdit(_scopedMaterialsCells, nonce, field, ids, input,
                selection.Where(row => row.IsGroup).ToArray(), clearSalePrice, markupRow: existingPlanRow);
            await SubmitMaterialsMenuEditAsync(prepared, ids, caption, field, input, ownerBeforeAdmission);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private static ScopedCells? ReadScopedMaterialsCells(
        Microsoft.Data.SqlClient.SqlConnection conn, Microsoft.Data.SqlClient.SqlTransaction tx,
        string nonce, int contract, SqlMaterialsSnapshotRead.Result common, SqlWriteFeedCursor cursor, CancellationToken token,
        bool materialNoteFallback, out SqlServerCostSummary.MaterialPlanLeaf? planLeaf,
        Action? materialRootBudgetExceeded=null,SqlPlainPositionRead.CompanyRootExclusion? companyRootExclusion=null)
    {
        var data=common.Data;
        // Keep all non-leaf IDs until the native originals have been read. The existing
        // cost-text candidates remain exactly the eligible root parents.
        var parents = data.Positions.Where(p => p.ParentId is not null).Select(p => p.ParentId!.Value).ToHashSet();
        var roots = new Dictionary<long, CostMaterialsPosition>();
        foreach (var p in data.Positions)
            if (p.ParentId is null && !p.Work && !p.IsAreaSummary && parents.Contains(p.Id)) roots[p.Id] = p;
        var materialParentIds = roots.Keys;
        var rootReview = new SqlPlainPositionRead.MaterialRootReview(tx, contract, cursor);
        var cells = ReadScopedCellsForIds(conn, tx, nonce, contract,
            data.Positions.Where(p => p.ParentId is null && !p.Work && !p.IsAreaSummary)
                .Select(p => rootReview.Observe(p, roots.ContainsKey(p.Id))),
            data.Locked ? SqlPositionFeedFields.PurchasePrice : SqlPositionFeedProjection.MaterialsDraftFields,
            token, includeCostNote: true, expectedEpoch: cursor.ProtocolEpoch,
            costTextIds: data.Positions.Where(p => p.ParentId is not null && !p.Work && !p.IsAreaSummary)
                .Select(p => p.Id).Concat(materialParentIds),
            componentNumericIds: data.Positions.Where(p => p.ParentId is not null && !p.Work && !p.IsAreaSummary)
                .Select(p => p.Id),
            materialNoteIds: materialNoteFallback ? data.Positions.Select(p => p.Id) : null, materialRootReview: rootReview,
            materialOpening:common.NativeRoots,materialRootBudgetExceeded:materialRootBudgetExceeded,
            companyRootExclusion:companyRootExclusion);
        planLeaf = !cursor.IsPartial && !data.Locked && cells is not null && roots.Count > 0
            ? SqlServerCostSummary.FindMaterialPlanLeaf(data, roots, parents, cells.Numbers, contract, cursor.ProtocolEpoch, token) : null;
        return cells;
    }

    private bool MaterialsWriteContextCurrent => ActiveEstimateWriter() &&
        _visibleEstimateMode == "materials" && !_cellSaveQueue.Blocked &&
        !_saveAwaitingReadback && _saveError is null;

    private bool MaterialsRevisionReady => !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
        !_materialsViewProjection.IsPending &&
        MaterialsWriteContextCurrent && !string.IsNullOrWhiteSpace(_materialsRevision) &&
        _materialsRevision == _serverRevision && !_serverConflict;

    private bool MaterialsSnapshotReady => MaterialsRevisionReady && _costTabSavingMode is null &&
        CostTabCanQueue("materials");

    private bool CanContinueMaterialsWrite(string revision) =>
        MaterialsEditPolicy.CanContinueWrite(revision, _materialsRevision, _serverRevision,
            !MaterialsWriteContextCurrent || _materialsLoading || _materialsSearchDirty || _serverConflict ||
            _materialsViewProjection.IsPending,
            System.Threading.Volatile.Read(ref _pendingWrites));

    private void RecordMaterialsWriteReceipt(string expected, string receipt)
    {
        if (MaterialsEditPolicy.CanAcceptReceipt(expected, _serverRevision, receipt, _serverConflict,
                System.Threading.Volatile.Read(ref _pendingWrites)))
            _serverRevision = receipt;
        else
        {
            _materialsRevision = "";
            _publishedEstimateRevision = "";
            RequestRefresh();
        }
    }

    private static readonly IReadOnlyList<(string Name, string Hex)> MatRowColors = RowColorPalette.Colors;

    private static string MatMoney(decimal v) => Money.Format(v);

    // ------------------------------------------------------------------ load
    private void CancelMaterialsRead(bool retainCompletedForSummary=false)
    {
        _materialsCleanPrewarm=retainCompletedForSummary?CaptureCompletedCleanMaterialsPrewarm():null;
        if(_materialsCleanPrewarm is not null)StartupTrace.Mark("materials_clean_prewarm_retained");
        _materialsAcceptedPrewarm=null;
        _materialsExcelCancellation?.Cancel();
        _materialsSearchDebounce?.Stop();
        CancelMaterialsSearchProjection();
        CancelMaterialsViewProjection();
        // A materials mutation owns its forced readback until it completes.
        if (_materialsBusy || !_materialsLoading) return;
        HideMaterialsOpeningViewport(_materialsLoadVersion);
        ++_materialsLoadVersion;
        _materialsLoading = false;
        _materialsLoadRequest.Cancel();
    }

    // `prewarm` prepares the same owned Snapshot while the estimate tab is still shown
    // (EstimateView.Materials.Prewarm.cs). The explicit open then only revalidates the journal.
    private async Task LoadMaterialsAsync(bool force = false, MaterialsSupplierPublication? supplierRetry = null,
        bool prewarm = false, SqlFinancialGraphOriginal.UnchangedSummarySource? stagedDerivedParent = null)
    {
        if (_estimate is null || MaterialsPanel is null || (_detached && !_materialsBusy)) return;
        if (_materialsLoading) { ShowPrewarmedMaterialsOpening(); return; }
        if (_costTabSavingMode == "materials") return;
        if (MaterialsView is null && _visibleEstimateMode != "materials" && !prewarm) return;
        // A prepared tab is left to the explicit open (its journal poll); prepare only a stale one.
        if (prewarm && MaterialsPreparedCurrent) return;
        if (!force && (HasGridEdit(MaterialsGrid) || _materialsBusy)) return;
        if (!force && supplierRetry is null && _materialsData is not null &&
            _materialsRevision == _serverRevision && _materialsPendingOrder is not { IsDisplayed: true } &&
            _materialsSalePreviews.Count == 0 && CanPollScopedMaterials(foreground: true))
        {
            var probeVisit = _materialsFeedVisit;
            var probeDocument = _estimate;
            var probeOwner = _scopedCursor;
            await RunForegroundScopedCostProbeAsync(MaterialsPanel,
                () => probeVisit == _materialsFeedVisit && ReferenceEquals(probeOwner, _scopedCursor) &&
                    ReferenceEquals(probeDocument, _estimate) && _materialsSalePreviews.Count == 0 &&
                    _materialsPendingOrder is not { IsDisplayed: true } && CanPollScopedMaterials(foreground: true),
                () => PollScopedMaterialsAsync(foreground: true));
            TryResumeDeferredMaterialsView();
            return;
        }
        var cleanPrewarm=!force && supplierRetry is null && !prewarm ? TakeCompletedCleanMaterialsPrewarm() : null;
        _materialsCleanPrewarm=null;
        var paletteLoan=cleanPrewarm is null && !force && supplierRetry is null ? CaptureMaterialsPaletteLoan() : null;
        var expected = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var readNonce = _scopedReadNonce;
        var derivedParent=CaptureDerivedMaterialsParent(_estimate,_scopedCursor,readNonce) ?? stagedDerivedParent;
        var retryOwner = supplierRetry is null ? null : _scopedCursor;
        var retryVisit = _materialsFeedVisit;
        // A prewarm may finish after the user opened the tab; it may not start in any other mode.
        bool OwnerMode() => _visibleEstimateMode == "materials" || prewarm && _visibleEstimateMode == "estimate";
        if (readNonce is not null && (!OwnerMode() || _scopedCursor is not { IsPartial: false })) return;
        if (prewarm && readNonce is null) return;
        // A foreground request supersedes a pending idle Materials observation.
        if (readNonce is not null && ReferenceEquals(_scopedEstimatePollOwner, MaterialsPanel))
            _scopedEstimatePollCancellation?.Cancel();
        var publishedBaseline = readNonce is null ? CapturePublishedCostBaseline(expected, force) : null;
        var ownRevision = _materialsData is not null && _materialsCellBaseline is not null &&
            _materialsCellBaselineRevision == _materialsRevision ? _materialsRevision : "";
        CancelMaterialsSearchProjection();
        CancelMaterialsViewProjection();
        _materialsLoadingAsPrewarm = prewarm;
        _materialsLoading = true;
        _materialsRevision = "";
        _scopedMaterialsCells = null;
        _materialsPlanLeaf = null;
        _scopedMaterialsSupplier = null;
        _scopedMaterialsInvoiceFact = null;
        _scopedMaterialsArticles = null;
        _scopedMaterialsCursor = null;
        var version = ++_materialsLoadVersion;
        _materialsAcceptedPrewarm=null;
        RetireChangedAcceptedColdTarget("materials", changedOnly: false);
        using var request = _materialsLoadRequest.Begin();
        var token = request.Token;
        try
        {
            if (readNonce is not null) UpdateUndoButtons();
            EnsureMaterialsView();
            var options = CaptureMaterialsProjectionOptions();
            // Only a cold view has no live rows to reuse or disclosure to preserve.
            MaterialsFilterOptions? initialFilter = _materialsBuilt.Count == 0 && MaterialsGrid?.ItemsSource is null
                ? CaptureMaterialsFilter() : null;
            if (readNonce is { } nonce)
            {
                var owner = _scopedCursor;
                var materialsBasis = _materialsFeedBasis;
                var observed = _materialsFeedObserved;
                var supplierPublication = _materialsSupplierPublication;
                var displayed = _estimate;
                var kind = _doc.Kind;
                var visit = _materialsFeedVisit;
                var session = _scopedSession;
                if (_scopedReadNonce != nonce || owner is not { IsPartial: false } || displayed is null) return;
                var stageGroupHint = (IsPhysicalStage: _doc.IsStage, MoneyFromStages: displayed.MoneyFromStages);
                var ordinaryHint=SqlOrdinarySaleOpening.MayProbe(_doc,contract,stageGroupHint.MoneyFromStages);
                var companyFirstHint=_doc is { Kind: "kp", CompanyId: > 0, Locked: false, IsStage: false, StageRest: false, BaseContractId: null };
                // Only a clean first visit (including its passive prewarm) may
                // borrow the estimate's negative proof. The displayed mode is
                // just a cheap hint; the SQL worker checks the native mode and floor.
                var openingSource = ordinaryHint && displayed.SmrMode is ("pos" or "percent" or "systems") &&
                    !force && supplierRetry is null && supplierPublication is null && materialsBasis is null && observed is null
                    ? CaptureWarmSummarySource(displayed, owner) : null;
                var pricePreviewReadback = CaptureMaterialsSalePreviewReadback();
                var identityReadback = CaptureCostTabIdentityReadback(materials: true);
                bool ScopedLoadInvalid() => !CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) ||
                    _detached || !OwnerMode() || expected != _serverRevision ||
                    _scopedReadNonce != nonce || session != _scopedSession ||
                    paletteLoan is not null && !ReferenceEquals(paletteLoan.Cells,_scopedCells) ||
                    !MaterialsLoadVisitMatches(visit, _materialsFeedVisit, prewarm,
                        _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible) ||
                    !ReferenceEquals(displayed, _estimate) || !ReferenceEquals(owner, _scopedCursor) ||
                    !ReferenceEquals(materialsBasis, _materialsFeedBasis) ||
                    !ReferenceEquals(observed, _materialsFeedObserved) ||
                    !ReferenceEquals(supplierPublication, _materialsSupplierPublication) ||
                    (supplierPublication is not null && _scopedConfirmedReadback?.Receipt.OperationId == supplierPublication.Receipt.OperationId) ||
                    Volatile.Read(ref _pendingWrites) != 0 || HasGridEdit(MaterialsGrid);
                var canOpenGrid = supplierPublication is null && CanOfferMaterialsPrefix(options, initialFilter) && _materialsData is null;
                var source = canOpenGrid ? new TaskCompletionSource<CostMaterialsData>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
                using var earlyCancel = canOpenGrid ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
                void OfferSource(CostMaterialsData data) => source!.TrySetResult(data);
                SqlFeedSnapshot.OwnedProjectionCheckpoint? capturedCheckpoint=null;
                var read = SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
                {
                    var checkpoint = CaptureMaterialsRecoveryCheckpoint(conn, tx, ct, owner, materialsBasis, observed);
                    capturedCheckpoint=checkpoint;
                    if(cleanPrewarm is not null && ReuseCompletedCleanMaterialsPrewarm(cleanPrewarm,conn,tx,checkpoint,ct) is {} reused)
                    {
                        if(source is not null)OfferSource(reused.Data);
                        StartupTrace.Mark("materials_clean_prewarm_native_reused");
                        if(reused.CellsRootBudgetExceeded)StartupTrace.Mark("materials_clean_prewarm_budget_reused");
                        return reused;
                    }
                    var omitSale = openingSource is not null && ReferenceEquals(openingSource.Cursor, owner) &&
                        SqlServerCostSummary.CanOmitOrdinarySaleOpening(openingSource, nonce, contract, checkpoint);
                    if (omitSale) StartupTrace.Mark("materials_ordinary_sale_opening_known_non_sum_skipped");
                    return ReadScopedMaterialsSnapshot(conn, tx, nonce, contract, kind, checkpoint, ct, stageGroupHint,
                        source is not null && !checkpoint.HistoryLost && checkpoint.Cursor.IsCompletedContinuationOf(owner) ? OfferSource : null, ordinaryHint && !omitSale, companyFirstHint, paletteLoan,derivedParent);
                }, token);
                if(prewarm && materialsBasis is null && observed is null && _materialsData is null &&
                    _materialsBuilt.Count==0 && MaterialsGrid?.ItemsSource is null && _scopedFeedKinds is {} openingKinds)
                    _materialsAcceptedPrewarm=new(version,visit,displayed,owner,contract,connection,nonce,expected,_scopedSession,
                        openingKinds,read,()=>capturedCheckpoint)
                    {CompanyOwner=CleanCompanyMaterialsPrewarmOwner(displayed,owner,nonce)};
                if (source is not null) await Task.WhenAny(source.Task, read);
                var table = source?.Task.IsCompletedSuccessfully == true ? source.Task.Result : null;
                bool SameTable(ScopedMaterialsSnapshot snapshot) => ReferenceEquals(snapshot.Data, table) &&
                    !snapshot.HistoryLost && snapshot.Cursor.IsCompletedContinuationOf(owner);
                bool EarlyOwner() => !read.IsCanceled && !read.IsFaulted && !ScopedLoadInvalid() &&
                    (!read.IsCompletedSuccessfully || SameTable(read.Result));
                var early = table is not null && EarlyOwner()
                    ? PrepareCheckedMaterialsGridAsync(table, options, initialFilter, version, EarlyOwner,
                        earlyCancel!.Token, prewarm: prewarm, nativeRead: read) : null;
                ScopedMaterialsSnapshot scoped;
                try { scoped = await read; }
                catch
                {
                    earlyCancel?.Cancel();
                    HideMaterialsOpeningViewport(version);
                    if (early is not null)
                        try { await early; } catch { /* preserve the original SQL failure */ }
                    throw;
                }
                if (early is not null && !SameTable(scoped))
                {
                    // A reader fallback can replace the display. Never reuse rows or evidence across images.
                    earlyCancel!.Cancel();
                    HideMaterialsOpeningViewport(version);
                    try { await early; } catch { /* only the replacement table can now be published */ }
                    early = null;
                }
                // The pending accepted display owns this ONE completed native packet.
                // Don't start the obsolete hidden formatter when its exact current
                // owner/checkpoint was already proved for the accepted reader.
                if(prewarm && _materialsAcceptedPrewarm is {Version:var loanVersion,Read:var loanRead,AcceptedFormatterOwner:{} waiting} &&
                    loanVersion==version && ReferenceEquals(loanRead,read) && read.IsCompletedSuccessfully && waiting(scoped))
                {
                    earlyCancel?.Cancel(); // only any already started row formatter
                    if(early is not null)try { await early; } catch(OperationCanceledException) { }
                    StartupTrace.Mark("accepted_materials_prewarm_formatter_superseded");
                    return; // finally retains the exact completed native task for its current borrower
                }
                var (prepared, supplierMatches) = early is not null ? (await early, false) : supplierPublication is null
                    ? (await PrepareCheckedMaterialsGridAsync(scoped.Data, options, initialFilter, version,
                        () => !scoped.HistoryLost && !scoped.Cursor.IsPartial &&
                            scoped.Cursor.IsCompletedContinuationOf(owner) && !ScopedLoadInvalid(), token, prewarm: prewarm), false) : await Task.Run(() =>
                    (PrepareMaterialsProjection(scoped.Data, options, token, initialFilter),
                        supplierPublication is not null && scoped.Suppliers is { } suppliers &&
                        supplierPublication.Command.MatchesMaterialSupplierPublication(scoped.Data, suppliers.Originals, suppliers.Absent,
                            scoped.Cursor.ProtocolEpoch, supplierPublication.Receipt, token)), token);
                // A prewarm binds rows only while the estimate is idle; its SQL read is complete.
                if (prewarm && _visibleEstimateMode == "estimate")
                {
                    try { await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); }
                    catch (OperationCanceledException) { return; }
                }
                if (ScopedLoadInvalid()) return;
                if (initialFilter is not null && _materialsData is null)
                {
                    if (await LatestMaterialsOpeningAsync(prepared, () => !ScopedLoadInvalid(), token) is not { } latest) return;
                    prepared = latest;
                }
                if (ScopedLoadInvalid()) return;
                if (_checkedMaterialsOpening?.Version != version) HideMaterialsOpeningViewport(version);
                PublishScopedMaterialsSnapshot(scoped, prepared, expected, supplierPublication, supplierMatches,
                    pricePreviewReadback, prewarm, identityReadback);
                if (prewarm && _visibleEstimateMode == "estimate") LayoutPreparedMaterials();
                return;
            }
            if (_scopedReadNonce is not null) return;
            var legacyDocument = _estimate;
            var legacyVisit = _materialsFeedVisit;
            var snapshot = await Task.Run(async () =>
            {
                using var conn = await SqlServerDatabase.OpenAsync(connection, token).ConfigureAwait(false);
                var revision = await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(revision)) throw new InvalidOperationException("SQL Server не подтвердил ревизию.");
                if (revision != expected || CostTabRevisionPolicy.CanReuse(expected, ownRevision, revision, force))
                    return (data: (CostMaterialsData?)null, revision, baseline: (CellWriteBaseline?)null);
                using var timing = StartupTrace.Measure("embedded_materials_sql_and_projection");
                var data = SqlServerCostSummary.TryMaterialsFromPublishedBaseline(publishedBaseline,
                    contract, expected, revision, token) ?? SqlServerCostSummary.MaterialsData(conn, contract, token);
                var baseline = publishedBaseline ?? SqlServerDatabase.ReadCellWriteBaseline(conn, null, contract, token)
                    ?? throw new InvalidOperationException("Не прочитан исходный снимок материалов.");
                if (string.IsNullOrWhiteSpace(revision) ||
                    revision != await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false))
                    throw new InvalidOperationException("Данные изменились во время чтения материалов. Повторите обновление.");
                token.ThrowIfCancellationRequested();
                return (data: (CostMaterialsData?)data, revision, baseline: (CellWriteBaseline?)baseline);
            }, token);
            if (!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) ||
                (_detached && !_materialsBusy) || !ConfirmCostTabRevision(expected, snapshot.revision)) return;
            if (snapshot.data is null)
            {
                _materialsRevision = snapshot.revision;
                if (_materialsSearchDirty) MaterialsApplyViewFilter();
                StartupTrace.Mark("embedded_materials_revision_hit");
                return;
            }
            bool LegacyOwner() => CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) &&
                !token.IsCancellationRequested && _scopedReadNonce is null && expected == _serverRevision &&
                ReferenceEquals(legacyDocument, _estimate) && legacyVisit == _materialsFeedVisit;
            var checkedProjection = await PrepareCheckedMaterialsGridAsync(snapshot.data, options, initialFilter, version,
                () => LegacyOwner() && Volatile.Read(ref _pendingWrites) == 0 && !HasGridEdit(MaterialsGrid), token);
            if (!LegacyOwner() || (_detached && !_materialsBusy)) return;
            if (initialFilter is not null && _materialsData is null)
            {
                if (await LatestMaterialsOpeningAsync(checkedProjection,
                    () => LegacyOwner() && Volatile.Read(ref _pendingWrites) == 0 && !HasGridEdit(MaterialsGrid), token) is not { } latest) return;
                checkedProjection = latest;
            }
            if (!LegacyOwner() || (_detached && !_materialsBusy)) return;
            using var bind = StartupTrace.Measure("embedded_materials_bind");
            _materialsData = snapshot.data;
            _materialsPreparedProjection = checkedProjection;
            _materialsCellBaseline = snapshot.baseline;
            _materialsCellBaselineRevision = snapshot.revision;
            MaterialsPrepareCache();
            MaterialsRebuild(preserveRows: true);
            _materialsRevision = snapshot.revision;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Navigation superseded this read, not a save failure.
        }
        catch (Exception ex)
        {
            if (CostReadCurrent(request, version, _materialsLoadVersion, contract, connection))
                SetStatus("Материалы: ошибка загрузки — " + ex.Message, true);
        }
        finally
        {
            if (_checkedMaterialsOpening is { } visit && (visit.Complete || visit.ViewChanged) && visit.Version == version)
                visit.Retain = request.IsCurrent && ReferenceEquals(_materialsData, visit.Data) &&
                    _materialsRevision.Length != 0 && _materialsRevision == _serverRevision;
            HideMaterialsOpeningViewport(version);
            if(_materialsAcceptedPrewarm is {Version:var prewarmVersion} heldPrewarm && prewarmVersion==version &&
                (!heldPrewarm.Read.IsCompletedSuccessfully || _materialsData is not null || _materialsLoadVersion!=version))
                _materialsAcceptedPrewarm=null;
            if (request.IsCurrent)
            {
                var retrySettled = supplierRetry is not null &&
                    ReferenceEquals(supplierRetry, _materialsSupplierPublication) &&
                    CostReadCurrent(request, version, _materialsLoadVersion, contract, connection) &&
                    !_detached && _visibleEstimateMode == "materials" && retryVisit == _materialsFeedVisit &&
                    _scopedReadNonce == readNonce && expected == _serverRevision &&
                    ReferenceEquals(retryOwner, _scopedCursor) && _scopedConfirmedReadback is null &&
                    Volatile.Read(ref _pendingWrites) == 0 && !HasGridEdit(MaterialsGrid);
                request.Dispose(); // release ownership before updating UI state
                _materialsLoading = false;
                if (retrySettled)
                {
                    _materialsSupplierPublication = null;
                    ClearScopedEstimateHistory();
                    UpdateUndoButtons();
                    SetStatus("Поставщик записан, но данные групп не опубликованы. Обновите «Материалы»; отмена недоступна.", true);
                }
                else if (readNonce is not null) UpdateUndoButtons();
            }
        }
    }

    private void MaterialsPrepareCache()
    {
        var data = _materialsData!;
        if (_materialsPreparedProjection is { } prepared && ReferenceEquals(prepared.Data, data))
        {
            _materialsTop = prepared.Top;
            _materialsById = prepared.ById;
            _materialsTopIndices = prepared.TopIndices;
            _materialsCachedPositions = data.Positions;
            return;
        }
        _materialsPreparedProjection = null;
        if (ReferenceEquals(_materialsCachedPositions, data.Positions)) return;
        if (_materialsCachedPositions is { } previous &&
            MaterialsProjection.TryRefreshLookup(previous, data.Positions, _materialsTop, _materialsById,
                topIndices: _materialsTopIndices))
        {
            _materialsCachedPositions = data.Positions;
            return;
        }
        // Replace all three paired lookups on a structural or ambiguous change.
        (_materialsTop, _materialsById, _materialsTopIndices) = MaterialsProjection.BuildLookup(data.Positions);
        _materialsCachedPositions = data.Positions;
    }

    // ------------------------------------------------------------------ build
    private void MaterialsRebuild(bool preserveRows = false,bool preferAddressedGroupPatch=false)
    {
        var data = _materialsData;
        if (data is null || MaterialsGrid is null) return;
        _materialsProjection.PublishNow(() => MaterialsRebuildCurrent(data, preserveRows,preferAddressedGroupPatch));
    }

    private void MaterialsRebuildCurrent(CostMaterialsData data, bool preserveRows,bool preferAddressedGroupPatch)
    {
        using var timing = StartupTrace.Measure("embedded_materials_group_format_bind");
        var prepared = _materialsPreparedProjection;
        _materialsPreparedProjection = null;
        var isKp = _materialsMode == "kp" && _materialsSort == "kp";
        if (prepared is not null && (!ReferenceEquals(prepared.Data, data) ||
            prepared.Options.Contract != _contractId || prepared.Options.Mode != _materialsMode ||
            prepared.Options.Sort != _materialsSort || prepared.Options.OrderVersion != _materialsOrderVersion))
            prepared = null;
        // The addressed group reader already computed exact totals on the
        // worker. A stable hierarchy/frozen permutation may use the existing
        // row patch rather than republishing every prepared model.
        var preparedKp=preferAddressedGroupPatch && isKp && prepared?.KpCounts is {} exactKp &&
            ReferenceEquals(exactKp.Source,data.Positions)?exactKp:null;
        var preparedOrdered=preferAddressedGroupPatch && !isKp && prepared?.OrderedCounts is {} exactOrdered &&
            ReferenceEquals(exactOrdered.Source,data.Positions) && prepared.Options.Order.SharesFrozenOrderWith(_materialsOrder)?exactOrdered:null;
        if (preserveRows && isKp && (prepared is null || preparedKp is not null) &&
            TryPatchMaterialsKp(data, out var patchedCounts,preparedKp))
        {
            if(preparedKp is not null)StartupTrace.Mark("embedded_materials_addressed_group_row_patch");
            PublishMaterialsRows(patchedCounts, preserveRows);
            return;
        }

        if (preserveRows && !isKp && (prepared is null || preparedOrdered is not null) &&
            TryPatchMaterialsOrdered(data, out var orderedCounts,preparedOrdered))
        {
            if(preparedOrdered is not null)StartupTrace.Mark("embedded_materials_addressed_group_row_patch");
            PublishMaterialsRows(orderedCounts, preserveRows);
            return;
        }

        var groupedCounts = isKp ? prepared?.KpCounts ?? MaterialsTileTotals.CountBySystem(data.Positions) : null;
        var orderedTotals = isKp ? null : prepared?.OrderedCounts ?? MaterialsTileTotals.CountSnapshot(data.Positions);
        var counts = groupedCounts?.Total ?? orderedTotals!.Total;
        List<MaterialsRow> built;
        if (prepared is not null)
        {
            _materialsLabels = prepared.Labels;
            built = prepared.Rows;
            if (!isKp)
            {
                _materialsOrder = prepared.Options.Order;
                ++_materialsOrderVersion;
            }
        }
        else if (isKp)
        {
            _materialsLabels = MaterialsProjection.SystemLabels(data.Systems);
            built = MaterialsBuildKp(data, _materialsLabels,
                () => groupedCounts!, CancellationToken.None);
        }
        else built = MaterialsBuildView(data);
        var initialVisibility = _materialsBuilt.Count == 0 &&
            (MaterialsGrid.ItemsSource is null || _checkedMaterialsOpening is { } opening &&
             (opening.Complete || opening.ViewChanged) && ReferenceEquals(opening.Data, data) && ReferenceEquals(opening.Source, MaterialsGrid.ItemsSource))
            ? prepared?.InitialVisibility : null;
        // No live rows exist in this branch, so the detached list is exactly
        // the one indexed by the worker. Refreshes retain the old reuse path.
        _materialsBuilt = initialVisibility is not null ? built :
            preserveRows ? ReuseMaterialRows(_materialsBuilt, built) : built;
        RememberMaterialsKp(isKp ? data : null, groupedCounts);
        RememberMaterialsOrdered(isKp ? null : data, orderedTotals);
        _materialsVisibleRows = initialVisibility ?? _materialsVisibleRows.ReuseOrBuild(_materialsBuilt);
        PublishMaterialsRows(counts, preserveRows);
    }

    private void PublishMaterialsRows((decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts,
        bool preserveRows)
    {
        ResetMaterialsAggregate();
        if (_materialsSalePreviews.Count != 0) QueueMaterialsAggregate();
        MaterialsFillTiles(counts);
        MaterialsSyncFilters(counts);
        MaterialsFillSystemFilter();
        MaterialsApplyViewFilter(deferWhileEditing: preserveRows);
        MaterialsSyncViewButtons();
    }

    private Dictionary<long, string> _materialsLabels = new();

    private static string MissingMaterialPurchaseText(decimal sale) => sale == 0m ? "" : "—";

    private static MaterialsRow MaterialsPositionRow(CostMaterialsPosition p, string num, string? systemLabel = null, MaterialsRow? parent = null, OrdinarySaleEvidence? ordinarySale=null, OrdinarySaleForecast? ordinaryForecast=null)
    {
        var values = MaterialsProjection.Position(p);
        var cu = values.UnitCost;
        var sub = p.ParentId is not null;
        var hasFact = p.Fact is not null;
        var label = systemLabel ?? "";
        var priceText = sub ? "" : MatMoney(p.Price);
        var amount = values.Amount;
        string costText, costSumText = "", markupText = "", markupRaw = "", marginText = "";
        var costMissing = false;
        var costWork = false;
        var markupWarn = false;
        var marginNegative = false;
        if (cu is decimal unit)
        {
            costText = MatMoney(unit);
            costSumText = MatMoney(values.CostSum!.Value);
            if (!sub && p.Price != 0m)
            {
                var mk = values.Markup;
                if (mk is decimal value)
                {
                    markupText = Math.Round(value, 0, MidpointRounding.ToEven).ToString("0", Ru);
                    markupRaw = value.ToString("0.0", Ru);
                    markupWarn = values.MarkupWarn;
                    var margin = values.Margin!.Value;
                    marginText = MatMoney(margin);
                    marginNegative = margin < 0m;
                }
            }
        }
        else if (!sub && p.Price != 0m && p.Work)
        {
            costText = "работа";
            costWork = true;
        }
        else
        {
            costText = !sub ? MissingMaterialPurchaseText(p.Price) : "";
            costMissing = costText.Length != 0;
        }
        return new MaterialsRow
        {
            Source = p,
            SystemId = p.SystemId,
            PositionId = p.Id,
            Parent = parent,
            IsExpanded = !p.IsAreaSummary,
            IsSub = sub,
            IsWork = p.Work,
            HasFact = hasFact,
            CostMissing = costMissing,
            CostWork = costWork,
            MarkupWarn = markupWarn,
            MarginNegative = marginNegative,
            NoCostFlag = values.NoCost,
            NoPriceFlag = values.NoPrice,
            Num = num,
            Name = p.Name,
            Unit = p.Unit,
            QtyText = NumberText.QtyText(p.Qty),
            QtyRaw = p.Qty.ToString("0.############################", Ru),
            PriceText = priceText,
            PriceRaw = MaterialsSaleInput(p),
            AmountText = sub ? "" : MatMoney(amount),
            OrdinarySaleDisplay = ordinarySale,
            OrdinarySaleForecast = ordinaryForecast,
            CostText = costText,
            CostRaw = MaterialsPlanInput(p),
            CostSumText = costSumText,
            MarkupText = markupText,
            MarkupRaw = markupRaw,
            MarginText = marginText,
            FactText = p.Fact is decimal fact ? MatMoney(fact) : "",
            FactRaw = p.Fact is decimal ? NumberText.QtyText(p.Fact!.Value) : "",
            Supplier = p.Supplier,
            NoteText = p.CostNote,
            RowBackground = RowColorPalette.Background(p.CostColor),
            SystemLabel = label,
            UnitCost = cu,
            Plan = p.Plan,
            Price = p.Price,
        };
    }

    internal static List<MaterialsRow> MaterialsBuildKp(CostMaterialsData data,
        Dictionary<long, string> labels,
        Func<MaterialsTileTotals.GroupedCounts> groupedCounts,
        CancellationToken token, int openingRows = 0, MaterialsProjection.KpBands? bands = null,
        Action<MaterialsRow[]>? gridOpening = null, Predicate<CostMaterialsPosition>? openingNativeFilter = null,
        long? openingSystemId = null, Func<CostMaterialsPosition,OrdinarySaleEvidence?>? ordinarySaleOverride=null,
        Func<CostMaterialsPosition,OrdinarySaleForecast?>? ordinaryForecast=null)
    {
        var rows = new List<MaterialsRow>();
        List<MaterialsRow>? first = gridOpening is not null && openingRows > 0 ? new(openingRows) : null;
        token.ThrowIfCancellationRequested();
        // These are the actual grid headers, so their money must be exact before the handoff.
        var countsBySystem = groupedCounts().BySystem;
        var ordinarySale=ordinarySaleOverride??OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data);
        void Add(MaterialsRow row, bool visible = true)
        {
            rows.Add(row);
            if (visible && first is not null)
            {
                first.Add(row);
                if (first.Count == openingRows)
                {
                    token.ThrowIfCancellationRequested();
                    gridOpening!(first.ToArray());
                    first = null;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        bands ??= MaterialsProjection.KpBands.From(data.Positions, token);
        // Private slots preserve complete canonical order without building
        // hidden sections, nonmatching roots or collapsed children up front.
        // Only real, fully formed visible rows are offered to the grid.
        List<(int Start, long Id, string Name, bool IsSub, int Number)>? deferredSections = null;
        List<(int Start, CostMaterialsPosition Source, int Number, MaterialsRow Header)>? deferred = null;
        MaterialsRow Header(long id, string name, bool isSub, int number)
        {
            var header = MaterialsKpHeader(id, name != "Без системы" ? number.ToString(Ru) : "",
                labels.GetValueOrDefault(id, name), isSub, countsBySystem.GetValueOrDefault(id));
            if (gridOpening is not null) header.HasChildren = bands.Get(false, id).Count != 0;
            return header;
        }
        MaterialsRow Root(CostMaterialsPosition p, int number, MaterialsRow header)
        {
            var position = MaterialsPositionRow(p, number.ToString(Ru), labels.GetValueOrDefault(p.SystemId), header,ordinarySale?.Invoke(p),ordinaryForecast?.Invoke(p));
            if (gridOpening is not null) position.HasChildren = bands.Get(true, p.Id).Count != 0;
            return position;
        }
        MaterialsRow Child(CostMaterialsPosition kid, MaterialsRow parent) =>
            MaterialsPositionRow(kid, "", labels.GetValueOrDefault(kid.SystemId), parent);
        bool MatchesNative(CostMaterialsPosition p)
        {
            token.ThrowIfCancellationRequested();
            return openingNativeFilter!(p);
        }
        // Exactly the same eligibility as the final index: descendants may
        // reveal a nonmatching parent, but a system header also owns its
        // selected-system predicate (even for a cross-system child).
        bool RootMatches(CostMaterialsPosition p) => MatchesNative(p) || bands.Get(true, p.Id).Any(MatchesNative);
        int CompleteRoot(int start, CostMaterialsPosition p, int number, MaterialsRow header)
        {
            var position = rows[start] ??= Root(p, number, header);
            var i = start + 1;
            foreach (var kid in bands.Get(true, p.Id))
            {
                token.ThrowIfCancellationRequested();
                rows[i++] ??= Child(kid, position);
            }
            return i;
        }
        var num = 1;
        foreach (var (id, name, isSub, _) in data.Systems)
        {
            token.ThrowIfCancellationRequested();
            var members = bands.Get(false, id);
            var start = rows.Count;
            if (first is not null && openingNativeFilter is not null &&
                (!MaterialsVisibleRows.SystemMatches(id, openingSystemId) || !members.Any(RootMatches)))
            {
                (deferredSections ??= []).Add((start, id, name, isSub, num));
                rows.Add(null!);
                if (name != "Без системы") num++;
                foreach (var p in members)
                {
                    token.ThrowIfCancellationRequested();
                    rows.AddRange(Enumerable.Repeat<MaterialsRow>(null!, bands.Get(true, p.Id).Count + 1));
                    num++;
                }
                continue;
            }
            var header = Header(id, name, isSub, num);
            Add(header, visible: members.Count != 0);
            if (name != "Без системы") num++;
            foreach (var p in members)
            {
                token.ThrowIfCancellationRequested();
                var rootStart = rows.Count;
                var kids = bands.Get(true, p.Id);
                if (first is not null && openingNativeFilter is not null && !RootMatches(p))
                {
                    (deferred ??= []).Add((rootStart, p, num++, header));
                    rows.AddRange(Enumerable.Repeat<MaterialsRow>(null!, kids.Count + 1));
                    continue;
                }
                var position = Root(p, num, header);
                Add(position);
                if (first is not null && !position.IsExpanded)
                {
                    if (kids.Count != 0)
                    {
                        (deferred ??= []).Add((rootStart, p, num, header));
                        rows.AddRange(Enumerable.Repeat<MaterialsRow>(null!, kids.Count));
                    }
                }
                else
                {
                    var skipped = false;
                    foreach (var kid in kids)
                    {
                        token.ThrowIfCancellationRequested();
                        if (first is not null && openingNativeFilter is not null && !MatchesNative(kid))
                        {
                            rows.Add(null!);
                            skipped = true;
                        }
                        else Add(Child(kid, position), visible: position.IsExpanded);
                    }
                    if (skipped) (deferred ??= []).Add((rootStart, p, num, header));
                }
                num++;
            }
        }
        token.ThrowIfCancellationRequested();
        if (first is { Count: > 0 }) gridOpening!(first.ToArray());
        if (deferredSections is not null)
            foreach (var (start, id, name, isSub, number) in deferredSections)
            {
                token.ThrowIfCancellationRequested();
                var header = rows[start] ??= Header(id, name, isSub, number);
                var index = start + 1;
                var next = name == "Без системы" ? number : number + 1;
                foreach (var p in bands.Get(false, id))
                {
                    token.ThrowIfCancellationRequested();
                    index = CompleteRoot(index, p, next++, header);
                }
            }
        if (deferred is not null)
            foreach (var (start, p, number, header) in deferred)
            {
                token.ThrowIfCancellationRequested();
                CompleteRoot(start, p, number, header);
            }
        return rows;
    }

    /// <summary>Подписи систем для всплывашек: «Родитель > подраздел» (System.label).</summary>
    private void MaterialsComputeSystemLabels()
    {
        var data = _materialsData!;
        _materialsLabels = MaterialsProjection.SystemLabels(data.Systems);
    }

    private List<MaterialsRow> MaterialsBuildView(CostMaterialsData data)
    {
        MaterialsComputeSystemLabels();
        ++_materialsOrderVersion;
        var top = MaterialsOrderedTop(data);
        return MaterialsBuildOrderedRows(top, _materialsLabels, _materialsMode, CancellationToken.None,
            ordinarySale:OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data));
    }

    internal static List<MaterialsRow> MaterialsBuildOrderedRows(List<CostMaterialsPosition> top,
        Dictionary<long, string> labels, string mode, CancellationToken token, bool regroupPublished = false,
        int openingRows = 0, Action<MaterialsRow[]>? gridOpening = null, Predicate<MaterialsRow>? openingLeafFilter = null,
        Predicate<CostMaterialsPosition>? openingNativeFilter = null,Func<CostMaterialsPosition,OrdinarySaleEvidence?>? ordinarySale=null,
        Func<CostMaterialsPosition,OrdinarySaleForecast?>? ordinaryForecast=null)
    {
        token.ThrowIfCancellationRequested();
        var rows = new List<MaterialsRow>();
        List<MaterialsRow>? first = gridOpening is not null && openingRows > 0 ? new(openingRows) : null;
        // Only complete groups and members which the native filter proves
        // can enter the first frame. Hidden slots stay private until Finish.
        List<(int Start, MaterialsProjection.SupplierGroup Group, bool HeaderOnly)>? deferred = null;
        List<(int Start, List<CostMaterialsPosition> Members, int Parent)>? deferredMerged = null;
        MaterialsRow SupplierHeader(MaterialsProjection.SupplierGroup group)
        {
            var header = MaterialsSupplierHeader(group.Supplier, group.Members, group.Cost);
            if (gridOpening is not null) header.HasChildren = group.Members.Count != 0;
            return header;
        }
        MaterialsRow SupplierPosition(CostMaterialsPosition p, MaterialsRow header) =>
            MaterialsPositionRow(p, "", labels.GetValueOrDefault(p.SystemId), header,ordinarySale?.Invoke(p),ordinaryForecast?.Invoke(p));
        MaterialsRow MergedHeader(List<CostMaterialsPosition> members, MaterialsRow? parent)
        {
            var group = MaterialsMergedHeader(members, labels, parent);
            if (gridOpening is not null) group.HasChildren = true;
            return group;
        }
        MaterialsRow MergedPosition(CostMaterialsPosition p, MaterialsRow? group, bool member) =>
            member && regroupPublished && ordinarySale is null && ordinaryForecast is null
                ? new MaterialsRow { RegroupMember = true, Source = p, PositionId = p.Id, SystemId = p.SystemId,
                    SystemLabel = labels.GetValueOrDefault(p.SystemId, ""), Parent = group }
                : MaterialsPositionRow(p, "", labels.GetValueOrDefault(p.SystemId), group,ordinarySale?.Invoke(p),ordinaryForecast?.Invoke(p));
        MaterialsRow? Parent(int index) => index < 0 ? null : rows[index];
        bool MatchesNative(CostMaterialsPosition p)
        {
            token.ThrowIfCancellationRequested();
            return openingNativeFilter!(p);
        }
        void Add(MaterialsRow row)
        {
            rows.Add(row);
            if (first is null ||
                !(openingLeafFilter?.Invoke(row) ?? MaterialsVisibleRows.OpeningUnfilteredVisible(row))) return;
            first.Add(row);
            if (first.Count == openingRows)
            {
                token.ThrowIfCancellationRequested();
                gridOpening!(first.ToArray());
                first = null;
            }
        }
        List<MaterialsRow> Finish()
        {
            token.ThrowIfCancellationRequested();
            if (first is { Count: > 0 }) gridOpening!(first.ToArray());
            if (deferred is not null)
                foreach (var (start, group, headerOnly) in deferred)
                {
                    token.ThrowIfCancellationRequested();
                    var header = rows[start] ??= SupplierHeader(group);
                    if (headerOnly) continue;
                    for (var i = 0; i < group.Members.Count; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        rows[start + i + 1] ??= SupplierPosition(group.Members[i], header);
                    }
                }
            if (deferredMerged is not null)
                foreach (var (start, members, parent) in deferredMerged)
                {
                    token.ThrowIfCancellationRequested();
                    if (members.Count == 1)
                        rows[start] ??= MergedPosition(members[0], Parent(parent), member: false);
                    else
                    {
                        var group = rows[start] ??= MergedHeader(members, Parent(parent));
                        for (var i = 0; i < members.Count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            rows[start + i + 1] ??= MergedPosition(members[i], group, member: true);
                        }
                    }
                }
            return rows;
        }
        // The collapsed merged header's name is exactly its first member's
        // name: the name-only group match (no missing/system restriction)
        // implies that member matches too. Thus ANY native member proves
        // exact eligibility, including groups spanning multiple systems.
        void AddMerged(List<CostMaterialsPosition> membersInOrder, int parent = -1, bool parentVisible = true)
        {
            foreach (var ps in MaterialsMerge.Groups(membersInOrder))
            {
                token.ThrowIfCancellationRequested();
                var start = rows.Count;
                if (first is not null && (!parentVisible || openingNativeFilter is not null && !ps.Any(MatchesNative)))
                {
                    (deferredMerged ??= []).Add((start, ps, parent));
                    rows.AddRange(Enumerable.Repeat<MaterialsRow>(null!, ps.Count == 1 ? 1 : ps.Count + 1));
                    continue;
                }
                if (ps.Count == 1)
                {
                    Add(MergedPosition(ps[0], Parent(parent), member: false));
                    continue;
                }
                var group = MergedHeader(ps, Parent(parent));
                Add(group);
                // Merged children retain their default collapsed disclosure even
                // during search, so they never consume the first visible budget.
                if (first is not null)
                {
                    (deferredMerged ??= []).Add((start, ps, parent));
                    rows.AddRange(Enumerable.Repeat<MaterialsRow>(null!, ps.Count));
                }
                else
                    foreach (var p in ps)
                    {
                        token.ThrowIfCancellationRequested();
                        Add(MergedPosition(p, group, member: true));
                    }
            }
        }
        if (mode == "kp")
        {
            var number = 1;
            foreach (var p in top)
            {
                token.ThrowIfCancellationRequested();
                Add(MaterialsPositionRow(p, (number++).ToString(Ru), labels.GetValueOrDefault(p.SystemId),ordinarySale:ordinarySale?.Invoke(p),ordinaryForecast:ordinaryForecast?.Invoke(p)));
            }
            return Finish();
        }
        if (mode is "sup" or "sup_same")
        {
            foreach (var g in MaterialsProjection.SupplierGroups(top))
            {
                token.ThrowIfCancellationRequested();
                var members = g.Members;
                var start = rows.Count;
                if (first is not null && openingNativeFilter is not null && !members.Any(MatchesNative))
                {
                    var merged = mode == "sup_same";
                    (deferred ??= []).Add((start, g, merged));
                    rows.AddRange(Enumerable.Repeat<MaterialsRow>(null!, merged ? 1 : members.Count + 1));
                    if (merged) AddMerged(members, start, parentVisible: false);
                    continue;
                }
                var header = SupplierHeader(g);
                Add(header);
                if (mode == "sup")
                {
                    var skipped = false;
                    foreach (var p in members)
                    {
                        token.ThrowIfCancellationRequested();
                        if (first is not null && openingNativeFilter is not null && !MatchesNative(p))
                        {
                            rows.Add(null!); // nonmatching member, deferred private slot
                            skipped = true;
                        }
                        else Add(SupplierPosition(p, header));
                    }
                    if (skipped) (deferred ??= []).Add((start, g, false));
                }
                else
                {
                    AddMerged(members, start);
                }
            }
            return Finish();
        }
        // «Одинаковые вместе» (same): имя+ед. на одной строке, сумма количеств.
        AddMerged(top);
        return Finish();
    }

    private static MaterialsRow MaterialsSupplierHeader(string supplier,
        IReadOnlyList<CostMaterialsPosition> members, decimal cost)
    {
        return new MaterialsRow
        {
            SupplierBranch = supplier,
            IsGroup = true,
            IsSystemHeader = true,   // жирная шапка, не редактируется
            Name = (supplier.Length == 0 ? "Поставщик не указан" : supplier) + "  ·  " + members.Count + " поз.",
            CostSumText = cost != 0m ? MatMoney(Money.Round2(cost)) : "",
            RowBackground = supplier.Length == 0 ? "#FEF3C7" : "#F1F4F9",
            MemberIds = members.Select(p => p.Id).ToArray(),
        };
    }

    private static string MaterialsSaleInput(CostMaterialsPosition position) =>
        position.ParentId is null && position.Price != 0m ? Money.EditorText(position.Price) : "";

    private static string MaterialsMergedPriceText(IReadOnlySet<decimal> prices) =>
        prices.Count == 1 ? MatMoney(prices.First()) : "разные";

    private static string MaterialsPlanInput(CostMaterialsPosition position) =>
        position.Plan is decimal plan ? Money.EditorText(plan) : "";

    private static string MaterialsMergedCostText(IReadOnlySet<decimal?> costs) =>
        costs.Count == 1 ? costs.First() is decimal value ? MatMoney(value) : "" : "разные";

    private static MaterialsRow MaterialsMergedHeader(IReadOnlyList<CostMaterialsPosition> ps,
        Dictionary<long, string> labels, MaterialsRow? parent)
    {
        var p0 = ps[0];
        var merged = GmcSmeta.Core.Domain.MaterialsMerge.Summarize(ps);
        var (qty, sum, costSum, cov, prices, costs, suppliers, notes, oneMarkup, markupValues) = merged;
        return new MaterialsRow
        {
            IsGroup = true,
            Parent = parent,
            IsExpanded = false,
            SystemId = p0.SystemId,
            Name = p0.Name,
            Unit = p0.Unit,
            QtyText = NumberText.QtyText(qty),
            PriceText = MaterialsMergedPriceText(prices),
            PriceRaw = "",
            AmountText = MatMoney(sum),
            CostText = MaterialsMergedCostText(costs),
            CostRaw = "",
            CostMissing = costs.Any(c => c is null),
            CostSumText = costSum != 0m ? MatMoney(Money.Round2(costSum)) : "",
            MarkupText = oneMarkup is decimal mk
                ? Math.Round(mk, 0, MidpointRounding.ToEven).ToString("0", Ru)
                : markupValues.Count > 1 ? "разные" : "",
            MarkupRaw = oneMarkup is decimal m1 ? m1.ToString("0.#", Ru) : "",
            MarginText = costSum != 0m ? MatMoney(Money.Round2(cov - costSum)) : "",
            Supplier = suppliers.Count == 1 ? suppliers.First() : "разные",
            NoteText = notes.Count == 1 ? notes.First() : "разные",
            RowBackground = RowColorPalette.Background(RowColorPalette.Common(ps.Select(p => p.CostColor)), "#E8F0FE"),
            MemberIds = ps.Select(p => p.Id).ToArray(),
            SystemLabel = labels.GetValueOrDefault(p0.SystemId),
        };
    }

    // ------------------------------------------------------------------ sorting
    private List<CostMaterialsPosition> MaterialsOrderedTop(CostMaterialsData data) =>
        _materialsOrder.Order(_contractId, _materialsMode, _materialsSort, _materialsTop, MatRowColors);

    // ------------------------------------------------------------------ filtering
    private void MaterialsApplyViewFilter(bool deferWhileEditing = false)
    {
        if (MaterialsGrid is null || _materialsUpdatingSystemFilter) return;
        CancelMaterialsSearchProjection();
        _materialsSearchDebounce?.Stop();
        var options = CaptureMaterialsFilter();
        var index=DisplayedMaterialsIndex;
        PublishMaterialsFilter(index,index.FilterCurrent(options.Query, options.NoCost, options.NoPrice, options.SystemId,
            _materialsSearchDisclosure.SearchCollapsed), deferWhileEditing);
    }

    private void PublishMaterialsFilter(MaterialsVisibleRows index,List<MaterialsRow> result, bool deferWhileEditing = false)
    {
        // Completion can race even a synchronous filter. Never send detached rows
        // down the native editable path, including when that display just expired.
        if(!ReferenceEquals(index,DisplayedMaterialsIndex))return;
        _materialsSearchDirty = false;
        if(!ReferenceEquals(index,_materialsVisibleRows))
        {
            if(ActiveSupplierMaterialDisplay is {} supplier && ReferenceEquals(index,supplier.Active?.Index))supplier.Publish(result);
            return;
        }
        var grid = MaterialsGrid;
        var previousSource = grid.ItemsSource;
        bool ContinueStructure()
        {
            if (_detached || !ReferenceEquals(grid, MaterialsGrid) ||
                !ReferenceEquals(previousSource, grid.ItemsSource) || !ReferenceEquals(index, _materialsVisibleRows)) return false;
            if (!HasGridEdit(grid)) return true;
            // All callers, including a ready background result and an idle
            // row-end flush, must keep a live editor on its original source.
            _materialsFilterDeferred = true;
            return false;
        }

        // Keep selection, viewport and edit controls for an unchanged view.
        // New authoritative rows always have different references.
        if (grid.ItemsSource is ObservableCollection<MaterialsRow> existing &&
            MaterialsVisibleRows.SameReferences(existing, result))
        {
            _materialsFilterDeferred = false;
            _materialsVisibleRows.UpdateDisplayedExpansion(MaterialsSearch.Text, _materialsSearchDisclosure.SearchCollapsed);
            // Equal mounted rows need no structural deferral. Only an actual
            // saved viewport may wait for the editor; do not mark a stable
            // search/system filter busy just to probe an absent cold view.
            if (_acceptedColdView is { Mode: "materials" } cold && ReferenceEquals(cold.Grid, grid) &&
                ContinueStructure() && TakeAcceptedColdView("materials", grid) is { } loanView)
                loanView.Restore(grid, CostViewportKey, ContinueStructure);
            return;
        }
        if (!ContinueStructure()) return;
        _materialsFilterDeferred = false;
        _materialsVisibleRows.UpdateDisplayedExpansion(MaterialsSearch.Text, _materialsSearchDisclosure.SearchCollapsed);
        // Updating the disclosure chevrons raises synchronous PropertyChanged.
        // Another editor/source may now own the grid.
        if (!ContinueStructure()) return;
        if (_materialsPendingOrder is MaterialsTransferRows { IsDisplayed: true } transfer &&
            transfer.SameDocument() && !HasGridEdit(grid))
        {
            SwapMaterialTransferRows(grid, new(result), transfer.SameDocument);
            return;
        }
        if (grid.ItemsSource is SupplierDisplayTree preview && preview.SameVisit() && !HasGridEdit(grid))
        {
            SupplierSelection.Capture(grid).Swap(grid, preview.Refilter(), preview.SameVisit);
            return;
        }
        // Filtering the existing index keeps exact row references. Only a
        // rebuilt native row (or the retired cold loan) needs semantic identity.
        var selected = GridSelectionScope.CaptureVisibleCells<MaterialsRow>(grid);
        var current = grid.CurrentCell;
        var currentItem = GridSelectionScope.IsCurrentVisibleCell(grid, current) ? current.Item as MaterialsRow : null;
        var viewport = GridViewportOffsets.Capture(grid);
        var anchor = GridViewportOffsets.CaptureReferenceAnchors(grid, currentItem);
        bool Retained(object item) => item is MaterialsRow row && index.ContainsReference(row);
        var sameRows = (currentItem is null || Retained(currentItem)) && selected.All(cell => Retained(cell.Item)) &&
            (anchor?.Current is not { } active || Retained(active.Item)) &&
            (anchor?.Top is not { } top || Retained(top.Item));
        var saved = TakeAcceptedColdView("materials", grid) ?? (previousSource is not null && !sameRows
            ? GridViewportOffsets.KeyedView.Capture(grid, CostViewportKey) : null);
        var contract = _contractId;
        ObservableCollection<MaterialsRow> source;
        if (_checkedMaterialsOpening is { ViewChanged: true } opening && ReferenceEquals(opening.Source, previousSource) &&
            previousSource is EstimateGridRowUpdates.BatchRows<MaterialsRow> mounted)
        {
            // Discard WPF's old row indices before the Reset, and restore only
            // actual surviving identities on the same first-frame collection.
            if (!ContinueStructure()) return;
            grid.UnselectAllCells();
            if (!ContinueStructure()) return;
            grid.CurrentCell = default;
            if (!ContinueStructure()) return;
            mounted.ReplaceSnapshot(result);
            source = mounted;
        }
        else
        {
            source = new(result);
            if (!ContinueStructure()) return;
            grid.ItemsSource = source;
        }
        bool IsCurrent() => !_detached && _contractId == contract &&
            ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(index, _materialsVisibleRows) &&
            ReferenceEquals(grid.ItemsSource, source) && !HasGridEdit(grid);
        if (saved is not null)
        {
            saved.Restore(grid, CostViewportKey, IsCurrent);
            return;
        }
        DataGridCellInfo? currentCell = currentItem is not null ? current : null;
        if (!GridSelectionScope.RestoreResolvedCells(grid, selected, IsCurrent, currentCell)) return;
        if (anchor is not null)
            viewport?.RestoreReferenceAnchorDeferred(grid, anchor, () => IsCurrent() && grid.IsVisible &&
                _visibleEstimateMode == "materials" && ReferenceEquals(grid, MaterialsGrid));
        else viewport?.Restore(grid, IsCurrent);
    }

    private void MaterialsSyncFilters((decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts)
    {
        if (MaterialsNoCostToggle is not null)
        {
            MaterialsNoCostText.Text = $"Без закупочных цен: {counts.Missing}";
            MaterialsNoCostToggle.Visibility =
                counts.Missing > 0 || MaterialsNoCostToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        if (MaterialsNoPriceToggle is not null)
        {
            MaterialsNoPriceText.Text = counts.NoPrice > 0 ? $"Без цены: {counts.NoPrice}" : "Без цены";
            MaterialsNoPriceToggle.Visibility =
                counts.NoPrice > 0 || MaterialsNoPriceToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private bool MaterialsFillTiles((decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts, CostMaterialsData? snapshot = null,
        Func<bool>? publicationCurrent = null)
    {
        if (publicationCurrent?.Invoke() == false) return false;
        var data = snapshot ?? _materialsData!;
        var tAmount = data.TransportAmount;
        var tCost = data.TransportCost;
        var (rev, cost, cov) = GmcSmeta.Core.Domain.MaterialsTileTotals.IncludeTransport(counts, tAmount, tCost);
        MatTileRevCaption.Text = tAmount != 0m ? "Цена клиенту (материалы + транспорт)" : "Цена клиенту (материалы)";
        if (publicationCurrent?.Invoke() == false) return false;
        MatTileRevValue.Text = MatMoney(rev);
        if (publicationCurrent?.Invoke() == false) return false;
        MatTileCostValue.Text = cost != 0m ? MatMoney(cost) : "не внесена";
        if (publicationCurrent?.Invoke() == false) return false;
        var transCaption = MatTileTransCaption ??= MatTileTrans.Template?.FindName("MatTileTransCaption", MatTileTrans) as TextBlock;
        if (publicationCurrent?.Invoke() == false) return false;
        var transValue = MatTileTransValue ??= MatTileTrans.Template?.FindName("MatTileTransValue", MatTileTrans) as TextBlock;
        var noteText = MaterialsTransportNote(data.TransportNoteJson);
        if (publicationCurrent?.Invoke() == false) return false;
        if (transCaption is not null)
            transCaption.Text = tAmount != 0m
                ? $"Транспорт · клиенту {MatMoney(tAmount)}" + (noteText.Length > 0 ? "  ·  от поставщика" : "")
                : "Транспорт · в смете нет";
        if (publicationCurrent?.Invoke() == false) return false;
        if (transValue is not null)
            transValue.Text = tCost is decimal ourCost
                ? $"нам {MatMoney(ourCost)}"
                : tAmount != 0m ? "впишите расход" : "—";
        if (publicationCurrent?.Invoke() == false) return false;
        MatTileTrans.ToolTip = tCost is decimal cost2
            ? $"Клиенту: {MatMoney(tAmount)}\nНам: {MatMoney(cost2)}\nМаржа на транспорте: {MatMoney(tAmount - cost2)}" +
              (noteText.Length > 0 ? $"\nПосчитано: {noteText}" : "") +
              "\n\nЩёлкните, чтобы поправить, сколько транспорт стоит нам"
            : "Щёлкните и впишите, сколько транспорт стоит нам. Сумма клиенту — из сметы («Транспорт» в итогах сметы)";
        var margin = cov - cost;
        if (publicationCurrent?.Invoke() == false) return false;
        MatTileMarginCaption.Text = (tAmount != 0m && tCost is not null
            ? "Маржа: материалы + транспорт" : "Маржа на материалах") + (cov == 0m ? "  ·  впишите закуп" : "");
        if (publicationCurrent?.Invoke() == false) return false;
        MatTileMarginValue.Text = cov != 0m
            ? $"{MatMoney(margin)}  ·  {(margin / cov * 100m).ToString("0.0", Ru)}%"
            : "—";
        if (publicationCurrent?.Invoke() == false) return false;
        MatTileMarginValue.ToolTip = "Маржа считается по строкам, где известна закупочная цена";
        return publicationCurrent?.Invoke() != false;
    }

    private static string MaterialsTransportNote(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        try
        {
            var node = System.Text.Json.JsonDocument.Parse(json).RootElement;
            if (node.ValueKind != System.Text.Json.JsonValueKind.Object) return "";
            if (!node.TryGetProperty("sup", out var sup) || sup.GetArrayLength() == 0) return "";
            var names = sup.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0);
            decimal pct = 0m, baseAmount = 0m;
            if (node.TryGetProperty("pct", out var pctEl) && pctEl.TryGetDecimal(out var p)) pct = p;
            if (node.TryGetProperty("base", out var baseEl) && baseEl.TryGetDecimal(out var b)) baseAmount = b;
            return $"{string.Join(", ", names)} — {NumberText.QtyText(pct)} % от {MatMoney(baseAmount)}";
        }
        catch (System.Text.Json.JsonException)
        {
            return "";
        }
    }

    private void MaterialsFillSystemFilter()
    {
        if (MaterialsSystemFilter is null) return;
        var selected = MaterialsSystemFilter.SelectedItem as MatSystemOption;
        var options = new List<MatSystemOption> { new(null, "Все системы") };
        foreach (var (id, name, _, _) in _materialsData!.Systems)
            options.Add(new MatSystemOption(id, _materialsLabels.GetValueOrDefault(id, name)));
        if (MaterialsSystemFilter.ItemsSource is IEnumerable<MatSystemOption> existing &&
            existing.SequenceEqual(options) && selected is not null) return;
        _materialsUpdatingSystemFilter = true;
        try
        {
            MaterialsSystemFilter.ItemsSource = options;
            MaterialsSystemFilter.SelectedItem =
                options.FirstOrDefault(o => o.Id == selected?.Id) ?? options[0];
        }
        finally { _materialsUpdatingSystemFilter = false; }
    }

    private void MaterialsSyncViewButtons()
    {
        if (MaterialsView is { } view)
        {
            StyleBlue(view.MaterialsGroupingButton, _materialsMode != "kp");
            StyleBlue(view.MaterialsSortingButton, _materialsSort != "kp");
        }
        if (MaterialsResetViewButton is not null)
            MaterialsResetViewButton.Visibility =
                _materialsMode != "kp" || _materialsSort != "kp" ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record MatSystemOption(long? Id, string Label)
    {
        public override string ToString() => Label;
    }

    // ------------------------------------------------------------------ helpers
    private bool MaterialsLocked => _estimate?.Locked != false || _materialsData?.Locked != false;

    /// <summary>Выделенные позиции (cost_view._selected_positions): строки, члены групп,
    /// целые системы (только верхние строки, вне КП).</summary>
    private static MaterialsSelectionRow SelectionRow(MaterialsRow row) =>
        new(row.IsSystemHeader, row.IsGroup, row.IsSub, row.IsWork,
            row.SystemId, row.PositionId, row.MemberIds);

    private List<long> MaterialsSelectedIds() => MaterialsSelectedIds(GridSelectionScope.Rows(MaterialsGrid).OfType<MaterialsRow>());

    private List<long> MaterialsSelectedIds(IEnumerable<MaterialsRow> rows) => MaterialsEditPolicy.SelectedIds(
        _materialsTop, rows.Select(SelectionRow));

    // A selected KP rectangle may cross decorative system headings. Like the
    // supplier command, color applies to the explicitly selected physical rows,
    // never to hidden extra members of an intervening heading.
    private bool MaterialsColorRectangle(MaterialsRow[] rows) =>
        _scopedReadNonce is not null && _materialsMode == "kp" &&
        rows.Any(row => row.IsSystemHeader) && rows.Any(row => !row.IsSystemHeader);

    private long[] MaterialsColorIds() => MaterialsColorIds(GridSelectionScope.Rows(MaterialsGrid).OfType<MaterialsRow>().ToArray());

    private long[] MaterialsColorIds(MaterialsRow[] rows,List<long>? selectedIds=null)
    {
        if (MaterialsColorRectangle(rows))
            return MaterialsEditPolicy.ClearIds("cost_color", rows.Select(SelectionRow));
        return (selectedIds ?? MaterialsSelectedIds(rows)).Concat(
                rows.Where(row => row.IsSub && row.PositionId > 0).Select(row => row.PositionId))
            .Distinct().Order().ToArray();
    }

    // ------------------------------------------------------------------ editing
    private void MaterialsGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (TryBeginHistoryInput(MaterialsGrid,e)) return;
        MaterialsGrid_BeginningEditCore(sender, e);
        if (e.Cancel) ExplainDerivedCostRefusal(sender, e);
    }

    private void MaterialsGrid_BeginningEditCore(object sender, DataGridBeginningEditEventArgs e)
    {
        if(_deferredLinkedNavigation is {Active:true}){e.Cancel=!TryBeginDeferredMaterialsDraft(e);return;}
        _scopedMaterialsEditor = null;
        // A returned singleton owns only its mandatory reader. Only the exact
        // fresh independent editor may hand off that reader, not other routes.
        if(_inputReadback is {Mode:"materials"} ownRead && _doc.CompanyId is null &&
            _scopedCellBurst is {Running:false,CostTabOwner:{} writer,CostTabReadOwner:not null,Arrival:null,GroupLane:null,
                CompanyRows:null,PurchasePair:null,FinancialRootBasis:null,AddressedPurchaseLane:false,CrossNotesJoined:false,
                Accepted:[{Field:"qty" or "price"}]} returned && ReferenceEquals(ownRead.Burst,returned) && !writer() &&
            NavigableCellTab is {Mode:"materials",Navigated:true,MaterialsOriginReturn:not null} readTab && ReferenceEquals(readTab.Burst,returned))
        {
            _addressedMaterialsPurchase=null;
            _scopedMaterialsEditor=ContinueReturnedMaterialsScalarReadback(sender,e,returned,ownRead);
            e.Cancel=_scopedMaterialsEditor is null;
            return;
        }
        _addressedMaterialsPurchase = _scopedReadNonce is null ? null : CaptureMaterialsPurchase(e);
        if (_addressedMaterialsPurchase is {} purchase && _scopedCellBurst is not null)
        {
            if (!ContinueAddressedCostEdit(purchase,sender,e,"materials"))
            {
                _addressedMaterialsPurchase=null;
                e.Cancel=true;
            }
            return;
        }
        // An ordinary scalar probe must not retire an addressed purchase lease.
        if (_inputReadback is not null && _scopedCellBurst is {AddressedPurchaseLane:true})
        { e.Cancel=true; return; }
        if (_scopedReadNonce is { } nonce)
        {
            if (e.Row.Item is SupplierDisplayRow loan)
            {
                _scopedMaterialsEditor=OpenSupplierNote(loan,e.Column);
                e.Cancel=_scopedMaterialsEditor is null;
                return;
            }
            if(e.Row.Item is MaterialsRow restored && ScopedMaterialsField(e.Column.Header?.ToString()??"") is {} restoredField)
                RebindWarmMaterialsOrigin(restored,restoredField);
            if(_inputReadback is not null && (_scopedCellBurst?.GroupLane is not null || _scopedCellBurst?.MaterialsPhysicalAnchor is not null ||
                    _scopedCellBurst?.FinancialRootBasis is not null && e.Row.Item is MaterialsRow {IsGroup:true}) &&
                e.Row.Item is MaterialsRow candidateGroup &&
                ScopedMaterialsField(e.Column.Header?.ToString()??"") is {} groupField &&
                MaterialsGroupPriceAvailable(candidateGroup,groupField,readingOwn:true))
            {
                if(!(_scopedCellBurst?.FinancialRootBasis is not null ?
                    TryContinueScopedInputReadback("materials",costGroupReadback:true,financialField:groupField,companyMaterialsGroup:candidateGroup) :
                    TryContinueCostGroupReadback("materials"))){e.Cancel=true;return;}
            }
            if (_inputReadback is not null && _scopedCellBurst?.FinancialRootBasis is not null)
            {
                // The same exact physical root is required before canceling an
                // unpublished own-series reader; not the ordinary direct-price lease.
                if(e.Row.Item is not MaterialsRow root || ScopedMaterialsField(e.Column.Header?.ToString() ?? "") is not { } rootField ||
                    ScopedMaterialsTargets(root,rootField,probeReadback:true) is not [var id] || id!=root.PositionId ||
                    !TryContinueScopedInputReadback("materials",id,financialField:rootField))
                {e.Cancel=true;return;}
            }
            else if (_inputReadback is not null && e.Row.Item is MaterialsRow candidate &&
                ScopedMaterialsField(e.Column.Header?.ToString() ?? "") is { } next &&
                (next is ("name" or "unit") ? MaterialsIdentityVisualTarget(_materialsMode,candidate) :
                    next is ("cost_note" or "qty" or "price" or "purchase_price") &&
                    candidate is {IsSub:false, IsGroup:false, IsSystemHeader:false, HasChildren:false,
                        Source:{ParentId:null, NativeProcurementId:null, Fact:null, Work:false, IsAreaSummary:false}}) &&
                MaterialsGrid is { } grid && GridSelectionScope.IsCurrentRow(grid,candidate) &&
                ScopedMaterialsTargets(candidate,next,probeReadback:true) is [var target] && target==candidate.PositionId)
                TryContinueScopedInputReadback("materials");
            var groupPrice=e.Row.Item is MaterialsRow candidateSelector &&
                (candidateSelector.IsGroup || MaterialsGroupKey(candidateSelector,_materialsMode) is not null ||
                    _scopedCellBurst?.GroupLane?.Mode=="materials")
                ? new MaterialsGroupPriceProbe(captureOperands:true) : null;
            if (e.Row.Item is not MaterialsRow scopedRow ||
                ScopedMaterialsField(e.Column.Header?.ToString() ?? "") is not { } field ||
                ScopedMaterialsTargets(scopedRow, field, inline: true,groupPrice:groupPrice) is not { } ids ||
                (field is not ("supplier" or "cost_price" or "material_fact_markup") && _scopedMaterialsCells is null &&
                 groupPrice?.UsesPrivateOperands!=true &&
                 !(field is ("price" or "purchase_price") && scopedRow.Source?.NativeProcurementId is > 0) &&
                 !(_scopedMaterialsCursor is { } financialCursor &&
                   (MaterialsFinancialRootOperand(scopedRow,field,financialCursor) is not null ||
                    MaterialsCostTabIdentity(scopedRow, field, financialCursor) is not null ||
                    MaterialsEstimateLabel(scopedRow,field,financialCursor) is not null ||
                    ScopedMaterialsFinancialSale(scopedRow, field, financialCursor) is not null ||
                    ScopedMaterialsFinancialPlan(scopedRow, field, financialCursor) is not null ||
                    ScopedMaterialsCompanyQuantityBasis(scopedRow, field, financialCursor) is not null ||
                    CostCurrentMaterialsQuantity(scopedRow,field,financialCursor) is not null ||
                    CaptureMaterialsLinkedQuantity(scopedRow,field,financialCursor) is not null))) ||
                _scopedMaterialsCursor is not { } cursor)
            {
                e.Cancel = _addressedMaterialsPurchase is null;
                return;
            }
            _scopedMaterialsEditor=CaptureMaterialsEdit(scopedRow,e.Column,field,cursor,nonce,ids,groupPrice);
            if(_scopedMaterialsEditor is null){e.Cancel=true;return;}
            if (scopedRow.IsGroup)
                SetStatus($"Изменение группы: все {scopedRow.MemberIds.Length} позиций, включая скрытые фильтром.", false);
            return;
        }
        if (!MaterialsCellReady || e.Row.Item is not MaterialsRow row)
        {
            e.Cancel = true;
            return;
        }
        var column = e.Column.Header?.ToString() ?? "";
        if (row.IsSystemHeader)
        {
            e.Cancel = true;
            return;
        }
        var locked = MaterialsLocked;
        switch (column)
        {
            case "Ед.":
            case "Кол-во":
                e.Cancel = !MaterialsEditPolicy.CellAllowed(column, row.IsSub, locked, row.IsGroup);
                if (e.Cancel) SetStatus(locked ? "Смета подписана и заблокирована." :
                    "Раскройте группу и измените количество нужной позиции.", true);
                return;
            case "Наименование":
                if (row.IsSub) { e.Cancel = true; return; }
                if (locked)
                {
                    SetStatus("Смета подписана и заблокирована. Опечатку в названии — во вкладке «Смета»: «Исправить опечатку» на зелёной полосе", true);
                    e.Cancel = true;
                }
                return;
            case "Цена клиенту":
                if (row.IsSub) { e.Cancel = true; return; }
                if (locked)
                {
                    SetStatus("Смета подписана и заблокирована: цену клиенту здесь не поменять. Закуп вписывать можно", true);
                    e.Cancel = true;
                }
                return;
            case "Наценка, %":
                if (row.IsSub) { e.Cancel = true; return; }
                if (locked)
                {
                    SetStatus("Смета подписана и заблокирована: цену клиенту здесь не поменять. Закуп вписывать можно", true);
                    e.Cancel = true;
                }
                return;
            case "Факт по счёту":
                if (locked)
                {
                    SetStatus("Подписанный документ: факт по счёту недоступен для изменения.", true);
                    e.Cancel = true;
                }
                return;
        }
    }

    private ScopedMaterialsEditor? CaptureMaterialsEdit(MaterialsRow scopedRow,DataGridColumn column,string field,SqlWriteFeedCursor cursor,
        string nonce,long[] ids,MaterialsGroupPriceProbe? groupPrice)
    {
        var financialRootOffer=MaterialsFinancialRootOperand(scopedRow,field,cursor);
        var repeatQuantity=_scopedCellBurst is {} pending ? RepeatMaterialQuantity(pending,scopedRow,field) : null;
        if(groupPrice?.UsesPrivateOperands==true && groupPrice.Originals is null ||
            groupPrice?.Key?.Mode==SqlCostGroupMode.SupplierSame && groupPrice.SupplierMembers is null)return null;
        // Company and an existing group lane already passed the strict
        // group availability check in ScopedMaterialsTargets. The first
        // ordinary group must prove the same typed route explicitly.
        var groupHandoff=field is ("price" or "purchase_price") &&
            (groupPrice?.Available==true || scopedRow.IsGroup && MaterialsGroupPriceAvailable(scopedRow,field)) ||
            field=="qty" && groupPrice is {Available:true,CompanyPhysicalCell:not null,StandaloneCompanyPhysical:false} &&
            CompanyMaterialsGroupQuantityCandidate(scopedRow,field);
        var priorGroup=groupHandoff && groupPrice?.Key is {} groupKey && _scopedCellBurst?.GroupLane is {Mode:"materials"} groupLane
            ? groupLane.Reservations.LastOrDefault(r=>r.Key==groupKey && ReferenceEquals(r.Row,scopedRow) &&
                r.Field==field && r.MemberIds.SequenceEqual(ids) && r.OrderedMaterialRate) : null;
        return new(scopedRow, column, field, _scopedMaterialsCells, cursor, nonce, _contractId,
            ids.ToArray(), ScopedMaterialsInput(scopedRow, field), _scopedMaterialsSupplier, _scopedMaterialsInvoiceFact,
            _materialsFeedVisit, _materialsData!, ScopedMaterialsFinancialSale(scopedRow, field, cursor),
            field=="purchase_price" && financialRootOffer is not null ? null : ScopedMaterialsFinancialPlan(scopedRow, field, cursor),
            MaterialsCostTabIdentity(scopedRow, field, cursor) ?? MaterialsEstimateLabel(scopedRow,field,cursor))
        { IsComplexGroup = scopedRow.IsGroup || groupHandoff, RecoveryLabel = scopedRow.Name, ParentCursor = _scopedCursor,
            Observed = _materialsFeedObserved, Connection = _sqlConnectionString, Session = _scopedSession,
            GroupPriceHandoff=groupHandoff,GroupDisplayOrder=groupHandoff?scopedRow.MemberIds.ToArray():null,
            GroupSingletonSource=groupHandoff && !scopedRow.IsGroup?scopedRow.Source:null,
            GroupSelector=groupPrice?.Key,GroupSupplierMembers=groupPrice?.SupplierMembers,
            GroupPhysicalScalar=groupPrice?.PhysicalCell is not null,GroupPhysicalFact=groupPrice?.PhysicalFact,
            GroupCompanyPhysicalCell=groupPrice?.CompanyPhysicalCell,GroupStandaloneCompanyPhysical=groupPrice?.StandaloneCompanyPhysical==true,
            GroupFinancialBasis=groupPrice?.Financial,GroupOriginals=groupPrice?.Originals,
            CompanyQuantityBasis = ScopedMaterialsCompanyQuantityBasis(scopedRow, field, cursor),
            LinkedQuantity = CaptureMaterialsLinkedQuantity(scopedRow,field,cursor),
            CostCurrentQuantity = CostCurrentMaterialsQuantity(scopedRow,field,cursor),
            FinancialRoot = financialRootOffer, RepeatQuantity=repeatQuantity,
            NativeLiteral = priorGroup is not null ? CostGroupMaterialEditorLiteral(field,priorGroup.Input) :
                groupHandoff && groupPrice?.FormulaEditorText is {} groupFormula ? groupFormula :
                repeatQuantity?.ProjectedNumber?.InputText ?? PreviousFinancialRootField(financialRootOffer?.Previous,field)?.Input ??
                (financialRootOffer is {} rootRate ? field switch
                {
                    "price"=>SqlScopedNumericCell.DisplayEvidence(rootRate.Original.Sale.Price,rootRate.Original.Sale.FormulaEvidence),
                    "purchase_price"=>SqlScopedNumericCell.DisplayEvidence(rootRate.Original.Plan.Price,rootRate.Original.Plan.FormulaEvidence),
                    _=>null
                } : null),
            DiscountNote = MaterialNoteAfterDiscount(scopedRow,field), OpenedSale = field=="cost_note" ? scopedRow.LinkedSaleSource : null };
    }

    // Read only the original from the route that has already admitted this
    // physical retail editor. Never borrow a rounded price from the view or
    // a different supplier/financial row, and never reserve a new writer here.
    private ScopedFormulaOriginal? MaterialRetailEditorOriginal(ScopedMaterialsEditor edit)
    {
        var row=edit.Row;
        if(edit.Field!="price" || edit.GroupPriceHandoff || !OrdinaryEstimateMoneyOwner ||
            edit.Ids is not [var id] || row.PositionId!=id ||
            row is not {IsGroup:false,IsSub:false,IsSystemHeader:false,
                Source:{ParentId:null,Work:false} source} ||
            !ReferenceEquals(source,_materialsById.GetValueOrDefault(id)) || row.PriceRaw!=MaterialsSaleInput(source) ||
            edit.Visit!=_materialsFeedVisit || edit.Contract!=_contractId || edit.Nonce!=_scopedReadNonce ||
            !ReferenceEquals(edit.Cursor,_scopedMaterialsCursor) || !ReferenceEquals(edit.Snapshot,_materialsData) ||
            !ReferenceEquals(edit.Originals,_scopedMaterialsCells) ||
            !ReferenceEquals(edit.InvoiceFactBasis,_scopedMaterialsInvoiceFact))return null;
        // A legacy m² parent is not an independent literal root: its
        // existing derived-financial sale admission owns the exact raw editor
        // evidence (including every component dependency). Reuse it without
        // admitting a component's own client price or moving any calculation.
        if(row.HasChildren || source.IsAreaSummary)
        {
            if(edit.FinancialSale is {} area && ReferenceEquals(area,ScopedMaterialsFinancialSale(row,"price",edit.Cursor)) &&
                SqlFinancialGraphCommand.TryGetEditorEvidence(area.Original,id,"price",out var areaRaw,out var areaFormula))
                return new(area,areaRaw,areaFormula);
            return null;
        }
        if(edit.FinancialRoot is {} root)
        {
            if(MaterialsFinancialRootOperand(row,"price",edit.Cursor) is not {} current ||
                !ReferenceEquals(root.Financial,current.Financial) || !ReferenceEquals(root.Original,current.Original) ||
                !ReferenceEquals(root.Snapshot,current.Snapshot) || !ReferenceEquals(root.Previous,current.Previous) ||
                !TryFinancialRootProjection(root.Financial,id,"price",out var value,out var map,out var latest) ||
                !ReferenceEquals(latest,root.Previous))return null;
            return new((object?)latest??root.Original,value,SqlFormulaKeyEvidence.Read(map,"price"));
        }
        if(source.NativeProcurementId is >0 && ScopedExistingMaterialsPrice(row,"price",edit.Cursor) is {} buy)
            return new(buy.Cell,buy.Cell.Value,buy.Cell.FormulaEvidence);
        if(edit.FinancialSale is {} graph && ReferenceEquals(graph,ScopedMaterialsFinancialSale(row,"price",edit.Cursor)) &&
            SqlFinancialGraphCommand.TryGetEditorEvidence(graph.Original,id,"price",out var raw,out var key))
            return new(graph,raw,key);
        if(edit.Originals?.Numbers.GetValueOrDefault((id,"price")) is {} cell &&
            cell.Field==SqlPositionNumericField.SalePrice && cell.ContractId==_contractId &&
            cell.Identity.ProtocolEpoch==edit.Cursor.ProtocolEpoch && cell.Identity.SystemId==source.SystemId &&
            _scopedCells?.Numbers.GetValueOrDefault((id,"price")) is {} parent &&
            SqlPlainPositionRead.SameIdentity(cell.Identity,parent.Identity) && cell.Value.Equals(parent.Value) &&
            cell.FormulaEvidence.Equals(parent.FormulaEvidence))
            return new(cell,cell.Value,cell.FormulaEvidence);
        return null;
    }

    private void MaterialsGrid_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (PrepareHistoryInput(MaterialsGrid,e)) return;
        if(PrepareDeferredMaterialsDraft(sender,e))return;
        var captured=_scopedMaterialsEditor;
        if (e.Column.Header?.ToString() == "Поставщик")
        {
            if (_scopedReadNonce is null)
            {
                var supplierNames = _materialsById.Values.Select(p => p.Supplier).ToArray();
                SupplierCompletion.AttachDeferredNames(e.EditingElement, supplierNames, 32, CancellationToken.None, _sqlConnectionString);
            }
            else if (_scopedMaterialsSupplier is { } basis)
            {
                var supplierNames = basis.Directory?.Select(s => s.Name).ToArray() ?? [];
                SupplierCompletion.AttachDeferredNames(e.EditingElement, supplierNames, 32, CancellationToken.None);
            }
        }
        if (sender is DataGrid grid) GridEditInteraction.FocusTextEditor(grid,e,
            trackAcceptedEditor:captured is {Field:"name" or "unit"} && _scopedReadNonce is not null);
        // An inline editor may still fall back to its standalone writer.
        // Pin the original now; a later native event must not borrow a newer input.
        _materialsEditorOrigins.Remember(captured is not null && TracksMaterialsEditor(captured)?captured:null,captured?.Row,captured?.Column,e);
        if(captured is not null && ReferenceEquals(captured,_scopedMaterialsEditor) &&
            ReferenceEquals(captured.Row,e.Row.Item) && ReferenceEquals(captured.Column,e.Column) &&
            MaterialRetailEditorOriginal(captured) is {} sale && GridEditInteraction.FindTextEditor(e.EditingElement) is {} saleBox)
        {
            captured.NativeRetailOriginal=sale;
            captured.NativeLiteral=sale.InputText; // pin before SetCurrentValue/selection callbacks
            captured.PreserveUntouchedRetail=e.EditingEventArgs is not System.Windows.Input.TextCompositionEventArgs;
            OpenNativeNumericEditor(e,saleBox,sale.InputText,()=>ReferenceEquals(captured,_scopedMaterialsEditor) &&
                ReferenceEquals(captured.Cursor,_scopedMaterialsCursor) && captured.Visit==_materialsFeedVisit &&
                captured.Nonce==_scopedReadNonce && ReferenceEquals(captured.Row,e.Row.Item));
            return;
        }
        if(_scopedMaterialsEditor is {NativeLiteral:{} repeatText} repeat &&
            (repeat.FinancialRoot is not null || repeat.RepeatQuantity is not null || repeat.GroupPriceHandoff) &&
            ReferenceEquals(repeat.Row,e.Row.Item) && ReferenceEquals(repeat.Column,e.Column))
        {
            OpenFinancialRootRepeatLiteral(e,repeatText);
            return;
        }
        if (_scopedMaterialsEditor is { Field:"price" or "qty", Ids:[var id] } edit &&
            ReferenceEquals(edit.Row,e.Row.Item) && ReferenceEquals(edit.Column,e.Column) &&
            edit.Row is { IsGroup:false, IsSub:false, HasChildren:false,
                Source:{ParentId:null, Work:false, IsAreaSummary:false, Fact:null, NativeProcurementId:null} source } &&
            id==source.Id && ReferenceEquals(edit.Snapshot,_materialsData) &&
            ReferenceEquals(edit.Cursor,_scopedMaterialsCursor) && ReferenceEquals(edit.Originals,_scopedMaterialsCells))
        {
            var companyBasis=edit.Field=="qty" ? edit.CompanyQuantityBasis : edit.FinancialSale;
            if(companyBasis is null || ReferenceEquals(companyBasis,_scopedMaterialsFinancial))
                OpenCostLiteral(e,edit.Originals,edit.Cursor,id,source.SystemId,
                    edit.Field=="qty" ? SqlPositionNumericField.Quantity : SqlPositionNumericField.SalePrice,
                    edit.Input,Money.EditorText,text=>edit.NativeLiteral=text,companyBasis);
        }
    }

    // Текстовые блоки плитки «Транспорт» живут внутри ControlTemplate кнопки.
    private TextBlock? MatTileTransCaption;
    private TextBlock? MatTileTransValue;

    private void MaterialsGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        using var inputTiming = GridEditInteraction.MeasureCellCommit(sender, e);
        if(sender is DataGrid accepted && GridEditInteraction.TryFinishAcceptedCellEdit(accepted,e))return;
        if (EndHistoryInput(MaterialsGrid,e)) return;
        if(EndDeferredMaterialsDraft(sender,e))
        {
            if(sender is DataGrid borrowedGrid)
            {
                var borrowedVisit=_materialsFeedVisit;var borrowedRows=borrowedGrid.ItemsSource;
                GridEditInteraction.FinishRowAfterCellEdit(borrowedGrid,e,System.Windows.Threading.DispatcherPriority.Loaded,
                    ()=>!_detached&&borrowedVisit==_materialsFeedVisit&&ReferenceEquals(borrowedGrid,MaterialsGrid)&&ReferenceEquals(borrowedRows,borrowedGrid.ItemsSource),
                    FlushMaterialsCellFilter);
            }
            return;
        }
        var endingEditor=GridEditInteraction.FindTextEditor(e.EditingElement);
        var exactOrigin=_materialsEditorOrigins.Original(e,endingEditor);
        if(exactOrigin is null && _materialsEditorOrigins.Contains(endingEditor)){e.Cancel=true;return;}
        var grid=sender as DataGrid;var visit=_materialsFeedVisit;var source=grid?.ItemsSource;
        void FinishRow()
        {
            if(grid is null || visit!=_materialsFeedVisit || !ReferenceEquals(source,grid.ItemsSource))return;
            GridEditInteraction.FinishRowAfterCellEdit(grid, e, System.Windows.Threading.DispatcherPriority.Loaded,
                () => !_detached && visit == _materialsFeedVisit && ReferenceEquals(grid, MaterialsGrid),
                FlushMaterialsCellFilter);
        }
        try { EndMaterialsCellEdit(sender,e,endingEditor,exactOrigin); }
        finally
        {
            // Capture the real resolved editor generation, including an unchanged
            // number. This is native UI completion, not a SQL acknowledgement.
            FinishRow();
        }
    }

    private void EndMaterialsCellEdit(object? sender,DataGridCellEditEndingEventArgs e,TextBox? endingEditor,ScopedMaterialsEditor? exactOrigin)
    {
        var active=_scopedMaterialsEditor;
        var scoped=exactOrigin??(active is not null && ReferenceEquals(active.Column,e.Column) &&
            (ReferenceEquals(active.Row,e.Row.Item) || ReferenceEquals(active.SupplierNote?.Visual,e.Row.Item))?active:null);
        var purchase=_addressedMaterialsPurchase is {} addressed && ReferenceEquals(addressed.Row,e.Row.Item) &&
            ReferenceEquals(addressed.Column,e.Column)?addressed:null;
        void ClearEdit()
        {
            if(scoped is not null && ReferenceEquals(scoped,_scopedMaterialsEditor))_scopedMaterialsEditor=null;
            if(purchase is not null && ReferenceEquals(purchase,_addressedMaterialsPurchase))_addressedMaterialsPurchase=null;
        }
        void ResolveNativeEditor(string raw)
        {
            e.Cancel=false;
            if(sender is DataGrid ownerGrid && ReferenceEquals(ownerGrid,MaterialsGrid) && endingEditor?.Text==raw &&
                (exactOrigin is not null ? MaterialsEditorRecoveryOwner(exactOrigin) &&
                     ReferenceEquals(_materialsEditorOrigins.Original(e,endingEditor),exactOrigin) :
                 scoped is not null && ReferenceEquals(scoped,_scopedMaterialsEditor) &&
                    scoped.Nonce==_scopedReadNonce && scoped.Contract==_contractId && scoped.Visit==_materialsFeedVisit &&
                    scoped.Connection==_sqlConnectionString && scoped.Session==_scopedSession &&
                    ReferenceEquals(scoped.Cursor,_scopedMaterialsCursor) && ReferenceEquals(scoped.Snapshot,_materialsData) &&
                    ReferenceEquals(scoped.Originals,_scopedMaterialsCells) ||
                 purchase is not null && ReferenceEquals(purchase,_addressedMaterialsPurchase)))
            {
                try { GridEditInteraction.MarkAcceptedCellEdit(ownerGrid,e); }
                catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            }
        }
        if (e.EditAction != DataGridEditAction.Commit)
        {
            if (scoped?.SupplierNote is {} offeredNote && ReferenceEquals(offeredNote.Visual,e.Row.Item) &&
                ReferenceEquals(scoped.Column,e.Column) && (_cancelingEditorTabSource is not null || !offeredNote.Owner()) &&
                endingEditor is {} draft)
                RecoverSupplierNote(scoped,draft.Text);
            if(exactOrigin is not null && endingEditor is not null && !ReferenceEquals(exactOrigin,active))
            {
                if(!FinishRetiredMaterialsEditor(exactOrigin,endingEditor.Text)){e.Cancel=true;return;}
            }
            else if (scoped is { IsComplexGroup: true, HandedOffInput:null } &&
                (exactOrigin is null || MaterialsEditorRecoveryOwner(exactOrigin)) && e.Row.Item is MaterialsRow retired &&
                endingEditor is { } retained)
                PreserveRetiredMaterialsGroupDraft(scoped, retired, e.Column, retained.Text);
            ClearEdit();
            return;
        }
        if(exactOrigin is not null && endingEditor is not null &&
            (!ReferenceEquals(exactOrigin,active) || exactOrigin.HandedOffInput is not null))
        {
            var raw=endingEditor.Text;
            if(!FinishRetiredMaterialsEditor(exactOrigin,raw)){e.Cancel=true;return;}
            // A standalone formula can also have handed off, but only the
            // common group reservation installed a native accepted ticket.
            // If its raw input changed, recovery owns the new exact value.
            if((!exactOrigin.GroupPriceHandoff || exactOrigin.GroupReservationAccepted || exactOrigin.HandedOffInput!=raw) &&
                (!TracksMaterialsTextEditor(exactOrigin) || exactOrigin.NativeTextResolved ||
                    exactOrigin.HandedOffInput is null && MaterialsEditorUnchanged(exactOrigin,raw)))ResolveNativeEditor(raw);
            else e.Cancel=false;
            ClearEdit();
            return;
        }
        if (scoped?.SupplierNote is {} offered)
        {
            if (!ReferenceEquals(offered.Visual,e.Row.Item) || !ReferenceEquals(scoped.Column,e.Column) ||
                endingEditor is not {} noteBox) { e.Cancel=true;return; }
            e.Cancel=!SubmitSupplierNote(scoped,offered,noteBox.Text);
            if(!e.Cancel)ClearEdit();
            return;
        }
        var purchaseRaw=endingEditor?.Text;
        if (purchase is not null && EndCostPurchase(purchase,e) is bool submitted)
        {
            e.Cancel = !submitted;
            if (submitted)
            {
                if(purchaseRaw is not null)ResolveNativeEditor(purchaseRaw);
                ClearEdit();
            }
            return;
        }
        if (active is not null || _scopedReadNonce is not null || _addressedMaterialsPurchase is not null)
        {
            if(scoped is null || e.Row.Item is not MaterialsRow scopedRow || endingEditor is null)
            {e.Cancel=true;return;}
            var raw=endingEditor.Text;
            var reserved=false;
            void GroupReserved()
            {
                reserved=true;
                scoped.GroupReservationAccepted=true;
                scoped.HandedOffInput=raw;
                ResolveNativeEditor(raw);
                ClearEdit();
            }
            void ScalarReserved()
            {
                reserved=true;
                if(TracksMaterialsTextEditor(scoped))scoped.NativeTextResolved=true;
                if(exactOrigin is not null)exactOrigin.HandedOffInput=raw;
                // Actual scalar reservation, not an offer. Stamp the exact
                // raw editor before synchronous preview notifications reenter.
                ResolveNativeEditor(raw);
                ClearEdit();
            }
            Action? onReserved=scoped.GroupPriceHandoff && ReferenceEquals(scoped,exactOrigin) && MaterialsEditorRecoveryOwner(scoped)?GroupReserved:
                ReferenceEquals(scoped,active) && (TracksMaterialsEditor(scoped) && !scoped.GroupPriceHandoff ||
                    _doc.CompanyId is >0 && scoped.Field=="supplier")?ScalarReserved:null;
            e.Cancel=!TrySubmitScopedMaterialsCell(scoped,scopedRow,e.Column,raw,onReserved) && !reserved;
            if(e.Cancel && exactOrigin is {GroupPriceHandoff:true})
            {
                if(((!ReferenceEquals(exactOrigin,_scopedMaterialsEditor) || !MaterialsGroupEditorCurrent(exactOrigin)) &&
                    FinishRetiredMaterialsEditor(exactOrigin,raw)) ||
                    (ReferenceEquals(exactOrigin,_scopedMaterialsEditor) && PreserveSettledMaterialsGroupDraft(exactOrigin,raw)))ResolveNativeEditor(raw);
            }
            else if(e.Cancel && ReferenceEquals(exactOrigin,scoped) && _materialsMode=="same" &&
                scoped.Field is ("name" or "unit") && MaterialsEditorRecoveryOwner(scoped) &&
                MaterialsEditPolicy.Validate(e.Column.Header?.ToString()??"",raw) is {Handled:true,Allowed:true} &&
                SqlServerDatabase.ValidateCellInput(scoped.Field,raw,out _,out _,out _) is null &&
                PreserveComplexCostDraft(scoped.Ids,scoped.Field,raw,scoped.RecoveryLabel,scoped.RecoveredDraft,
                    value=>scoped.RecoveredDraft=value,"Правка не отправлена: изменился состав группы или очередь сохранения."))
            {
                // A valid draft must not keep the previous receipt waiting for
                // a readback that would itself be required to retry this edit.
                StartupTrace.LiveMark("live_ui_materials_same_label_draft_recovered");
                scoped.NativeTextResolved=true;
                ResolveNativeEditor(raw);
                SetStatus("Ввод не отправлен. Значение сохранено в «Несохранённых правках».",true);
            }
            else if (e.Cancel && scoped is { IsComplexGroup: true } &&
                PreserveRetiredMaterialsGroupDraft(scoped, scopedRow, e.Column, raw))
                SetStatus("Группа изменилась. Ввод сохранён в «Несохранённых правках».", true);
            // WPF keeps the same editor alive after a canceled commit. Keep
            // its original intent context too, so correction of invalid input
            // needs no new baseline. A stale context still fails every guard.
            if (!e.Cancel)
            {
                if(exactOrigin is not null && exactOrigin.RecoveredDraft!=raw)exactOrigin.HandedOffInput=raw;
                // A proven unchanged input or successful standalone handoff
                // also closes its native editor, without inventing a FIFO ticket.
                if(!scoped.GroupPriceHandoff && TracksMaterialsEditor(scoped) &&
                    (!TracksMaterialsTextEditor(scoped) || scoped.NativeTextResolved))
                {
                    var nativeText=endingEditor.Text;
                    if(exactOrigin is not null && nativeText!=raw &&
                        ReferenceEquals(_materialsEditorOrigins.Original(e,endingEditor),exactOrigin))
                    {
                        // The old input was already handed off. Retain a different
                        // raw value from the exact same editor, never submit it twice.
                        if(!FinishRetiredMaterialsEditor(exactOrigin,nativeText)){e.Cancel=true;return;}
                        ResolveNativeEditor(nativeText);
                    }
                    else ResolveNativeEditor(raw);
                }
                ClearEdit();
            }
            return;
        }
        if (!MaterialsCellReady) { e.Cancel = true; return; }
        if (e.Row.Item is not MaterialsRow row) return;
        if (row.IsSystemHeader) { e.Cancel = true; return; }
        var editor = endingEditor;
        if (editor is null) return;
        var column = e.Column.Header?.ToString() ?? "";
        var text = editor.Text;
        if (!MaterialsEditPolicy.CellAllowed(column, row.IsSub, MaterialsLocked, row.IsGroup))
        {
            SetStatus("Редактирование недоступно: проверьте блокировку сметы.", true);
            e.Cancel = true;
            return;
        }
        // Opening and leaving an unchanged cell is not a write (including mixed groups).
        if (text == (column switch
        {
            "Наименование" => row.Name,
            "Ед." => row.Unit,
            "Кол-во" => row.QtyRaw,
            "Цена клиенту" => row.PriceRaw,
            "Закуп за ед." => row.CostRaw,
            "Наценка, %" => row.MarkupRaw,
            "Факт по счёту" => row.FactRaw,
            "Поставщик" => row.Supplier,
            "Пометки" => row.NoteText,
            _ => null
        })) return;
        var ids = row.IsGroup && row.MemberIds.Length > 0
            ? row.MemberIds.ToList()
            : row.PositionId > 0 ? new List<long> { row.PositionId } : new List<long>();
        if (ids.Count == 0 || ids.Distinct().Count() != ids.Count ||
            ids.Any(id => id <= 0 || !_materialsById.ContainsKey(id)) ||
            MaterialsGrid?.Items.Contains(row) != true) { e.Cancel = true; return; }

        var validation = MaterialsEditPolicy.Validate(column, text);
        if (!validation.Handled) return;
        if (!validation.Allowed)
        {
            if (validation.Error is { } error) SetStatus(error, true);
            e.Cancel = true;
            return;
        }
        _ = MaterialsCommitAsync(column, row, ids, text);
    }

    private void MaterialsRefreshExplicitFilter()
    {
        if (MaterialsGrid is null || _materialsUpdatingSystemFilter) return;
        // This entry also handles explicit disclosure toggles, not just the
        // scalar filter options. Do not mount an empty native table over a
        // retired display loan while its real readback is still pending.
        if (ReprojectAcceptedColdTarget("materials", changedOnly: false) && _materialsData is null && !_materialsLoading) return;
        if (DeferColdMaterialsFilter()) return;
        HideMaterialsOpeningViewport(_materialsLoadVersion);
        if (_materialsBuilt.Count >= BackgroundSearchRowThreshold &&
            !_materialsViewProjection.IsPending && !_materialsProjection.IsPending &&
            !string.IsNullOrWhiteSpace(_materialsRevision) && _materialsRevision == _serverRevision &&
            CanPrepareCostViewInBackground("materials", _materialsLoading, _materialsBusy, HasGridEdit(MaterialsGrid)))
        {
            _materialsSearchDirty = true;
            RequestMaterialsSearchProjection(explicitView: true);
            return;
        }
        // Small and optimistic views still filter synchronously, but replacing
        // their rows must wait for the grid's open edit transaction to end.
        MaterialsApplyViewFilter(deferWhileEditing: true);
    }

    private void MaterialsFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton)
            MaterialsRefreshExplicitFilter();
    }

    private void MaterialsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ReprojectAcceptedColdTarget("materials")) return;
        if (DeferColdMaterialsFilter()) return;
        HideMaterialsOpeningViewport(_materialsLoadVersion);
        if (_materialsData is null || _detached) return;
        CancelMaterialsSearchProjection();
        _materialsSearchDirty = true;
        _materialsSearchDisclosure.UpdateQuery(MaterialsSearch.Text);
        if (_visibleEstimateMode != "materials") return;
        _materialsSearchDebounce ??= GridSearchDebounce.Create(
            RequestMaterialsSearchProjection,
            () => !_detached && _visibleEstimateMode == "materials",
            () => _materialsLoading || _materialsBusy || _materialsViewProjection.IsPending || HasGridEdit(MaterialsGrid));
        _materialsSearchDebounce.Schedule(MaterialsSearch.Text);
    }

    private void MaterialsSystemFilter_Changed(object sender, SelectionChangedEventArgs e) =>
        MaterialsRefreshExplicitFilter();

    private void MaterialsResetView_Click(object sender, RoutedEventArgs e) =>
        MaterialsSetView("kp", "kp");

    private void MaterialsSetView(string mode, string sort)
    {
        if (_detached) return;
        if (_materialsBusy)
        {
            if(!HasGridEdit(MaterialsGrid))DeferPendingMaterialsView(mode,sort);
            return;
        }
        if (_materialsLoading)
        {
            var priorChoice=_checkedMaterialsOpening?.Choice;
            ChooseColdMaterialsView(mode,sort);
            if(!ReferenceEquals(priorChoice,_checkedMaterialsOpening?.Choice))_deferredMaterialsView=null;
            else if(!HasGridEdit(MaterialsGrid))DeferPendingMaterialsView(mode,sort);
            return;
        }
        if (_materialsData is null)
        {
            if (CanChangeAcceptedColdView("materials"))
            {
                _deferredMaterialsView=null;
                _materialsOrder.Reset();
                ++_materialsOrderVersion;
                _materialsMode=mode; _materialsSort=sort;
                ReprojectAcceptedColdTarget("materials");
            }
            return;
        }
        if (MaterialsGrid is { } grid && HasGridEdit(grid))
        {
            SetStatus("Завершите редактирование ячейки перед изменением вида.", true);
            return;
        }
        if(DeferPendingMaterialsView(mode,sort))return;
        _deferredMaterialsView=null; // a newer explicit view supersedes any deferred choice
        // A view change is allowed during a legacy FIFO save (existing behavior).
        // Keep that path synchronous until it can safely follow newer previews.
        if (_costTabSavingMode == "materials" || _materialsProjection.IsPending)
        {
            CancelMaterialsViewProjection();
            _materialsOrder.Reset();
            ++_materialsOrderVersion;
            _materialsMode = mode;
            _materialsSort = sort;
            MaterialsRebuild(preserveRows: true);
            return;
        }
        // Explicit choice resets frozen keys, but only in a detached order.
        // Do not change the live mode until the requested result is accepted.
        _ = RequestMaterialsViewProjectionAsync(mode, sort);
    }

    private void MaterialsGrouping_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var modes = new (string Key, string Title)[]
        {
            ("kp", "Как в КП (по системам)"),
            ("same", "Одинаковые вместе"),
            ("sup", "По поставщику"),
            ("sup_same", "По поставщику, одинаковые вместе — для заявки"),
        };
        var contract = _contractId;
        GridSortMenu.ShowGrouping(button, modes, _materialsMode,
            () => !_detached && _contractId == contract && _visibleEstimateMode == "materials",
            key => MaterialsSetView(key, LatestMaterialsViewChoice().Sort),
            () => MaterialsSetView("kp", "kp"),
            () => MaterialsSetNestedExpanded(false),
            () => MaterialsSetNestedExpanded(true));
    }

    private void MaterialsSorting_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var sorts = new (string Key, string Title)[]
        {
            ("kp", "Как в КП"),
            ("name", "По названию"),
            ("cost_up", "По закупу — дешёвые сверху"),
            ("cost_down", "По закупу — дорогие сверху"),
            ("costsum", "По сумме закупа"),
            ("markup", "По наценке"),
            ("color", "По цвету — цветные сверху"),
        };
        var contract = _contractId;
        GridSortMenu.Show(button, sorts, _materialsSort, "kp",
            () => !_detached && _contractId == contract && _visibleEstimateMode == "materials",
            key => MaterialsSetView(LatestMaterialsViewChoice().Mode, key), frozenOrder: true);
    }

    private void MaterialsColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var selection = GridSelectionScope.Rows(MaterialsGrid).OfType<MaterialsRow>().ToArray();
        var ids = MaterialsColorIds(selection);
        var originalPalette = _scopedMaterialsPalette;
        bool Ready() => _scopedReadNonce is null ? MaterialsCellReady :
            ReferenceEquals(originalPalette, _scopedMaterialsPalette) && MaterialsColorSelectionReady(ids);
        if (!Ready())
        {
            if (_scopedReadNonce is not null) SetStatus("Цвет недоступен: проверьте выделение и исходные значения S-01.", true);
            return;
        }
        if (ids.Length == 0)
        {
            SetStatus("Выделите строки для изменения цвета.", true);
            return;
        }
        var revision = _materialsRevision;
        var contractId = _contractId;
        var connection = _sqlConnectionString;
        var originalCells = _scopedMaterialsCells;
        bool CanExecute() => Ready() && (_scopedReadNonce is null || ReferenceEquals(originalCells, _scopedMaterialsCells)) &&
            !_detached && contractId == _contractId &&
            connection == _sqlConnectionString && revision == _materialsRevision &&
            ContextMenuTarget.MenuScopeCurrent<MaterialsRow>(MaterialsGrid, selection, null) &&
            MaterialsColorIds().SequenceEqual(ids);
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        FillMaterialsColorItems(menu.Items, CanExecute);
        menu.IsOpen = true;
    }

    /// <summary>
    /// ПКМ по «Материалам» — те же пять действий, что в эталоне (cost_view._menu): команды
    /// тулбара, поставщик для выделенных и подменю «Цвет строки». Без выделения меню нет.
    /// </summary>
    private void MaterialsGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var cell = ContextMenuTarget.TargetCell(MaterialsGrid, e);
        var hit = ContextMenuTarget.SelectCellRow<MaterialsRow>(MaterialsGrid, e, cell);
        if (hit is null || _scopedReadNonce is null && !MaterialsSnapshotReady)
        {
            e.Handled = true;
            return;
        }
        var scoped = _scopedReadNonce is not null;
        // All row-based offers below belong to this same exact selection.
        // Only a column-specific clear needs its own cell rectangle.
        var selection = GridSelectionScope.Rows(MaterialsGrid).OfType<MaterialsRow>().ToArray();
        var supplierIds = scoped ? MaterialsEditPolicy.ClearIds("supplier", selection.Select(SelectionRow)) : [];
        var ids = MaterialsSelectedIds(selection);
        var clearField = cell.IsValid ? MaterialsClearField(cell.Column?.Header?.ToString()) : null;
        var clearIds = clearField is null ? Array.Empty<long>() : MaterialsClearIds(clearField.Value.Field, cell.Column);
        var colorIds = MaterialsColorIds(selection,ids);
        var originalPalette = _scopedMaterialsPalette;
        if (scoped)
        {
            if (clearField is not { } scopedClear || cell.Column is not { } clearColumn ||
                scopedClear.Field is not ("price" or "purchase_price" or "cost_note" or "supplier" or "cost_price") ||
                ScopedMaterialsSelection(scopedClear.Field, clearIds, clearColumn) is null)
                clearIds = [];
            if (!MaterialsColorSelectionReady(colorIds)) colorIds = [];
        }
        // Request is document-wide; a selected component can suggest its supplier
        // without becoming part of the workbook or a procurement write target.
        var componentRequest = selection is [var selected] && ReferenceEquals(hit, selected) &&
            selected is { IsSub: true, IsGroup: false, IsSystemHeader: false, Supplier.Length: > 0,
                Source.NativeProcurementId: > 0 };
        var scopedRequest = scoped && (ids.Count > 0 || componentRequest) && ScopedMaterialsRequestReady;
        var scopedMarkup = scoped && ScopedMaterialsMarkupSelection(selection,ids) is not null;
        var scopedCatalog = scoped && CatalogFillReady;
        var markupView = scopedMarkup ? CaptureMaterialsMarkupView() : null;
        var supplierSelection = scoped ? ScopedMaterialsSupplierActionSelection(supplierIds) : null;
        var scopedSupplier = supplierSelection is not null;
        var supplierClearOnly = supplierSelection is not null && _scopedMaterialsSupplier is { } menuSupplierBasis &&
            ScopedMaterialsSupplierClearOnly(menuSupplierBasis, supplierIds) &&
            !ScopedMaterialsOrdinaryComponentBatch(menuSupplierBasis, supplierIds, supplierSelection);
        var supplierCurrent = scopedSupplier || scoped && clearField?.Field == "supplier"
            ? CaptureScopedMaterialsSupplierContext() : null;
        if ((scoped || ids.Count == 0) && clearIds.Length == 0 && colorIds.Length == 0 && !scopedRequest && !scopedMarkup && !scopedSupplier && !scopedCatalog)
        {
            e.Handled = true;
            return;
        }
        var menu = new ContextMenu();
        var selectedIds = ids.OrderBy(id => id).ToArray();
        var contractId = _contractId;
        var revision = _materialsRevision;
        var connection = _sqlConnectionString;
        var originalCells = _scopedMaterialsCells;
        var priceMenuVisit = _materialsFeedVisit;
        var priceMenuSnapshot = _materialsData;
        var supplierBasis = _scopedMaterialsSupplier;
        var existingPlanMenu = clearField?.Field == "purchase_price" && clearIds is [var planId] &&
            _materialsById.TryGetValue(planId, out var planSource) && planSource.NativeProcurementId is > 0;
        var invoiceClearCurrent = scoped && (clearField?.Field == "cost_price" || existingPlanMenu)
            ? CaptureScopedMaterialsInvoiceClearContext() : null;
        bool CanExecute() => (scoped ? _scopedReadNonce is not null && ReferenceEquals(originalCells, _scopedMaterialsCells) &&
            ReferenceEquals(supplierBasis, _scopedMaterialsSupplier) :
            _scopedReadNonce is null && MaterialsSnapshotReady) && !_detached && contractId == _contractId && revision == _materialsRevision &&
            connection == _sqlConnectionString &&
            ContextMenuTarget.MenuScopeCurrent(MaterialsGrid, selection, hit) &&
            MaterialsSelectedIds().OrderBy(id => id).SequenceEqual(selectedIds);
        void Add(string header, RoutedEventHandler handler, string glyph, Func<bool>? extraGuard = null)
        {
            var item = ContextMenuIcons.Create(header, glyph);
            item.Click += (sender, args) =>
            {
                if (CanExecute() && extraGuard?.Invoke() != false) handler(sender, args);
                else SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
            };
            menu.Items.Add(item);
        }
        if (clearField is { } clear && clearIds.Length > 0 &&
            GridSelectionScope.ContainsCell(MaterialsGrid, cell))
        {
            var item = ContextMenuIcons.Create("Очистить " + clear.Label, "X",
                !MaterialsLocked || clear.Field is not ("price" or "cost_price"), "Backspace");
            item.Click += async (_, _) =>
            {
                if (CanExecute() && GridSelectionScope.ContainsCell(MaterialsGrid, cell) && MaterialsClearIds(clear.Field, cell.Column).SequenceEqual(clearIds) &&
                    (!scoped || clear.Field != "price" || priceMenuVisit == _materialsFeedVisit && ReferenceEquals(priceMenuSnapshot, _materialsData)) &&
                    (clear.Field != "supplier" || supplierCurrent?.Invoke() != false) &&
                    invoiceClearCurrent?.Invoke() != false)
                    await ClearMaterialsAsync(clear.Field, clear.Label, clearIds, revision, cell.Column);
                else SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
            };
            menu.Items.Add(item);
        }
        if (!scoped && ids.Count > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            Add("Наценка для выделенных…", MaterialsMarkup_Click, "List");
            Add("Подставить закуп из справочника (где пусто)", MaterialsCatalog_Click, "Book");
            Add(ids.Count > 1 ? $"Поставщик для выделенных… ({ids.Count})" : "Поставщик для выделенных…",
                MaterialsSupplier_Click, "Building");
            Add("Заявка поставщику…", MaterialsRequest_Click, "File");
        }
        else if (scopedMarkup || scopedRequest || scopedSupplier || scopedCatalog)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            if (scopedMarkup) Add("Наценка для выделенных…", MaterialsMarkup_Click, "List", markupView);
            if (scopedCatalog) Add("Подставить закуп из справочника (где пусто)", MaterialsCatalog_Click, "Book", () => CatalogFillReady);
            if (scopedSupplier) Add(supplierClearOnly ? "Очистить поставщика для выделенных…" :
                supplierIds.Length > 1 ? $"Назначить поставщика ({supplierIds.Length})…" : "Назначить поставщика…",
                MaterialsSupplier_Click, "Building", supplierCurrent);
            if (scopedRequest) Add(componentRequest ? "Заявка на обычные позиции поставщика…" : "Заявка поставщику…",
                componentRequest ? async (_, _) => await OpenScopedMaterialsRequestAsync(hit.Supplier, CanExecute)
                    : MaterialsRequest_Click, "File");
        }
        if (colorIds.Length > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            var colors = ContextMenuIcons.Create("Цвет строки", "Edit");
            FillMaterialsColorItems(colors.Items, () => CanExecute() && MaterialsColorIds().SequenceEqual(colorIds) &&
                (!scoped || ReferenceEquals(originalPalette, _scopedMaterialsPalette) && MaterialsColorSelectionReady(colorIds)));
            menu.Items.Add(colors);
        }
        ContextMenuTarget.OpenRowMenu(MaterialsGrid, e, menu);
    }

    private static (string Field, string Label)? MaterialsClearField(string? header) => header switch
    {
        "Цена клиенту" => ("price", "цену клиенту"),
        "Закуп за ед." => ("purchase_price", "закуп"),
        "Факт по счёту" => ("cost_price", "факт по счёту"),
        "Поставщик" => ("supplier", "поставщика"),
        "Пометки" => ("cost_note", "пометку"),
        _ => null
    };

    private long[] MaterialsClearIds(string field, DataGridColumn? column) => MaterialsEditPolicy.ClearIds(field,
        GridSelectionScope.Rows(MaterialsGrid, column).OfType<MaterialsRow>().Select(SelectionRow));

    private async void MaterialsGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key is not (Key.Back or Key.Delete) || Keyboard.Modifiers != ModifierKeys.None ||
            sender is not DataGrid grid || !ReferenceEquals(grid, MaterialsGrid) ||
            GridEditInteraction.IsEditorInput(e.OriginalSource as DependencyObject)) return;
        // Same exact focused/selected target as KP shortcuts and the three context menus.
        // Never clear a previously selected value from a header or active editor.
        var cell = ContextMenuTarget.KeyboardCell(grid);
        if (!cell.IsValid || cell.Column is not { } column) return;
        var field = MaterialsClearField(column.Header?.ToString());
        if (field is null) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        await ClearMaterialsAsync(field.Value.Field, field.Value.Label,
            MaterialsClearIds(field.Value.Field, column), _materialsRevision, column);
    }

    private Func<bool> CaptureScopedMaterialsInvoiceClearContext()
    {
        var current = CaptureScopedMaterialsSupplierContext();
        var basis = _scopedMaterialsInvoiceFact;
        var session = _scopedSession;
        return () => current() && basis is not null && ReferenceEquals(basis, _scopedMaterialsInvoiceFact) &&
            ReferenceEquals(basis.Cursor, _scopedMaterialsCursor) && session == _scopedSession;
    }

    private async Task ClearMaterialsAsync(string field, string label, long[] ids, string revision,
        DataGridColumn? column, Func<bool>? componentSupplierMenuCurrent = null)
    {
        var contractId = _contractId;
        var connectionString = _sqlConnectionString;
        if (_scopedReadNonce is not null)
        {
            if (field is not ("price" or "purchase_price" or "cost_note" or "supplier" or "cost_price") ||
                revision != _materialsRevision || !MaterialsClearIds(field, column).SequenceEqual(ids) ||
                componentSupplierMenuCurrent?.Invoke() == false ||
                ScopedMaterialsSelection(field, ids, column, supplierGroupCreation: componentSupplierMenuCurrent is not null) is not { } selection)
            {
                SetStatus("Очистка недоступна: проверьте выделение и исходные значения S-01.", true);
                return;
            }
            var originals = _scopedMaterialsCells;
            var supplierContextCurrent = field == "supplier" ? CaptureScopedMaterialsSupplierContext() : null;
            var independentComponentsClear = field == "supplier" && selection.Length == ids.Length &&
                selection.All(row => row is { IsSub: true, IsGroup: false, IsSystemHeader: false }) &&
                _scopedMaterialsSupplier is { } supplierBasis &&
                ScopedMaterialsIndependentComponentSelection(supplierBasis, ids);
            var existingPlanClear = ExistingMaterialsPlanClear(field, ids, selection);
            var invoiceContextCurrent = field == "cost_price" || existingPlanClear ? CaptureScopedMaterialsInvoiceClearContext() : null;
            // Confirmation pumps the dispatcher. Do not clear an identical-looking
            // selection from a later Materials visit or a replacement feed owner.
            var exactClear = field is "cost_note" or "price" or "purchase_price" ||
                independentComponentsClear || field == "cost_price" && selection.Length > 1;
            var clearVisit = _materialsFeedVisit;
            var clearCursor = _scopedMaterialsCursor;
            var clearNonce = _scopedReadNonce;
            var clearSession = _scopedSession;
            var clearSnapshot = _materialsData;
            var clearOwner = _scopedCursor;
            var clearSource = existingPlanClear ? selection[0].Source : null;
            bool ExactClearOwnerChanged() => clearVisit != _materialsFeedVisit ||
                !ReferenceEquals(clearCursor, _scopedMaterialsCursor) || clearNonce != _scopedReadNonce ||
                clearSession != _scopedSession || !ReferenceEquals(clearSnapshot, _materialsData) ||
                (independentComponentsClear || field == "cost_price" && selection.Length > 1) &&
                    !ReferenceEquals(clearOwner, _scopedCursor) ||
                existingPlanClear && (!ReferenceEquals(clearOwner, _scopedCursor) ||
                    !ReferenceEquals(clearSource, selection[0].Source) || invoiceContextCurrent?.Invoke() != true);
            var clearGrid = MaterialsGrid;
            var clearRows = clearGrid?.ItemsSource;
            var clearLoad = _materialsLoadVersion;
            var clearOrder = _materialsOrderVersion;
            var clearObserved = _materialsFeedObserved;
            // Do not call ScopedMaterialsSelection after SetStatus: our own write is pending.
            bool ExactClearCurrent() => !_detached && _visibleEstimateMode == "materials" && !ExactClearOwnerChanged() &&
                ReferenceEquals(originals, _scopedMaterialsCells) && ReferenceEquals(clearObserved, _materialsFeedObserved) &&
                clearLoad == _materialsLoadVersion && clearOrder == _materialsOrderVersion &&
                revision == _materialsRevision && revision == _serverRevision && !_materialsSearchDirty &&
                !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending &&
                supplierContextCurrent?.Invoke() != false && invoiceContextCurrent?.Invoke() != false &&
                clearGrid is not null && ReferenceEquals(clearGrid, MaterialsGrid) && ReferenceEquals(clearRows, clearGrid.ItemsSource) &&
                !HasGridEdit(clearGrid) && (componentSupplierMenuCurrent?.Invoke() ??
                    GridSelectionScope.Rows(clearGrid, column).SequenceEqual(selection, ReferenceEqualityComparer.Instance)) &&
                MaterialsEditPolicy.ClearIds(field, selection.Select(SelectionRow)).SequenceEqual(ids);
            if (MessageBox.Show(Window.GetWindow(this), $"Очистить {label} у {ids.Length} позиций?",
                    "Очистка материалов", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (contractId != _contractId || connectionString != _sqlConnectionString ||
                revision != _materialsRevision || !ReferenceEquals(originals, _scopedMaterialsCells) ||
                supplierContextCurrent?.Invoke() == false || invoiceContextCurrent?.Invoke() == false ||
                exactClear && ExactClearOwnerChanged() ||
                !MaterialsClearIds(field, column).SequenceEqual(ids) ||
                componentSupplierMenuCurrent?.Invoke() == false ||
                ScopedMaterialsSelection(field, ids, column, supplierGroupCreation: componentSupplierMenuCurrent is not null) is not { } current ||
                (supplierContextCurrent is not null || invoiceContextCurrent is not null || exactClear
                    ? !current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)
                    : !current.SequenceEqual(selection)))
            {
                SetStatus("Выбор или данные изменились. Повторите действие.", true);
                return;
            }
            await SubmitScopedMaterialsSelectionAsync(field, ids, field == "price" ? "0" : "", current, "Очистка материалов",
                clearSalePrice: field == "price", ownerBeforeAdmission: exactClear ? ExactClearCurrent : null);
            return;
        }
        if (!MaterialsSnapshotReady || revision != _materialsRevision || ids.Length == 0 ||
            !MaterialsClearIds(field, column).SequenceEqual(ids) || (field is "price" or "cost_price") && MaterialsLocked ||
            !GridEditInteraction.TryCommitEditor(MaterialsGrid) || !MaterialsSnapshotReady ||
            revision != _materialsRevision || !MaterialsClearIds(field, column).SequenceEqual(ids))
        {
            SetStatus("Очистка недоступна: проверьте выделение, блокировку и обновите материалы.", true);
            return;
        }
        _materialsBusy = true;
        try
        {
            if (MessageBox.Show(Window.GetWindow(this), $"Очистить {label} у {ids.Length} позиций?",
                    "Очистка материалов", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (contractId != _contractId || connectionString != _sqlConnectionString ||
                !CanContinueMaterialsWrite(revision) || !MaterialsClearIds(field, column).SequenceEqual(ids) ||
                (field is "price" or "cost_price") && MaterialsLocked) return;
            _materialsBusy = false;
            await QueueMaterialsChange(ProjectMaterialsRows(ids, p => field switch
            {
                "price" when !p.Work && p.ParentId is null => p with { Price = 0m },
                "purchase_price" => p with { Plan = null },
                "cost_price" => p with { Fact = null },
                "supplier" => p with { Supplier = "" },
                "cost_note" => p with { CostNote = "" },
                _ => p
            }), (connection, contract, expected) =>
            {
                var result = SqlServerCostOperations.ClearMaterialCells(connection, contract, ids, field, expected);
                return new CostTabReceipt(result.Revision, $"Очищено: {result.Changed}; пропущено: {result.Skipped}.");
            }, _cellRecovery.Begin(ids, field, "", "Очистка материалов"),
                (connection, contract, expected, baseline) => ScopedCostBatch(
                    () => SqlServerCostOperations.ClearMaterialCells(connection, contract, ids, field, expected, baseline),
                    expected, result => $"Очищено: {result.Changed}; пропущено: {result.Skipped}."));
        }
        catch (Exception ex)
        {
            _materialsRevision = "";
            SetStatus("Очистка не подтверждена: " + ex.Message + ". Проверьте данные перед повтором.", true);
            await LoadMaterialsAsync(force: true);
        }
        finally { _materialsBusy = false; }
    }

    /// <summary>Палитра строк — общая для кнопки «Цвет» и ПКМ (cost_view._color_menu).</summary>
    private void FillMaterialsColorItems(ItemCollection items, Func<bool>? canExecute = null) =>
        FillRowColorItems(items, MaterialsSetColor, canExecute);

    // Cache only immutable swatches. Each menu still owns its controls and selection callback.
    private static class RowColorMenu
    {
        internal static readonly (string Name, string Hex, SolidColorBrush Brush)[] Swatches =
            RowColorPalette.Colors.Select(c => (c.Name, c.Hex, CellRenderBrushes.FromHex(c.Hex))).ToArray();
    }

    private static void FillRowColorItems(ItemCollection items, Action<string> apply, Func<bool>? canExecute = null)
    {
        foreach (var (name, hex, brush) in RowColorMenu.Swatches)
        {
            var item = new MenuItem { Header = name };
            item.Icon = new Border
            {
                Width = 16, Height = 16, CornerRadius = new CornerRadius(0),
                Background = brush,
            };
            var color = hex;
            item.Click += (_, _) => { if (canExecute?.Invoke() != false) apply(color); };
            items.Add(item);
        }
        items.Add(new Separator());
        var none = ContextMenuIcons.Create("Без цвета", "X");
        none.Click += (_, _) => { if (canExecute?.Invoke() != false) apply(""); };
        items.Add(none);
    }

    /// <summary>Поставщик для выделенных строк (cost_view.set_supplier_selected).</summary>
    private async void MaterialsSupplier_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null)
        {
            await AssignScopedMaterialsSupplierAsync();
            return;
        }
        if (!MaterialsSnapshotReady || MaterialsGrid is not { } grid) return;
        var ids = MaterialsSelectedIds();
        if (ids.Count == 0)
        {
            SetStatus("Выделите строки (можно систему или группу)", true);
            return;
        }
        var current = ((GridSelectionScope.ContainsCell(MaterialsGrid, MaterialsGrid.CurrentCell)
            ? MaterialsGrid.CurrentCell.Item : null) as MaterialsRow)?.Supplier ?? "";
        if (current == "разные") current = "";
        var dialog = new PromptDialog("Поставщик",
            $"Поставщик для {ids.Count} строк (можно ввести нового):", current, affectedRows: ids.Count)
        { Owner = Window.GetWindow(this) };
        var supplierNames = _materialsById.Values.Select(p => p.Supplier).ToArray();
        dialog.EnableSupplierCompletion(supplierNames, initialRows: 32, connectionString: _sqlConnectionString);
        var selectedRevision = _materialsRevision;
        var displayedData = _materialsData;
        var displayedRows = _materialsVisibleRows;
        var displayedMode = _materialsMode;
        var displayedOrder = _materialsOrderVersion;
        var selectedRows = GridSelectionScope.Rows(grid).OfType<MaterialsRow>().ToArray();
        _materialsBusy = true;
        try
        {
            if (dialog.ShowDialog() != true) return;
            if (_scopedReadNonce is not null || !CanContinueMaterialsWrite(selectedRevision) ||
                !ReferenceEquals(grid, MaterialsGrid) ||
                !ReferenceEquals(displayedData, _materialsData) ||
                !ReferenceEquals(displayedRows, _materialsVisibleRows) ||
                displayedMode != _materialsMode || displayedOrder != _materialsOrderVersion ||
                !GridSelectionScope.Rows(grid).OfType<MaterialsRow>()
                    .SequenceEqual(selectedRows, ReferenceEqualityComparer.Instance) ||
                !MaterialsSelectedIds().OrderBy(id => id).SequenceEqual(ids.OrderBy(id => id)))
            {
                SetStatus("Данные или выбор изменились. Повторите действие.", true);
                return;
            }
            _materialsBusy = false;
            await QueueMaterialsCells("Поставщик", ids, dialog.Value);
        }
        catch (Exception ex)
        {
            SetStatus("Поставщик не сохранён: " + ex.Message, true);
            await LoadMaterialsAsync(force: true);
        }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }

    private async void MaterialsSetColor(string color)
    {
        var ids = MaterialsColorIds();
        if (_scopedReadNonce is not null)
        {
            if (ScopedMaterialsSelection("cost_color", ids) is { } selection)
                await SubmitScopedMaterialsSelectionAsync("cost_color", ids, color, selection, "Цвет материалов");
            else if (await TrySetMaterialsPaletteAsync(ids, color)) return;
            else SetStatus("Выбор или данные изменились. Повторите действие.", true);
            return;
        }
        if (!MaterialsCellReady || ids.Length == 0) return;
        await QueueMaterialsChange(ProjectMaterialsRows(ids, p => p with { CostColor = color }),
            (connection, contract, expected) =>
            {
                var result = SqlServerCostOperations.SetCostFormatting(connection, contract, ids, "cost_color", color, expected);
                return new CostTabReceipt(result.Revision, color.Length == 0
                    ? $"Цвет снят: {result.Changed} строк" : $"Покрашено строк: {result.Changed}");
            }, _cellRecovery.Begin(ids, "cost_color", color, "Цвет материалов"),
            (connection, contract, expected, baseline) => ScopedCostBatch(
                () => SqlServerCostOperations.SetCostFormatting(connection, contract, ids, "cost_color", color, expected, baseline),
                expected, result => color.Length == 0
                    ? $"Цвет снят: {result.Changed} строк" : $"Покрашено строк: {result.Changed}"));
    }

    private async void MaterialsCatalog_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null)
        {
            await FillMaterialsCatalogAsync();
            return;
        }
        if (!MaterialsSnapshotReady || MaterialsLocked) return;
        await QueueMaterialsChange(data => data, (connection, contract, expected) =>
        {
            var result = SqlServerCostOperations.FillPurchaseFromCatalog(connection, contract, expected);
            return new CostTabReceipt(result.Revision, result.Changed > 0
                ? $"Закуп подставлен из справочника: {result.Changed} поз."
                : "В справочнике нет закупочных цен для пустых строк");
        }, _cellRecovery.BeginContract(_contractId, "purchase_price", "Из справочника", "Материалы"));
    }

    // Read filter values without changing the live disclosure state.
    private MaterialsFilterOptions ExportFilter() => new(MaterialsSearch?.Text ?? "",
        MaterialsNoCostToggle?.IsChecked == true, MaterialsNoPriceToggle?.IsChecked == true,
        (MaterialsSystemFilter?.SelectedItem as MatSystemOption)?.Id);

    private Func<bool> CaptureMaterialsMarkupView()
    {
        var visit = _materialsFeedVisit;
        var source = MaterialsGrid?.ItemsSource;
        var filter = ExportFilter();
        var session = _scopedSession;
        var basis = _scopedMaterialsMarkup;
        return () => visit == _materialsFeedVisit && session == _scopedSession &&
            ReferenceEquals(basis, _scopedMaterialsMarkup) &&
            ReferenceEquals(source, MaterialsGrid?.ItemsSource) && filter == ExportFilter();
    }

    // Bulk markup consumes only operands captured in the published Materials snapshot.
    private (MaterialsRow[] Rows, long[] Ids)? ScopedMaterialsMarkupSelection(MaterialsRow[]? captured=null,List<long>? capturedIds=null)
    {
        if (MaterialsLocked || _scopedReadNonce is null || _scopedMaterialsCursor is not { } cursor || MaterialsGrid is not { } grid ||
            _detached || _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible ||
            _materialsLoading || _materialsBusy || _materialsSearchDirty || _materialsFilterDeferred ||
            _materialsViewProjection.IsPending || _materialsSearchProjection.IsPending || _materialsProjection.IsPending ||
            HasGridEdit(grid))
            return null;
        var selected = captured ?? GridSelectionScope.Rows(grid).OfType<MaterialsRow>().ToArray();
        var ids = captured is not null && capturedIds is not null ? capturedIds : MaterialsSelectedIds(selected);
        if (_scopedMaterialsMarkup is not { } basis || !ReferenceEquals(basis.Cursor, cursor) ||
            selected.Length == 0 || ids.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            !ids.All(id => MatchesScopedMaterialsMarkup(id, basis))) return null;
        return (selected, ids.Order().ToArray());
    }

    private async Task ApplyScopedMaterialsMarkupAsync()
    {
        var selection = ScopedMaterialsMarkupSelection();
        if (selection is not { } markup)
        {
            var currentIds = MaterialsSelectedIds();
            if (currentIds.Count == 0) SetStatus("Выделите строки (можно целую систему)", true);
            else if (MaterialsLocked) SetStatus("Смета подписана и заблокирована: цену клиенту не пересчитать. Снять блокировку — во вкладке «Смета»", true);
            else SetStatus("Обновите исходные данные Материалов перед массовой наценкой.", true);
            return;
        }
        if (_scopedMaterialsMarkup is not { } basis || _scopedReadNonce is not { } nonce ||
            _scopedMaterialsCursor is not { } cursor)
        {
            SetStatus("Массовая наценка S-01 недоступна: обновите исходные данные Материалов.", true);
            return;
        }
        if (!FinancialBasisCurrent(_scopedMaterialsFinancial, cursor))
        { SetStatus("Обновите финансовые данные Материалов.", true); return; }
        var financial = _scopedMaterialsFinancial!;
        var rows = markup.Rows;
        var cells = _scopedMaterialsCells;
        var data = _materialsData;
        var visible = _materialsVisibleRows;
        var grid = MaterialsGrid;
        var revision = _materialsRevision;
        var mode = _materialsMode;
        var order = _materialsOrderVersion;
        var viewCurrent = CaptureMaterialsMarkupView();
        var session = _scopedSession;
        var generation = _materialsLoadVersion;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var owner = Window.GetWindow(this);
        bool Current() => viewCurrent() &&
            ReferenceEquals(financial, _scopedMaterialsFinancial) && FinancialBasisCurrent(financial, _scopedMaterialsCursor) &&
            ReferenceEquals(cells, _scopedMaterialsCells) && ReferenceEquals(data, _materialsData) &&
            ReferenceEquals(visible, _materialsVisibleRows) && ReferenceEquals(grid, MaterialsGrid) &&
            nonce == _scopedReadNonce && ReferenceEquals(cursor, _scopedMaterialsCursor) &&
            revision == _materialsRevision && mode == _materialsMode && order == _materialsOrderVersion &&
            generation == _materialsLoadVersion &&
            contract == _contractId && connection == _sqlConnectionString &&
            ReferenceEquals(owner, Window.GetWindow(this));
        var dialog = new MaterialsMarkupDialog(markup.Ids.Length) { Owner = owner };
        _materialsBusy = true;
        try
        {
            try { if (dialog.ShowDialog() != true) return; }
            finally { _materialsBusy = false; }
            if (!Current() || ScopedMaterialsMarkupSelection() is not { } current ||
                !current.Rows.SequenceEqual(rows) || !current.Ids.SequenceEqual(markup.Ids))
                throw new SqlWriteDependencyException("Данные или выбор изменились. Повторите действие.");
            var factor = dialog.Factor;
            var direction = dialog.PriceFromCost;
            var onlyEmpty = dialog.OnlyEmpty;
            var wholeRubles = dialog.WholeRubles;
            var selectedOriginals = markup.Ids.Select(id => basis.Originals[id]).ToArray();
            var sources = markup.Ids.ToDictionary(id => id, id => _materialsById[id]);
            var displayed = grid.Items.OfType<MaterialsRow>().ToArray();
            var (prepared, preview) = await Task.Run(() =>
            {
                var command = SqlPurchasePriceKeyCommand.CreateOwnedMaterialMarkup(nonce, selectedOriginals,
                    Guid.NewGuid(), session, factor, direction, onlyEmpty, wholeRubles, out _,
                    fullRootMembership: basis.FullRootMembership, fullRootSelectionDigest: basis.SelectionDigest)!;
                var graphCommand = SqlFinancialGraphCommand.CreateMaterialMarkup(financial.Original, command);
                var writer = SqlWriteExecutor.Prepare(graphCommand.Intent, graphCommand);
                var paint = ProjectMaterialsMoney(writer.Intent.Changes, direction ? "price" : "purchase_price", sources, displayed);
                return (writer, paint);
            });
            if (!Current() || ScopedMaterialsMarkupSelection() is not { } latestSelection ||
                !latestSelection.Rows.SequenceEqual(rows) || !latestSelection.Ids.SequenceEqual(markup.Ids))
                throw new SqlWriteDependencyException("Данные или выбор изменились во время подготовки наценки.");
            var input = FormattableString.Invariant(
                $"Коэффициент {dialog.Factor}; только пустые: {dialog.OnlyEmpty}; округлить до рубля: {dialog.WholeRubles}");
            await SubmitMaterialsMenuEditAsync(prepared, markup.Ids, "Массовая наценка материалов", "material_fact_markup", input,
                ownerBeforeAdmission: () => Current() && ScopedMaterialsMarkupSelection() is { } latest &&
                    latest.Rows.SequenceEqual(rows) && latest.Ids.SequenceEqual(markup.Ids), markup: preview);
        }
        catch (Exception ex)
        {
            SetStatus("Наценка не применена: " + ex.Message, true);
        }
        finally { UpdateUndoButtons(); }
    }

    private async void MaterialsMarkup_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null)
        {
            await ApplyScopedMaterialsMarkupAsync();
            return;
        }
        if (!MaterialsSnapshotReady) return;
        var ids = MaterialsSelectedIds();
        if (ids.Count == 0)
        {
            SetStatus("Выделите строки (можно целую систему)", true);
            return;
        }
        if (MaterialsLocked)
        {
            SetStatus("Смета подписана и заблокирована: цену клиенту не пересчитать. Снять блокировку — во вкладке «Смета»", true);
            return;
        }
        var dialog = new MaterialsMarkupDialog(ids.Count) { Owner = Window.GetWindow(this) };
        var selectedRevision = _materialsRevision;
        var selectedData = _materialsData;
        var contractId = _contractId;
        var connection = _sqlConnectionString;
        _materialsBusy = true;
        try
        {
            if (dialog.ShowDialog() != true) return;
            if (_scopedReadNonce is not null || contractId != _contractId || connection != _sqlConnectionString ||
                !ReferenceEquals(selectedData, _materialsData) || !CanContinueMaterialsWrite(selectedRevision) || MaterialsLocked ||
                !MaterialsSelectedIds().OrderBy(id => id).SequenceEqual(ids.OrderBy(id => id)))
            {
                SetStatus("Данные или выбор изменились. Повторите действие.", true);
                return;
            }
            var factor = dialog.Factor;
            var fromCost = dialog.PriceFromCost;
            var onlyEmpty = dialog.OnlyEmpty;
            var wholeRubles = dialog.WholeRubles;
            _materialsBusy = false;
            await QueueMaterialsChange(ProjectMaterialsRows(ids, p =>
            {
                var target = SqlServerCostOperations.MaterialMarkupTarget(p.Price, p.Plan, p.Fact,
                    factor, fromCost, onlyEmpty, wholeRubles);
                if (target is not decimal price) return p;
                // The preview mirrors the selected SQL targets, including
                // rows classified as work by their display name.
                return fromCost
                    ? p.Price == price ? p : p with { Price = price }
                    : p.Plan == price ? p : p with { Plan = price };
            }), (connection, contract, expected) => SqlServerCostOperations.MarkupMaterials(
                connection, contract, ids, factor, fromCost, onlyEmpty, wholeRubles, expected).Revision,
                _cellRecovery.Begin(ids, fromCost ? "price" : "purchase_price",
                    $"Коэффициент {factor}; только пустые: {onlyEmpty}; округлить до рубля: {wholeRubles}", "Наценка материалов"));
        }
        catch (Exception ex)
        {
            SetStatus("Наценка не применена: " + ex.Message, true);
            await LoadMaterialsAsync(force: true);
        }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }

    private async void MaterialsRequest_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null)
        {
            await OpenScopedMaterialsRequestAsync();
            return;
        }
        if (!MaterialsSnapshotReady) return;
        var expectedRevision = _materialsRevision;
        var supplier = ((GridSelectionScope.ContainsCell(MaterialsGrid, MaterialsGrid.CurrentCell)
            ? MaterialsGrid.CurrentCell.Item : null) as MaterialsRow)?.Supplier ?? "";
        _materialsBusy = true;
        try
        {
            SetStatus("Готовится заявка поставщику…", false);
            var snapshot = await Task.Run(() => ProcurementRequestPlanner.ReadReport(
                _sqlConnectionString, _contractId, ProcurementRequestPlanner.ReportKind.Supplier, expectedRevision));
            if (!CanContinueMaterialsWrite(expectedRevision)) return;
            var dialog = new ProcurementRequestDialog(
                snapshot.Document, snapshot.Rows, snapshot.Children, snapshot.Number, supplier)
            { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || !dialog.FileSaved)
            {
                SetStatus("Формирование заявки отменено.", false);
                return;
            }
            if (dialog.MarkedIds.Count > 0)
            {
                if (!CanContinueMaterialsWrite(snapshot.Revision) || MaterialsLocked)
                {
                    SetStatus("Excel сохранён, но строки НЕ отмечены заказанными: смета изменилась или заблокирована.", true);
                    return;
                }
                var baseline = _materialsCellBaselineRevision == snapshot.Revision
                    ? _materialsCellBaseline : null;
                if (baseline is null)
                {
                    SetStatus("Excel сохранён, но строки НЕ отмечены заказанными: требуется сверка исходных данных.", true);
                    await LoadMaterialsAsync(force: true);
                    return;
                }
                _materialsRevision = "";
                var markedIds = dialog.MarkedIds.ToArray();
                var requestNumber = dialog.RequestNumber;
                var saved = await RunMaterialsWriteWithUndoAsync(() => SqlServerProcurement.SetProc(
                    _sqlConnectionString, _contractId, markedIds, null, "ordered",
                    $"Заявка №{(string.IsNullOrWhiteSpace(requestNumber) ? "б/н" : requestNumber)}",
                    null, null, null, null, null, null, snapshot.Revision, documentBaseline: baseline));
                if (!saved.Saved)
                {
                    SetStatus("Excel сохранён, но строки НЕ отмечены заказанными: " + saved.Error, true);
                    await LoadMaterialsAsync(force: true);
                    return;
                }
                RecordMaterialsWriteReceipt(snapshot.Revision, saved.Revision);
                // The old displayed rows and baseline are not the receipt.
                // Keep further edits blocked until a fresh fenced read.
                _materialsRevision = "";
                if (_serverRevision == saved.Revision)
                    await LoadMaterialsAsync(force: true);
                if (_materialsRevision != saved.Revision)
                    RequestRefresh();
                SetStatus($"Заявка сохранена; отмечено «Заказано»: {markedIds.Length} позиций." +
                    (_materialsRevision == saved.Revision ? "" : " Требуется обновление данных."), false);
            }
            else
                SetStatus("Заявка Excel сохранена без изменения статусов закупок.", false);
        }
        catch (Exception ex)
        {
            SetStatus(_saveError ?? ("Ошибка заявки: " + ex.Message), true);
            await LoadMaterialsAsync(force: true);
        }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }

    private CancellationTokenSource? _materialsExcelCancellation;

    private async void MaterialsExport_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _materialsExcelCancellation is not null) return;
        if (_costTabSavingMode == "materials" || _materialsProjection.IsPending ||
            _materialsViewProjection.IsPending ||
            MaterialsGrid?.ItemsSource is not ObservableCollection<MaterialsRow> displayedRows)
        {
            SetStatus("Дождитесь сохранения материалов перед выгрузкой.", false);
            return;
        }
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var document = _estimate;
        var metadata = _doc;
        var data = _materialsData;
        var cursor = _scopedMaterialsCursor;
        var owner = _scopedCursor;
        SqlWriteFeedCursor? LiveEstimateFloor() => _scopedFeedCursor ?? _scopedCursor;
        var estimateFloor = LiveEstimateFloor();
        var observed = _materialsFeedObserved;
        var kinds = _materialsFeedKinds;
        var visit = _materialsFeedVisit;
        var load = _materialsLoadVersion;
        var revision = _materialsRevision;
        var order = _materialsOrderVersion;
        var mode = _materialsMode;
        var sort = _materialsSort;
        var visibleRows = _materialsVisibleRows;
        var window = Window.GetWindow(this);
        var filter = ExportFilter();
        bool CurrentOwnedBasis() =>
            nonce is not null && nonce == _scopedReadNonce && document is not null &&
            ScopedEstimateReady(document) && CanTransferDocument &&
            _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible &&
            window is { IsLoaded: true } && ReferenceEquals(window, Window.GetWindow(this)) &&
            !_materialsLoading && !_materialsBusy && !_materialsSearchDirty && !_materialsFilterDeferred &&
            !_materialsProjection.IsPending && !_materialsViewProjection.IsPending &&
            !_materialsSearchProjection.IsPending && !HasGridEdit(MaterialsGrid) &&
            _materialsSupplierPublication is null && _costTabSavingMode is null &&
            revision.Length != 0 && revision == _materialsRevision && revision == _serverRevision &&
            contract == _contractId && metadata.Id == contract && document.ContractId == contract &&
            metadata.ObjectId == _objectId && ReferenceEquals(metadata, _doc) && connection == _sqlConnectionString &&
            visit == _materialsFeedVisit && load == _materialsLoadVersion &&
            order == _materialsOrderVersion && mode == _materialsMode && sort == _materialsSort &&
            data is not null && ReferenceEquals(data, _materialsData) &&
            ReferenceEquals(visibleRows, _materialsVisibleRows) &&
            ReferenceEquals(displayedRows, MaterialsGrid?.ItemsSource) && filter == ExportFilter() &&
            owner is { IsPartial: false } && ReferenceEquals(owner, _scopedCursor) &&
            cursor is { IsPartial: false } && cursor.IsCompletedContinuationOf(owner) &&
            ReferenceEquals(cursor, _scopedMaterialsCursor) && ReferenceEquals(cursor, _materialsFeedBasis) &&
            observed is { IsPartial: false } && observed.IsCompletedContinuationOf(cursor) &&
            ReferenceEquals(observed, _materialsFeedObserved) && kinds is not null &&
            ReferenceEquals(kinds, _materialsFeedKinds) &&
            LiveEstimateFloor() is { IsPartial: false } live && live.IsCompletedContinuationOf(estimateFloor) &&
            (live.IsCompletedContinuationOf(observed) || observed.IsCompletedContinuationOf(live));
        if (nonce is not null && !CurrentOwnedBasis())
        {
            SetStatus("Обновите материалы перед выгрузкой.", true);
            return;
        }
        // Capture the report before the picker and build the workbook off the UI thread.
        var rows = visibleRows.Filter(filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId, export: true)
            .Select(r => (Bold: r.IsSystemHeader, Cells: new[]
            {
                r.Num, r.Name, r.Unit, r.QtyText, r.PriceText, r.AmountText, r.CostText,
                r.CostSumText, r.MarkupText, r.MarginText, r.FactText, r.Supplier, r.NoteText
            })).ToArray();
        var title = $"Закуп-розница {document?.ObjectName} {document?.Title}".Trim();
        var basis = nonce is null ? null : new MaterialsExportSnapshot(data!,
            MaterialsExportOwner.FromDisplayed(metadata, document!.ObjectName));
        using var cancellation = new CancellationTokenSource();
        if (nonce is not null) _materialsExcelCancellation = cancellation;
        var token = nonce is null ? CancellationToken.None : cancellation.Token;
        SqlWriteFeedCursor? validatedCursor = null;
        async Task RequireFresh(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (nonce is null || basis is null || observed is not { IsPartial: false } || kinds is null)
                throw new SqlWriteDependencyException("Нет полного снимка экспорта материалов.");
            // Start at the observation that covered the rendered rows, not
            // at a newer estimate watermark that never verified these inputs.
            var readProcurementId = kinds.Contains(SqlProcurementFieldCommand.FixtureKind) ||
                kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind);
            validatedCursor = await SqlKpExportProjection.VerifyAsync(connection, nonce, observed, kinds,
                (conn, tx, inner) => SqlServerCostSummary.ReadMaterialsExportInSnapshot(conn, tx, contract, inner, readProcurementId),
                fresh => basis.SameWorkbookInputs(fresh, ct), ct);
        }
        bool CurrentExport() => !token.IsCancellationRequested && CurrentOwnedBasis() &&
            (validatedCursor is null || validatedCursor.IsCompletedContinuationOf(LiveEstimateFloor()) &&
                validatedCursor.IsCompletedContinuationOf(_materialsFeedObserved));
        if (nonce is not null && ReferenceEquals(_scopedEstimatePollOwner, MaterialsPanel))
            _scopedEstimatePollCancellation?.Cancel();
        button.IsEnabled = false;
        try
        {
            await ContractDocumentSave.XlsxAsync(window, title, () =>
            {
                var workbook = new ClosedXML.Excel.XLWorkbook();
                try
                {
                    var sheet = workbook.AddWorksheet("Лист1");
                    XlsxExport.Header(sheet, 1, new[]
                    {
                        "№", "Наименование", "Ед.", "Кол-во", "Цена клиенту", "Сумма клиенту",
                        "Закуп за ед.", "Закуп сумма", "Наценка, %", "Маржа", "Факт по счёту",
                        "Поставщик", "Пометки",
                    });
                    for (var i = 0; i < rows.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var (bold, cells) = rows[i];
                        for (var column = 0; column < cells.Length; column++)
                            sheet.Cell(i + 2, column + 1).Value = cells[column];
                        if (bold) sheet.Row(i + 2).Style.Font.Bold = true;
                    }
                    sheet.SheetView.FreezeRows(1);
                    sheet.Columns().AdjustToContents(1, Math.Min(rows.Length + 1, 200));
                    return workbook;
                }
                catch
                {
                    workbook.Dispose();
                    throw;
                }
            }, token, isCurrent: nonce is null ? null : CurrentExport,
                requireFresh: nonce is null ? null : RequireFresh);
        }
        finally
        {
            if (ReferenceEquals(_materialsExcelCancellation, cancellation)) _materialsExcelCancellation = null;
            button.IsEnabled = true;
        }
    }

    private async void MatTileTrans_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null)
        {
            await EditScopedMaterialsTransportAsync();
            return;
        }
        if (!MaterialsSnapshotReady) return;
        var data = _materialsData;
        if (data is null) return;
        var revision = _materialsRevision;
        _materialsBusy = true;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.Open(_sqlConnectionString);
                if (revision != SqlServerDatabase.Revision(conn))
                    throw new InvalidOperationException("Материалы изменились. Обновите таблицу.");
                var current = SqlServerCostOperations.ReadTransport(_sqlConnectionString, _contractId);
                var suppliers = SqlServerCostOperations.SupplierCosts(_sqlConnectionString, _contractId);
                if (revision != SqlServerDatabase.Revision(conn))
                    throw new InvalidOperationException("Материалы изменились при расчёте транспорта.");
                return (current, suppliers);
            });
            if (!CanContinueMaterialsWrite(revision) || !ReferenceEquals(data, _materialsData)) return;
            var dialog = new CostTransportDialog(snapshot.current, snapshot.suppliers, data.Locked)
            { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || !CanContinueMaterialsWrite(revision) ||
                !ReferenceEquals(data, _materialsData)) return;
            var ourCost = dialog.OurCost;
            var customerAmount = dialog.CustomerAmount;
            var calculationNote = dialog.CalculationNote;
            _materialsBusy = false;
            await QueueMaterialsChange(current => MaterialsProjection.PreviewTransport(
                current, ourCost, customerAmount, calculationNote), (connection, contract, expected) => RequireCostTabSaved(SqlServerCostOperations.SaveTransport(
                connection, contract, ourCost, customerAmount, calculationNote, expected)),
                _cellRecovery.BeginContract(_contractId, "transport", $"Себестоимость: {ourCost}; клиенту: {customerAmount}",
                    "Транспорт в материалах"));
        }
        catch (Exception ex)
        {
            SetStatus("Транспорт: " + ex.Message, true);
            await LoadMaterialsAsync(force: true);
        }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }

    private async Task EditScopedMaterialsTransportAsync()
    {
        if (_scopedReadNonce is not { } nonce || _estimate is not { } estimate ||
            _scopedMaterialsArticles is not { } original || original.TransportNote is not { } note ||
            _scopedMaterialsCursor is not { IsPartial: false } displayed ||
            _scopedCursor is not { IsPartial: false } owner ||
            _materialsData is not { } data || _materialsBusy ||
            !displayed.IsCompletedContinuationOf(owner) ||
            !ScopedArticleAvailable(_scopedArticleOriginal, SqlTotalsArticle.TransportCost) ||
            !ScopedArticleAvailable(original, SqlTotalsArticle.TransportCost))
        {
            SetStatus("Транспорт недоступен: обновите материалы S-01.", true);
            return;
        }

        var contract = _contractId;
        var connection = _sqlConnectionString;
        var revision = _materialsRevision;
        var visit = _materialsFeedVisit;
        var version = _materialsLoadVersion;
        bool Current() => ScopedEstimateReady(estimate) && _visibleEstimateMode == "materials" &&
            !_materialsLoading && !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsProjection.IsPending && !_materialsSearchProjection.IsPending &&
            _costTabSavingMode is null && !HasGridEdit(MaterialsGrid) &&
            revision.Length != 0 && revision == _materialsRevision && revision == _serverRevision &&
            contract == _contractId && connection == _sqlConnectionString && nonce == _scopedReadNonce &&
            visit == _materialsFeedVisit && version == _materialsLoadVersion &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(displayed, _scopedMaterialsCursor) &&
            ReferenceEquals(original, _scopedMaterialsArticles) && ReferenceEquals(data, _materialsData);
        if (!Current()) return;

        _materialsBusy = true;
        string? input = null;
        try
        {
            // Supplier purchases are first displayed in the dialog. Read them
            // in a single owned Snapshot, but never replace the earlier exact
            // article originals captured with the Materials projection.
            var suppliers = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
                var fresh = SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, contract,
                    original.LegalOwner?.Kind ?? "kp", ct, includeTransportNote: true,
                    stageGroupHint: original.StageGroup);
                if (!cursor.IsCompletedContinuationOf(displayed) || !original.SameTransportEvidence(fresh))
                    throw new SqlWriteDependencyException("Транспорт изменился. Обновите материалы.");
                return SqlServerCostOperations.ReadSupplierCosts(conn, tx, contract, false, ct);
            }, default);
            if (!Current()) return;

            var current = (Cost: original.Value(SqlTotalsArticle.TransportCost).Value is double cost
                ? Convert.ToDecimal(cost) : (decimal?)null,
                Customer: original.Value(SqlTotalsArticle.TransportAmount).Value is double sale
                    ? Convert.ToDecimal(sale) : 0m,
                Note: note.Value as string ?? "");
            var groupKinds = _scopedFeedKinds?.Contains(SqlStageTargetCommand.FixtureKind) == true &&
                _scopedFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true;
            var stageTransport = groupKinds && original.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount);
            var parentTransport = groupKinds && original.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount);
            var groupTransport = stageTransport || parentTransport;
            var dialog = new CostTransportDialog(current, suppliers, original.Locked.Value is true,
                original.StageGroup && !groupTransport ? "Сумма клиента определяется денежным расчётом этапов." : null)
            { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;
            input = $"Себестоимость: {dialog.OurCost}; клиенту: {dialog.CustomerAmount}; расчёт: {dialog.CalculationNote}";
            if (!Current()) throw new SqlWriteDependencyException("Контекст транспорта изменился.");
            SqlWritePreparedCommand prepared;
            if (groupTransport && dialog.CustomerAmount != current.Customer &&
                !original.Value(SqlTotalsArticle.TransportAmount).Equals(
                    SqlTotalsArticlePolicy.Prepare(SqlTotalsArticle.TransportAmount, dialog.CustomerAmount)))
            {
                SqlStageTargetCommand grouped;
                if (parentTransport)
                {
                    var parent = await SqlStageTargetCommand.CaptureOwnedParentMoneyAsync(connection, nonce,
                        contract, SqlTotalsArticle.TransportAmount);
                    if (!Current()) throw new SqlWriteDependencyException("Контекст транспорта полного КП изменился.");
                    grouped = SqlStageTargetCommand.CreateParentTransportOwnedSchema32(nonce, parent, original,
                        dialog.OurCost, dialog.CustomerAmount, dialog.CalculationNote, suppliers,
                        Guid.NewGuid(), _scopedSession, Guid.NewGuid(), dialog.PreserveCalculationNote);
                }
                else
                {
                var stage = await SqlStageTargetCommand.CaptureOwnedArticleMoneyAsync(connection, nonce,
                        original.LegalOwner!.StageOf!.Value, contract);
                    if (!Current()) throw new SqlWriteDependencyException("Контекст транспорта этапа изменился.");
                    grouped = SqlStageTargetCommand.CreateTransportOwnedSchema32(nonce, stage, original,
                        dialog.OurCost, dialog.CustomerAmount, dialog.CalculationNote, suppliers,
                        Guid.NewGuid(), _scopedSession, Guid.NewGuid(), dialog.PreserveCalculationNote);
                }
                prepared = SqlWriteExecutor.Prepare(grouped.Intent, grouped);
            }
            else
            {
                var command = SqlTotalsArticleCommand.CreateOwnedTransport(nonce, original,
                    Guid.NewGuid(), _scopedSession, dialog.OurCost, dialog.CustomerAmount,
                    dialog.CalculationNote, suppliers, Guid.NewGuid(), dialog.PreserveCalculationNote);
                prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            }
            // The direct ordinary article can use the published immutable
            // Materials/frame and the existing FIFO admission notification.
            // Linked/stage transport keeps its guarded native route unchanged.
            bool PreviewOwner() => !_detached && IsLoaded && IsVisible && _visibleEstimateMode == "materials" &&
                OrdinaryEstimateMoneyOwner && _doc.CompanyId is null &&
                contract == _contractId && connection == _sqlConnectionString && nonce == _scopedReadNonce &&
                revision == _materialsRevision && revision == _serverRevision &&
                visit == _materialsFeedVisit && version == _materialsLoadVersion &&
                ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(displayed, _scopedMaterialsCursor) &&
                ReferenceEquals(estimate, _estimate) && ReferenceEquals(original, _scopedMaterialsArticles) &&
                ReferenceEquals(data, _materialsData);
            var preview = CaptureScopedMaterialsTransportDisplay(prepared, estimate, original, data, PreviewOwner);
            _materialsBusy = false;
            await SubmitScopedEstimateAsync(prepared, "Транспорт в материалах", "transport", input,
                cellOutcome: preview?.Outcome, displayAccepted: preview?.Accepted);
        }
        catch (Exception ex)
        {
            if (input is not null)
            {
                _cellRecovery.RecordFailure(_cellRecovery.BeginContract(contract, "transport", input,
                    "Транспорт в материалах"), false, ex.Message);
                ScheduleCellRecoveryReport();
            }
            SetStatus("Транспорт: " + ex.Message, true);
        }
        finally
        {
            _materialsBusy = false;
            UpdateUndoButtons();
        }
    }

}
