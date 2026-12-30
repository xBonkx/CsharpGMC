using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness>? _scopedSummarySuppliers;
    private bool _summarySupplierReadPending;

    // Keyed by the very prepared command admitted to the FIFO. A directory read or
    // a matching string alone cannot supply either tab's original or a display lease.
    private sealed record SupplierHandoff(IReadOnlyList<SqlProcurementFieldOriginal> Originals,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> Selected,
        SqlSupplierChoice? Choice, CostSummaryData Summary)
    {
        internal string Name => Choice?.Name ?? "";
    }
    private readonly ConditionalWeakTable<SqlWritePreparedCommand, SupplierHandoff> _supplierHandoffs = new();

    private void CaptureSupplierHandoff(SqlWritePreparedCommand writer,IReadOnlyList<SqlProcurementFieldOriginal> originals,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> selected,
        SqlSupplierChoice? choice,string input,CostSummaryData? data)
    {
        // Null means clear on an existing procurement, never a first INSERT. Do not
        // offer a differently spelled directory entry while Summary paints the literal.
        if(data is not null && (choice?.Name ?? "")==input && originals.Count>0 && originals.Count==selected.Count)
            _supplierHandoffs.Add(writer,new(originals,selected,choice,data));
    }

    private SqlServerCostSummary.SummarySupplierWitness? ScopedSummarySupplierOriginal(SummaryRow row,bool allowExistingFact=true)
    {
        if (_estimate is not { Locked: false } estimate || !ScopedSummaryInputReady(estimate) ||
            _summaryFeedKinds?.Contains(SqlProcurementFieldCommand.FixtureKind) != true ||
            _scopedSummarySuppliers is not { } originals || !originals.TryGetValue(row.PositionId, out var witness) ||
            witness.IsProcurementAbsent && _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) != true ||
            !SummarySupplierLeafMode(_summaryMode, SummarySupplierSelectionDocument, row, witness,allowExistingFact))
            return null;
        return witness;
    }

    // A supplier branch is a view, not a selection or write scope. In that view
    // only explicitly selected independent positions may move between branches.
    internal static bool SummarySupplierLeafMode(string mode, bool plainDocument, SummaryRow row,
        SqlServerCostSummary.SummarySupplierWitness witness,bool allowExistingFact=false) => MatchesScopedSummarySupplierRow(row, witness) &&
        row.IsFact == witness.NativeInvoiceFact.HasValue &&
        (witness.NativeInvoiceFact is null || allowExistingFact && plainDocument && double.IsFinite(witness.NativeInvoiceFact.Value)) &&
        (!witness.IsProcurementAbsent || VacantSummarySupplier(witness) && witness.Source.Length == 0) &&
        (mode == "kp" || mode == "sup" && plainDocument && row is
            { IsIndented: true, IsTransport: false, SupplierGroupKey: null } &&
            IndependentSummarySupplier(witness,allowExistingFact));

    private static bool IndependentSummarySupplier(SqlServerCostSummary.SummarySupplierWitness witness,bool allowExistingFact=false) =>
        witness.IsProcurementAbsent ? VacantSummarySupplier(witness) && witness.Source.Length == 0 :
        witness is { ProcurementId: > 0, Form: "" or "kp", Source.Length: > 0 } &&
        (witness.NativeInvoiceFact is null || allowExistingFact && double.IsFinite(witness.NativeInvoiceFact.Value));

    private static bool VacantSummarySupplier(SqlServerCostSummary.SummarySupplierWitness witness) => witness is
        { IsProcurementAbsent: true, SupplierId: null, SupplierName: null, NativeInvoiceFact: null, Form: "" or "kp" };

    private static bool MatchesScopedSummarySupplierRow(SummaryRow row, SqlServerCostSummary.SummarySupplierWitness witness)
    {
        if (row.Kind != "pos" || row.IsWork || row.HasKids || row.SupplierMixed || row.PositionId <= 0 ||
            row.MemberIds.Length != 1 || row.MemberIds[0] != row.PositionId) return false;
        return witness.SystemId == row.SystemId && (witness.PositionName ?? "") == row.Name &&
            (witness.Unit ?? "") == row.Unit && (witness.SupplierName ?? "") == row.SupplierRaw;
    }

    // A first assignment has no native procurement ID until SQL returns. Project only
    // the canonical ID-backed name or a spelling the writer will enforce, never a write witness.
    internal static IReadOnlyDictionary<long, CostSummaryRow>? SummaryFirstSupplierPreview(CostSummaryData data,
        SqlWritePreparedCommand prepared, IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness> selected,
        bool groupedSelection = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var name = groupedSelection
            ? data.Origin is { } owner && prepared.Adapter is SqlMaterialSupplierCreateCommand group &&
                ReferenceEquals(prepared.Intent, group.Intent) ? group.PreviewFirstSummaryBatch(owner.ContractId, selected) : null
            : KnownFirstSupplierTreeName(prepared, selected.Keys.ToHashSet(), id =>
                selected.TryGetValue(id, out var witness) && VacantSummarySupplier(witness));
        if (name is null && !groupedSelection && selected.Count == 1 && data.Origin is { } origin &&
            prepared.Adapter is SqlMaterialSupplierCreateCommand create && ReferenceEquals(prepared.Intent, create.Intent))
        {
            var (position, witness) = selected.Single();
            if (VacantSummarySupplier(witness) && witness.Source.Length == 0)
                name = create.PreviewFirstSpelling(origin.ContractId, position, witness);
        }
        return string.IsNullOrEmpty(name) ? null : SqlServerCostSummary.SelectSummaryPreviewRows(data, selected, (row, witness) =>
            row is { ProcurementIdentityKnown: true, NativeProcurementId: null, Supplier.Length: 0,
                Work: false, Kids: false, Fact: false, FactPrice: null } && row.UCost == row.Plan && (!groupedSelection || row.ComponentCost == 0m) &&
            row.SystemId == witness.SystemId && row.Name == witness.PositionName && row.Unit == witness.Unit
                ? row with { Supplier = name, ProcurementIdentityKnown = false } : null, token);
    }

    private sealed record FirstSupplierPeers(SqlSupplierChoice Choice, IReadOnlyDictionary<long, SummarySupplierTarget> Rows,
        IReadOnlyDictionary<long, SqlMaterialSupplierAbsence> Absences, SummarySalePreviewOwner Display);
    private readonly ConditionalWeakTable<ScopedCellBurst, FirstSupplierPeers> _firstSupplierPeers = new();

    internal static bool FirstSupplierPeer(SummaryRow row, SqlServerCostSummary.SummarySupplierWitness witness) =>
        row is { IsFact: false, IsTransport: false, SupplierRaw.Length: 0, SupplierGroupKey: null } &&
        witness is { CatalogId: null, Source.Length: 0 } && VacantSummarySupplier(witness) &&
        MatchesScopedSummarySupplierRow(row, witness);

    // Witnesses, not a selection. Only a later, explicit single-row command may use one.
    private Dictionary<long, SummarySupplierTarget> CaptureFirstSupplierPeers(ScopedSummaryInlineEdit edit)
    {
        var result = new Dictionary<long, SummarySupplierTarget>();
        if (edit.Mode != "kp" || !edit.Unfiltered || !SummarySupplierSelectionDocument || _inlineStagesOn ||
            _scopedCellBurst is not null || _summaryReadOnlyShape || edit.SupplierOriginal is not { } first ||
            !FirstSupplierPeer(edit.Row, first) || _scopedSummarySuppliers is not { } originals) return result;
        foreach (var row in GridViewportOffsets.VisibleItems(SummaryGrid).OfType<SummaryRow>())
        {
            if (row.PositionId == edit.Row.PositionId || !originals.TryGetValue(row.PositionId, out var witness) ||
                !FirstSupplierPeer(row, witness)) continue;
            result.TryAdd(row.PositionId, new(row.PositionId, row, witness));
            if (result.Count == 31) break;
        }
        return result;
    }

    // Only expose the cached canonical choice. No asynchronous lookup, new directory name,
    // implicit selection expansion or rebase while the first INSERT is still unacknowledged.
    private bool OpenFirstSupplierContinuation(ContextMenuEventArgs e)
    {
        if (!_scopedWritePending || _scopedCellBurst is not { } burst || !_firstSupplierPeers.TryGetValue(burst, out var peers))
            return false;
        e.Handled = true;
        if (!ScopedCellBurstCurrent(burst, "summary") ||
            ContextMenuTarget.SelectCellRow<SummaryRow>(SummaryGrid, e) is not { } hit ||
            !peers.Rows.TryGetValue(hit.PositionId, out var target) || !ReferenceEquals(target.Row, hit) ||
            !peers.Absences.TryGetValue(target.Id, out var absence) || _costSummaryData is not { } data ||
            burst.Accepted is not [var prior] || prior.Command.Adapter is not SqlMaterialSupplierCreateCommand first) return true;
        var witness = target.SelectedOriginal;
        bool Current() => burst.Running && !prior.Completion.IsCompleted && ScopedCellBurstCurrent(burst, "summary") &&
            burst.Accepted is [var only] && ReferenceEquals(only, prior) && !HasGridEdit(SummaryGrid) &&
            ContextMenuTarget.MenuScopeCurrent(SummaryGrid, [hit], hit) && ReferenceEquals(peers.Display, _summarySalePreviewOwner) &&
            ReferenceEquals(data, _costSummaryData) && FirstSupplierPeer(hit, witness) &&
            ReferenceEquals(_scopedSummarySuppliers?.GetValueOrDefault(target.Id), witness) &&
            SummaryGrid.ItemContainerGenerator.ContainerFromItem(hit) is DataGridRow { IsVisible: true };
        if (!Current()) return true;
        var choice = peers.Choice;
        var menu = new ContextMenu();
        var item = new MenuItem { Header = $"Назначить поставщика «{choice.Name}»" };
        item.Click += (_, _) =>
        {
            try { Assign(); }
            catch (Exception ex) { SetStatus("Не удалось завершить назначение поставщика: " + ex.Message, true); }
        };
        void Assign()
        {
            if (!Current()) { SetStatus("Выбор или запись изменились. Откройте меню снова.", true); return; }
            var next = SqlMaterialSupplierCreateCommand.CreateSummary(burst.Nonce, absence, witness.CatalogId,
                choice, choice.Name, Guid.NewGuid(), _scopedSession);
            var prepared = SqlWriteExecutor.Prepare(next.Intent, next);
            if (!first.IndependentFirstSummaryRoot(next) || !ScopedQueueIntentCurrent(prepared, burst.Connection, burst.Nonce,
                burst.Cursor.ProtocolEpoch) || !Current()) return;
            var draft = FirstSummarySupplierDraft(data, prepared,
                new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [target.Id] = witness });
            EnqueueScopedBurstInput(burst, target.Id, "supplier", choice.Name, hit.Name, prepared, () =>
            {
                if (!ReferenceEquals(peers.Display, _summarySalePreviewOwner)) return null;
                var label = hit.BeginSalePricePreview(choice.Name, "supplier");
                if (!ReferenceEquals(peers.Display, _summarySalePreviewOwner))
                { label(PendingCellOutcome.Rejected); return null; }
                peers.Display.Cells.Add(label);
                return WithSummaryDraft(label, prepared, draft);
            }, CaptureScopedSummaryAckIdleRow(burst.Document, burst.Cursor, [target.Id]));
        }
        menu.Items.Add(item);
        ContextMenuTarget.OpenRowMenu(SummaryGrid, e, menu);
        return true;
    }

    // A company material leaf is the same physical procurement in both views.
    // Only the unfiltered KP-order display can lend its actual native origin.
    private (ScopedFinancialBasis Basis,SqlEstimateIdentityOriginal Identity)? CompanySummaryFirstSupplierOffer(
        ScopedSummaryInlineEdit edit,SqlServerCostSummary.SummarySupplierWitness frozen)
    {
        var row=edit.Row;var id=row.PositionId;
        if(_doc.CompanyId is not >0 || !OrdinaryEstimateMoneyOwner || edit.Mode!="kp" || _summarySort!="kp" ||
            !edit.Unfiltered || !ScopedSummaryUnfiltered || edit.MemberIds is not [var member] || member!=id ||
            row is not {Kind:"pos",IsMerged:false,IsTransport:false,IsWork:false,HasKids:false,IsFact:false,
                SupplierMixed:false,SupplierGroupKey:null,SupplierRaw.Length:0} ||
            !VacantSummarySupplier(frozen) || frozen.Source.Length!=0 || !MatchesScopedSummarySupplierRow(row,frozen) ||
            _scopedSummaryFinancial is not {} basis || !FinancialRootBasisCurrent(basis,"summary") ||
            _scopedEstimateIdentity is not {} identity || !ReferenceEquals(edit.Owner,_scopedIdentityCursor) ||
            edit.Data is not {} data || !ReferenceEquals(data,_costSummaryData) ||
            !CostRowPreview.TryGetUniqueById(SummaryDisplayLookup(data).Rows,id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is null || !frozen.MatchesPublishedRow(native) || !SameFinancialRootNativeParent(basis,id,exactAbsentProcurement:true))return null;
        return (basis,identity);
    }

    private async Task SubmitScopedSummarySupplierAsync(ScopedSummaryInlineEdit edit, string input,
        Func<bool>? selectionCurrent = null)
    {
        if (_summarySupplierReadPending || edit.SupplierOriginal is not { } frozen) return;
        var row = edit.Row;
        var position = row.PositionId;
        var company = _doc.CompanyId;
        var session = _scopedSession;
        var window = Window.GetWindow(this);
        bool Current() => selectionCurrent?.Invoke() != false && session == _scopedSession && window is { IsLoaded: true, IsActive: true } &&
            ReferenceEquals(window, Window.GetWindow(this)) && SummaryPanel.IsVisible &&
            ScopedSummaryInlineCurrent(edit, row, edit.Column) &&
            SummaryGrid.ItemsSource is IEnumerable<SummaryRow> visible && visible.Any(r => ReferenceEquals(r, row));
        if (!Current()) return;

        var proposedName = input.Trim();
        if (frozen.IsProcurementAbsent && proposedName.Length == 0) return;
        var exactFacts=frozen.NativeInvoiceFact.HasValue
            ? new[]{new SqlProcurementFieldCommand.SummaryFactWitness(position,frozen.ProcurementId,frozen.NativeInvoiceFact)}
            : null;
        var creationAdmitted = _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) == true;
        var companyFirst=CompanySummaryFirstSupplierOffer(edit,frozen);
        var peers = CaptureFirstSupplierPeers(edit);
        _summarySupplierReadPending = true;
        Action<PendingCellOutcome>? pending = null;
        try
        {
            pending = BeginSummaryDisplay(edit, "supplier", proposedName);
            // Only a deliberate commit incurs a bounded directory read. Reuse
            // the authoritative exact read to prove eligibility, never as a
            // replacement for the user's published supplier/source original.
            var result = await SqlFeedSnapshot.RunOwnedSchema32Async(edit.Connection, edit.Nonce, (conn, tx, token) =>
            {
                if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Supplier, token))
                    throw new SqlWriteDependencyException("Изменился допуск поставщика S-01.");
                SqlProcurementFieldOriginal? original = null;
                SqlMaterialSupplierAbsence? absence = null;
                var others = new Dictionary<long, SqlMaterialSupplierAbsence>();
                if (frozen.IsProcurementAbsent)
                {
                    foreach (var candidate in SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn, tx, edit.Contract,
                        [position, .. peers.Keys], token, projectFirstAssignment: true,
                        projectFirstCompanyAssignment:companyFirst is not null))
                    {
                        if (candidate.PositionId == position) absence = candidate;
                        else if (peers.TryGetValue(candidate.PositionId, out var peer) &&
                            peer.SelectedOriginal.MatchesAbsence(candidate, edit.Cursor.ProtocolEpoch, edit.Contract, peer.Id))
                            others.Add(peer.Id, candidate);
                    }
                    if (absence is null || !frozen.MatchesAbsence(absence, edit.Cursor.ProtocolEpoch, edit.Contract, position))
                        throw new SqlWriteDependencyException("Позиция или отсутствие закупки изменились. Обновите сводную.");
                }
                else
                {
                    original = SqlProcurementFieldOriginal.ReadCurrent(conn, tx, [(edit.Contract, position)],
                        SqlProcurementField.Supplier, schema32Fixture: true, materialSupplier: true).Single();
                    if (original.MaterialCompanyId != company || !frozen.Matches(original, edit.Cursor.ProtocolEpoch, edit.Contract, position))
                        throw new SqlWriteDependencyException("Исходный поставщик или строка закупки изменились. Обновите сводную.");
                    if (exactFacts is not null)
                        SqlProcurementFieldCommand.RequireSummaryLeafSelection(conn,tx,[position],token,exactFacts:exactFacts);
                }
                var directory = proposedName.Length == 0 ? null :
                    SqlSupplierChoice.ReadDirectory(conn, tx, edit.Cursor.ProtocolEpoch, token);
                var createByName = !SqlSupplierChoice.TryResolveDirectoryName(directory, proposedName, out var choice);
                if (createByName && (!creationAdmitted || directory is null ||
                    directory.Any(s => string.Equals(s.Name.Trim(), proposedName, StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidOperationException("Поставщик отсутствует или имя неоднозначно. Проверьте справочник.");
                if (edit.Mode == "sup" && absence is not null && !createByName && choice?.Name != proposedName)
                    throw new InvalidOperationException("Введите новое имя или точное имя существующего поставщика.");
                return (Original: original, Absence: absence, Choice: choice, CreateByName: createByName, Peers: others);
            }, CancellationToken.None);

            if (!Current()) return;
            if (result.Original is { } original && !result.CreateByName &&
                Equals(original.Value.Value, result.Choice?.Id)) return;
            var operation = Guid.NewGuid();
            if(companyFirst is {} offer && result.Absence is {} vacant && result.Choice is {} directoryChoice &&
                string.Equals(directoryChoice.Name,proposedName,StringComparison.Ordinal))
            {
                // Reuse the actual physical company writer, not the grouped
                // Summary creation command which owns a different membership scope.
                var companyWriter=SqlMaterialSupplierCreateCommand.Create(edit.Nonce,vacant,directoryChoice,operation,session);
                var admitted=SqlWriteExecutor.Prepare(companyWriter.Intent,companyWriter);
                var companyNative=SqlMaterialSupplierCreateCommand.CompanyFirstMaterial.Capture(admitted,vacant,offer.Identity,
                    offer.Basis.Original,offer.Basis.FinancialRoots!);
                if(companyNative is null || vacant.CompanyCatalog?.MatchesNative(frozen.CatalogId)!=true || pending is null || _summarySalePreviewOwner is not {Cells.Count:1} companyLabels ||
                    _estimate is not {Locked:false} companyDocument || !Current() || _scopedCellBurst is not null ||
                    !ScopedQueueIntentCurrent(admitted,edit.Connection,edit.Nonce,edit.Owner.ProtocolEpoch))
                    throw new SqlWriteDependencyException("Exact current company supplier root required.");
                var companySource=SummaryGrid.ItemsSource;var companySuppliers=_scopedSummarySuppliers;var companyFilter=_summaryTransportFilterVersion;
                var companyLabelCell=companyLabels.Cells[0];
                bool CompanyOwner()=>SummaryDisplayOwnerCurrent && OrdinaryEstimateMoneyOwner && _summaryMode=="kp" && _summarySort=="kp" &&
                    ScopedSummaryUnfiltered && session==_scopedSession && companyFilter==_summaryTransportFilterVersion &&
                    ReferenceEquals(window,Window.GetWindow(this)) && window is {IsLoaded:true,IsVisible:true} &&
                    ReferenceEquals(companySource,SummaryGrid.ItemsSource) && ReferenceEquals(companyLabels,_summarySalePreviewOwner) && ReferenceEquals(companySuppliers,_scopedSummarySuppliers) &&
                    ReferenceEquals(companySuppliers?.GetValueOrDefault(position),frozen) &&
                    ReferenceEquals(offer.Identity,_scopedEstimateIdentity) && FinancialRootBasisCurrent(offer.Basis,"summary") &&
                    ScopedSummaryInlineAdmissionCurrent(edit) && _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)==true &&
                    _summaryFeedKinds.Contains(SqlProcurementFieldCommand.FixtureKind);
                if(!CompanyOwner())throw new SqlWriteDependencyException("Company supplier owner changed before admission.");
                var companyBurst=new ScopedCellBurst(companyDocument,edit.Owner,edit.Nonce,edit.Connection,null)
                {
                    CostTabOwner=CompanyOwner,CanProjectEstimateMoney=false,CompanyFirstMaterial=companyNative,FinancialRootBasis=offer.Basis,
                    CompanyRows=new(){position},FinancialReservations=new(),LastFinancialReservation=new(),FinancialTextReservations=new(),SummaryPrices=companyLabels
                };
                var companyRecovery=_cellRecovery.Begin([position],"supplier",directoryChoice.Name,row.Name);
                // A owns only its cell label in this fixed-order, unfiltered
                // view. Its receipt must not confirm B's later price preview.
                if(EnqueueScopedBurstInput(companyBurst,position,"supplier",directoryChoice.Name,row.Name,admitted,
                    ()=>CompanyOwner()?companyLabelCell:null,
                    CaptureScopedSummaryAckIdleRow(companyDocument,edit.Owner,[position]),preparedRecovery:companyRecovery))pending=null;
                else
                {
                    const string reason="Company supplier owner changed before FIFO admission.";
                    _cellRecovery.RecordFailure(companyRecovery,false,reason);SetStatus(reason,true);ScheduleCellRecoveryReport();
                }
                return; // the existing typed creation is never submitted twice
            }
            var prepared = result.Absence is { } absence
                ? PrepareFirstSupplier(absence)
                : result.CreateByName ? PrepareNewSupplier() : PrepareKnownSupplier();
            IReadOnlyDictionary<long, CostSummaryRow>? firstLabels = null;
            SummaryMoneyDraft? draft = null;
            if (edit.Data is { } data)
            {
                if (result.Absence is not null && (result.Choice is not null || edit.Mode == "sup"))
                {
                    var selected = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [position] = frozen };
                    if (edit.Mode == "sup")
                    {
                        firstLabels = await Task.Run(() => SummaryFirstSupplierPreview(data, prepared, selected));
                        if (!Current()) return;
                        if (firstLabels is not null) draft = new(firstLabels, true, true, Text: true);
                    }
                    else draft = FirstSummarySupplierDraft(data, prepared, selected);
                }
                else if (result.Original is not null && !result.CreateByName)
                    draft = KnownSummarySupplierDraft(data, prepared,
                        [(position, frozen.ProcurementId, frozen.SupplierId, frozen.SupplierName)],
                        result.Choice?.Id, result.Choice?.Name ?? "");
            }
            if (edit.Mode == "sup" && result.Absence is not null && firstLabels is null)
                throw new SqlWriteDependencyException("Не подтверждён исходный состав закупок. Обновите Сводную.");
            // Peers are only the supplier menu's optimization. An independently
            // witnessed A may also own the existing FIFO when no peer is mounted.
            var knownFirst=edit.Mode=="kp" && edit.Unfiltered && SummarySupplierSelectionDocument &&
                FirstSupplierPeer(row,frozen) && _scopedEstimateIdentity is {} identity &&
                ReferenceEquals(_scopedIdentityCursor,edit.Owner) &&
                prepared.Adapter is SqlMaterialSupplierCreateCommand {IsKnownFirstSummaryRoot:true} firstWriter &&
                firstWriter.MatchesIndependentFirstSummary(identity,
                    new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{position,frozen}},0);
            if ((result.Peers.Count != 0 || knownFirst) && result.Choice is { } known && prepared.Adapter is SqlMaterialSupplierCreateCommand
                { IsKnownFirstSummaryRoot: true } && pending is not null && _summarySalePreviewOwner is { Cells.Count: 1 } labels &&
                draft is not null && _estimate is { Locked: false } document && _scopedCellBurst is null && Current() &&
                ScopedSummaryInlineAdmissionCurrent(edit) && ScopedQueueIntentCurrent(prepared, edit.Connection, edit.Nonce, edit.Owner.ProtocolEpoch))
            {
                var source = SummaryGrid.ItemsSource; var filter = _summaryTransportFilterVersion;
                bool Owns() => SummarySupplierSelectionDocument && !_inlineStagesOn &&
                    window is { IsLoaded: true, IsActive: true } && ReferenceEquals(window, Window.GetWindow(this)) &&
                    session == _scopedSession && filter == _summaryTransportFilterVersion && ReferenceEquals(source, SummaryGrid.ItemsSource) &&
                    ReferenceEquals(edit.Data, _costSummaryData) && ScopedSummaryInlineAdmissionCurrent(edit) &&
                    ReferenceEquals(_scopedSummarySuppliers?.GetValueOrDefault(position), frozen) &&
                    _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) == true &&
                    _summaryFeedKinds.Contains(SqlProcurementFieldCommand.FixtureKind);
                var burst = new ScopedCellBurst(document, edit.Owner, edit.Nonce, edit.Connection, null)
                { CostTabOwner = () => SummaryDisplayCurrent && Owns() };
                if(knownFirst)
                    burst.CostTabReadOwner=()=> SummaryDisplayOwnerCurrent && Owns() &&
                        burst.Accepted is [var first] && first.Id==position && first.Field=="supplier" &&
                        ReferenceEquals(first.Command,prepared) && OwnCellReceipt(burst,first);
                if(result.Peers.Count!=0)_firstSupplierPeers.Add(burst, new(known, peers, result.Peers, labels));
                else burst.SummaryPrices=labels;
                if (EnqueueScopedBurstInput(burst, position, "supplier", known.Name, row.Name, prepared,
                    () => WithSummaryDraft(labels.Cells[0], prepared, draft), CaptureScopedSummaryAckIdleRow(document, edit.Owner, [position])))
                    pending = null;
                return;
            }
            var cellOutcome = pending;
            pending = null; // From handoff on, only the FIFO/readback may settle this display.
            await SubmitScopedCellAsync(prepared, [position], row.Name, "supplier", input,
                ownerBeforeAdmission: () => selectionCurrent?.Invoke() != false && session == _scopedSession && window is { IsLoaded: true, IsActive: true } &&
                    ReferenceEquals(window, Window.GetWindow(this)) && ScopedSummaryInlineAdmissionCurrent(edit) &&
                    ReferenceEquals(_scopedSummarySuppliers?.GetValueOrDefault(position), frozen) &&
                    (!(result.CreateByName || result.Absence is not null) ||
                        _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) == true),
                cellOutcome: outcome => NotifyPendingCellOutcome(cellOutcome, outcome),
                displayAccepted: () =>
                {
                    if (draft is not null && ReferenceEquals(edit.Data, _costSummaryData))
                        cellOutcome = WithSummaryDraft(cellOutcome, prepared, draft);
                });

            SqlWritePreparedCommand PrepareFirstSupplier(SqlMaterialSupplierAbsence absence)
            {
                // Only an exact textual match can take the captured ID route.
                // SQL native collation decides case/whitespace variants under the name-key lock.
                var exactChoice = string.Equals(result.Choice?.Name, proposedName, StringComparison.Ordinal)
                    ? result.Choice : null;
                var command = SqlMaterialSupplierCreateCommand.CreateSummary(edit.Nonce, absence, frozen.CatalogId,
                    exactChoice, proposedName, operation, session, exactFirstName: edit.Mode == "sup" && result.CreateByName);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }

            SqlWritePreparedCommand PrepareNewSupplier()
            {
                var command = SqlMaterialSupplierCreateCommand.ReassignSummaryByName(edit.Nonce, result.Original!,
                    proposedName, operation, session,exactFacts);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }

            SqlWritePreparedCommand PrepareKnownSupplier()
            {
                var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(edit.Nonce, [result.Original!],
                    operation, session, result.Choice, Guid.NewGuid(), groups: [], summarySingleton: true,exactFacts:exactFacts);
                var writer = SqlWriteExecutor.Prepare(command.Intent, command);
                if(edit.Mode=="kp" && edit.Unfiltered && SummarySupplierSelectionDocument)
                    CaptureSupplierHandoff(writer,[result.Original!],
                        new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{[position]=frozen},result.Choice,proposedName,edit.Data);
                return writer;
            }
        }
        catch (Exception ex)
        {
            if (Current()) SetStatus("Поставщик не сохранён: " + ex.Message, true);
        }
        finally
        {
            NotifyPendingCellOutcome(pending, PendingCellOutcome.Rejected); // Includes no-op, moved selection and lookup failure.
            _summarySupplierReadPending = false;
        }
    }

    // The accepted write already owns its native inputs. Only the detached filter/group
    // frame needs to resolve their displayed rows; cancelling it never cancels the write.
    private static SummaryMoneyDraft KnownSummarySupplierDraft(CostSummaryData data, SqlWritePreparedCommand prepared,
        IEnumerable<(long Position, long Procurement, long? Supplier, string? Before)> selected, long? supplier, string name) =>
        DeferredSummaryText(token =>
            SqlServerCostSummary.PreparedSummarySupplierRows(data, prepared.Intent.Changes, selected, supplier, name, token));

    private static SummaryMoneyDraft FirstSummarySupplierDraft(CostSummaryData data, SqlWritePreparedCommand prepared,
        IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness> selected) =>
        DeferredSummaryText(token =>
            SummaryFirstSupplierPreview(data, prepared, selected, token: token));

    internal sealed record SummarySupplierTarget(long Id, SummaryRow Row,
        SqlServerCostSummary.SummarySupplierWitness SelectedOriginal);

    private bool SummarySupplierSelectionDocument => _doc is
        { Kind: "kp", Locked: false, IsStage: false, StageRest: false, IsKpArchived: false,
          BaseContractId: null, CompanyId: null, LegalIdentity: { AgreementId: null, CompanyId: null } };

    internal static bool SameFirstSupplierMember(SummaryRow group, SqlServerCostSummary.SummarySupplierWitness member,bool allowExistingFact=false) =>
        group is { Kind: "pos", PositionId: 0, IsMerged: true, IsWork: false, HasKids: false,
            IsTransport: false, SupplierGroupKey: null } && (!group.IsFact || allowExistingFact) &&
        IndependentSummarySupplier(member,allowExistingFact) && (group.SupplierMixed || group.SupplierRaw == (member.SupplierName ?? "")) &&
        member is { SystemId: > 0, ObjectId: > 0, PositionName: not null, Unit: not null } &&
        MaterialsMerge.IdentityKey(group.Name, group.Unit) == MaterialsMerge.IdentityKey(member.PositionName, member.Unit);

    internal static SummarySupplierTarget[]? CaptureFirstSummaryGroups(SummaryRow[] selection,
        IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness> native)
    {
        const int max = SqlProcurementFieldCommand.MaxOwnedPositions;
        if (selection.Length is < 1 or > max / 2) return null;
        var ids = new HashSet<long>();
        var keys = new HashSet<(string Name, string Unit)>();
        var members = new List<SummarySupplierTarget>();
        foreach (var group in selection)
        {
            if (group.MemberIds.Length < 2 || group.MemberIds.Length > max - members.Count ||
                !keys.Add(MaterialsMerge.IdentityKey(group.Name, group.Unit))) return null;
            bool hasFact=false;
            foreach (var id in group.MemberIds)
            {
                if (id <= 0 || !ids.Add(id) || !native.TryGetValue(id, out var member) ||
                    !SameFirstSupplierMember(group, member,allowExistingFact:true)) return null;
                hasFact|=member.NativeInvoiceFact.HasValue;
                members.Add(new(id, group, member));
            }
            // Merge uses OR across the native member facts, including real zero.
            if(group.IsFact!=hasFact) return null;
        }
        return FitsSummarySupplierSelection(members) ? members.ToArray() : null;
    }

    private static bool FitsSummarySupplierSelection(IReadOnlyCollection<SummarySupplierTarget> targets)
    {
        var missing = targets.Count(t => t.SelectedOriginal.IsProcurementAbsent);
        var hasFacts=targets.Any(t=>t.SelectedOriginal.NativeInvoiceFact.HasValue);
        // All-existing facts retain the same native supplier assignment and
        // exact fact evidence as mixed creation, without a new procurement.
        return missing == 0 ? !hasFacts || SqlMaterialSupplierCreateCommand.FitsFactReassignmentScope(targets.Count)
            : SqlMaterialSupplierCreateCommand.FitsCreationScope(targets.Count - missing, missing,hasFacts);
    }

    private SummarySupplierTarget[]? CaptureScopedSummarySupplierSelection(SummaryRow[] selection)
    {
        if (_summaryMode == "same")
        {
            if (!SummarySupplierSelectionDocument ||
                _summarySupplierReadPending || _scopedWritePending || _estimate is not { Locked: false } doc ||
                !ScopedSummaryInputReady(doc) || _scopedSummarySuppliers is not { } native ||
                _summaryFeedKinds?.Contains(SqlProcurementFieldCommand.FixtureKind) != true) return null;
            var groups=CaptureFirstSummaryGroups(selection,native);
            return groups is not null && (_summaryFeedKinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) ||
                groups.All(t=>!t.SelectedOriginal.IsProcurementAbsent) && groups.Any(t=>t.SelectedOriginal.NativeInvoiceFact.HasValue))
                    ? groups : null;
        }
        if (_summaryMode is not ("kp" or "sup") || _scopedReadNonce is null || _summarySupplierReadPending || _scopedWritePending ||
            !SummarySupplierSelectionDocument || selection.Length is < 2 or > SqlProcurementFieldCommand.MaxOwnedPositions)
            return null;
        var seen = new HashSet<long>();
        var result = new SummarySupplierTarget[selection.Length];
        for (var i = 0; i < selection.Length; i++)
        {
            var row = selection[i];
            if (ScopedSummarySupplierOriginal(row,allowExistingFact:true) is not { Form: "" or "kp" } original ||
                !seen.Add(row.PositionId)) return null; // never silently skip any selected row
            result[i] = new(row.PositionId, row, original);
        }
        return FitsSummarySupplierSelection(result) ? result : null;
    }

    private (ScopedCellBurst Burst,SqlEstimateIdentityCommand.IndependentRootInput Prior,SummarySupplierTarget[] Targets)?
        PendingFirstSummarySupplierSelection(SummaryRow[] selection)
    {
        if(selection.Length is <1 or >SqlProcurementFieldCommand.MaxOwnedPositions || _summaryMode!="kp" ||
            !SummarySupplierSelectionDocument || !ScopedSummaryUnfiltered || !SummaryDisplayCurrent || _summaryReadOnlyShape ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            _scopedCellBurst is not {Running:true,Accepted:[var prior],SupersededOwnRead:null} burst ||
            prior.Completion.IsCompleted || prior.Field is not ("qty" or "price" or "purchase_price") || !DirectInput(prior.Command) ||
            !ScopedCellBurstCurrent(burst,"summary") || IndependentRootPrefix(burst,"summary") is not [var proof] ||
            _scopedSummarySuppliers is not {} native || _costSummaryData is null ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || !cursor.IsCompletedContinuationOf(burst.Cursor) ||
            cursor.Version!=burst.Cursor.Version || _summaryFeedObserved is not {IsPartial:false} observed ||
            observed.Version!=cursor.Version || !observed.IsCompletedContinuationOf(cursor) ||
            _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)!=true ||
            _summaryFeedKinds.Contains(SqlProcurementFieldCommand.FixtureKind)!=true ||
            _scopedFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)!=true ||
            _scopedFeedKinds.Contains(SqlProcurementFieldCommand.FixtureKind)!=true || HasGridEdit(SummaryGrid))return null;
        var targets=new List<SummarySupplierTarget>(selection.Length);var ids=new HashSet<long>();
        foreach(var row in selection)
        {
            if(row.PositionId==prior.Id || !ids.Add(row.PositionId) || !SummaryGrid.Items.Contains(row) ||
                !native.TryGetValue(row.PositionId,out var w) || !FirstSupplierPeer(row,w) ||
                !SummarySupplierLeafMode("kp",true,row,w))return null;
            targets.Add(new(row.PositionId,row,w));
        }
        return FitsSummarySupplierSelection(targets)?(burst,proof,targets.ToArray()):null;
    }

    private bool OpenPendingFirstSummarySupplier(ContextMenuEventArgs e)
    {
        if(!_scopedWritePending || _summarySupplierReadPending || _scopedCellBurst is null)return false;
        if(ContextMenuTarget.SelectCellRow<SummaryRow>(SummaryGrid,e) is not {} hit)return false;
        var rows=GridSelectionScope.Rows(SummaryGrid).OfType<SummaryRow>().ToArray();
        if(PendingFirstSummarySupplierSelection(rows) is not {} held)return false;
        e.Handled=true;
        var source=SummaryGrid.ItemsSource;var data=_costSummaryData;var visit=_summaryFeedVisit;var load=_summaryLoadVersion;
        var filter=_summaryTransportFilterVersion;var session=_scopedSession;
        bool Owner()=>ReferenceEquals(source,SummaryGrid.ItemsSource) && ReferenceEquals(data,_costSummaryData) &&
            visit==_summaryFeedVisit && load==_summaryLoadVersion && filter==_summaryTransportFilterVersion && session==_scopedSession &&
            !HasGridEdit(SummaryGrid) && ContextMenuTarget.MenuScopeCurrent(SummaryGrid,rows,hit);
        var menu=new ContextMenu();var item=new MenuItem{Header=rows.Length==1?"Поставщик для позиции…":$"Поставщик для выбранных ({rows.Length})…"};
        item.Click+=async (_,_)=>
        {
            if(Owner())await ApplyScopedSummarySupplierSelectionAsync(held.Targets,hit,Owner,held.Burst);
        };
        menu.Items.Add(item);ContextMenuTarget.OpenRowMenu(SummaryGrid,e,menu);return true;
    }

    private Action<PendingCellOutcome>? BeginPendingSummarySupplierLabels(ScopedCellBurst burst,SummaryRow[] rows,string name,Func<bool> current)
    {
        if(!current())return null;
        if(burst.SummaryPrices is null)
        {
            if(_summarySalePreviewOwner is not null || BeginSummaryDisplay(rows,"supplier",name,current) is not {} initial)return null;
            burst.SummaryPrices=_summarySalePreviewOwner;
            return outcome=>initial(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
        }
        var owner=burst.SummaryPrices;
        if(!ReferenceEquals(owner,_summarySalePreviewOwner))return null;
        var labels=new List<Action<PendingCellOutcome>>(rows.Length);
        foreach(var row in rows)
        {
            labels.Add(row.BeginSalePricePreview(name,"supplier"));
            if(!ReferenceEquals(owner,_summarySalePreviewOwner) || !current())
            {foreach(var label in labels)label(PendingCellOutcome.Rejected);return null;}
        }
        owner.Cells.AddRange(labels);
        return outcome=>{foreach(var label in labels)label(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);};
    }

    private async Task ApplyScopedSummarySupplierSelectionAsync(SummarySupplierTarget[] batch, SummaryRow hit,
        Func<bool> menuOwnerCurrent,ScopedCellBurst? pendingBurst=null)
    {
        if (_summarySupplierReadPending || _estimate is not { Locked: false } estimate ||
            _scopedReadNonce is not { } nonce || _scopedSummaryCursor is not { IsPartial: false } cursor ||
            _summaryFeedObserved is not { IsPartial: false } observed || _scopedSummarySuppliers is not { } originals)
            return;
        var window = Window.GetWindow(this);
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var revision = _serverRevision;
        var session = _scopedSession;
        var filter = _summaryTransportFilterVersion;
        var same = _summaryMode == "same";
        var rows = batch.Select(t => t.Row).Distinct<SummaryRow>(ReferenceEqualityComparer.Instance).ToArray();
        var groups = same ? batch.GroupBy<SummarySupplierTarget,SummaryRow>(t=>t.Row,ReferenceEqualityComparer.Instance)
            .Select(g=>(Row:g.Key, Key:MaterialsMerge.IdentityKey(g.First().SelectedOriginal.PositionName,g.First().SelectedOriginal.Unit),
                Ids:g.Select(t=>t.Id).ToArray(),Fact:g.Any(t=>t.SelectedOriginal.NativeInvoiceFact.HasValue))).ToArray() : [];
        if (same && !groups.Any(g => ReferenceEquals(g.Row,hit))) return;
        var witnesses = batch.Select(row => (row.Id, row.SelectedOriginal)).ToArray();
        var ids = witnesses.Select(row => row.Id).ToArray();
        var missing = witnesses.Where(target => target.SelectedOriginal.IsProcurementAbsent).ToArray();
        var existing = witnesses.Where(target => !target.SelectedOriginal.IsProcurementAbsent).ToArray();
        var firstAssignment = missing.Length == batch.Length;
        var hasFacts=existing.Any(target=>target.SelectedOriginal.NativeInvoiceFact.HasValue);
        var exactFacts=hasFacts ? existing.Select(t=>new SqlProcurementFieldCommand.SummaryFactWitness(t.Id,
            t.SelectedOriginal.ProcurementId,t.SelectedOriginal.NativeInvoiceFact)).ToArray() : null;
        var mode = _summaryMode;
        var groupedSelection = mode == "sup" || same;
        if (mode is not ("kp" or "sup" or "same") || !FitsSummarySupplierSelection(batch))
            return;
        var mixedAssignment = missing.Length != 0 && !firstAssignment;
        var parked = pendingBurst is null && same && mixedAssignment && hasFacts && rows.Length == 1
            ? CaptureMixedSummaryDraft(hit,ids) : null;
        var groupKeys = same ? groups.Select(g => g.Key).ToArray() : null;
        var allowNewName = (missing.Length != 0 || batch.Length <= SqlMaterialSupplierCreateCommand.MaxMaterialsReassignmentPositions) &&
            _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) == true;
        var requiresCreation = missing.Length != 0;

        // The shared writer sets its own busy flag before rechecking this
        // witness. Only Ready(), not the FIFO owner fence, checks writer idle.
        bool OwnerCurrent() => !_detached && !_serverConflict && !_summaryLoading && !_summaryBusy &&
            !_summarySearchDirty && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending &&
            _summaryDeferredRows is null && _visibleEstimateMode == "summary" && _summaryMode == mode &&
            SummarySupplierSelectionDocument && window is { IsLoaded: true, IsVisible: true } &&
            ReferenceEquals(window, Window.GetWindow(this)) && ReferenceEquals(estimate, _estimate) &&
            session == _scopedSession && revision == _serverRevision && filter == _summaryTransportFilterVersion &&
            ReferenceEquals(cursor, _scopedSummaryCursor) && ReferenceEquals(originals, _scopedSummarySuppliers) &&
            (_summaryFeedObserved is { } current && current.Version == observed.Version &&
                current.IsCompletedContinuationOf(observed)) &&
            _summaryFeedKinds?.Contains(SqlProcurementFieldCommand.FixtureKind) == true &&
            (!requiresCreation || _summaryFeedKinds?.Contains(SqlMaterialSupplierCreateCommand.FixtureKind) == true) &&
            menuOwnerCurrent() && ContextMenuTarget.MenuScopeCurrent(SummaryGrid, rows, hit) &&
            (!same || groups.All(g => g.Row.MemberIds.AsSpan().SequenceEqual(g.Ids) &&
                g.Key == MaterialsMerge.IdentityKey(g.Row.Name,g.Row.Unit) && g.Row.IsFact==g.Fact)) &&
            batch.All(target => ReferenceEquals(originals.GetValueOrDefault(target.Id), target.SelectedOriginal) &&
                (same ? SameFirstSupplierMember(target.Row, target.SelectedOriginal,hasFacts)
                      : target.Row.PositionId == target.Id && SummarySupplierLeafMode(mode, true, target.Row, target.SelectedOriginal,hasFacts)));
        bool Ready() => (!HasGridEdit(SummaryGrid) || parked is not null && MixedDraftStillEditing(parked)) &&
            (parked is null || !parked.Interrupted && MixedDraftCellCurrent(parked)) && OwnerCurrent() && (pendingBurst is null
            ? !_scopedWritePending && ScopedSummaryInputReady(estimate)
            : firstAssignment && PendingFirstSummarySupplierSelection(rows) is {} live && ReferenceEquals(live.Burst,pendingBurst) &&
                live.Targets.Length==batch.Length && live.Targets.Zip(batch).All(pair=>pair.First.Id==pair.Second.Id &&
                    ReferenceEquals(pair.First.Row,pair.Second.Row) && ReferenceEquals(pair.First.SelectedOriginal,pair.Second.SelectedOriginal)));

        if (!Ready()) return;

        _summarySupplierReadPending = true;
        Action<PendingCellOutcome>? pending = null;
        void CellMoved(object? sender,EventArgs args)
        {
            if (parked is not null && (!ReferenceEquals(SummaryGrid.CurrentCell.Item,parked.Edit.Row) ||
                !ReferenceEquals(SummaryGrid.CurrentCell.Column,parked.Edit.Column))) parked.Interrupted=true;
        }
        try
        {
            if (parked is not null)
            {
                if (!MixedDraftStillEditing(parked)) return;
                _mixedSummaryDraft=parked;
                SummaryGrid.CurrentCellChanged+=CellMoved;
                // Cancel, never commit, the label before opening the supplier modal.
                parked.Suspended=true;
                if (!SummaryGrid.CancelEdit(DataGridEditingUnit.Cell)) return;
                if (!GridEditInteraction.FinishIdleRowEdit(SummaryGrid,()=>MixedDraftCellCurrent(parked)) || !Ready()) return;
            }
            var currentNames = batch.Select(row => row.SelectedOriginal.SupplierName ?? "").Distinct(StringComparer.Ordinal).ToArray();
            var dialog = new PromptDialog("Поставщик",
                same ? $"Поставщик для {groups.Length} групп ({batch.Length} позиций). " +
                    (allowNewName ? "Можно ввести новое имя." : "Выберите поставщика из справочника.") :
                groupedSelection && firstAssignment ? $"Первое назначение для {batch.Length} выбранных позиций. Введите новое имя или точное имя из справочника." :
                mixedAssignment ? $"Поставщик для {batch.Length} позиций. Для {missing.Length} строк создастся закупка. Можно ввести новое имя." :
                    firstAssignment ? $"Первое назначение для {batch.Length} позиций. Введите имя поставщика, можно нового." :
                    allowNewName ? $"Поставщик для {batch.Length} позиций. Можно ввести новое имя; пустое поле — снять назначение." :
                        $"Поставщик для {batch.Length} позиций. Введите существующее имя; пустое поле — снять назначение.",
                currentNames.Length == 1 ? currentNames[0] : "", allowDefault: false) { Owner = window };
            var supplierNames = SummaryRecs.Select(row => row.Supplier).ToArray();
            dialog.EnableSupplierCompletion(supplierNames, initialRows: 32);
            if (dialog.ShowDialog() != true) return;
            var input = dialog.Value.Trim();
            if ((firstAssignment || mixedAssignment) && input.Length == 0) return;
            if (input.Length > SqlServerSuppliers.NameLimit)
                throw new InvalidOperationException("Слишком длинное имя поставщика.");
            if (!Ready()) throw new SqlWriteDependencyException("Изменилось выделение. Откройте меню снова.");
            if (input.Length == 0 && MessageBox.Show(window,
                $"Убрать поставщика у {batch.Length} позиций?", "Очистка поставщика",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!Ready()) throw new SqlWriteDependencyException("Изменилось выделение. Откройте меню снова.");

            // An exact already-published name may be shown immediately. Directory-only
            // input gets its label after native resolution; neither label is a write original.
            if (pendingBurst is null && (!same || supplierNames.Contains(input, StringComparer.Ordinal)))
                pending = BeginSummaryDisplay(rows, "supplier", input, OwnerCurrent);
            if (parked is not null) parked.LookupStarted=true;
            var capturedData = _costSummaryData;
            IReadOnlyDictionary<long, CostSummaryRow>? labels = null;
            string? resolvedName = null;
            long? resolvedId = null;
            IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness>? firstWitnesses = null;
            var prepared = await Task.Run(() =>
            {
                var captured = SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection, nonce, (conn, tx, token) =>
                {
                    _ = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, observed, out _, SqlPositionFeedFields.Supplier);
                    if (firstAssignment || mixedAssignment)
                    {
                        var absences = SqlPlainPositionRead.ReadMaterialSupplierAbsence(conn, tx, contract,
                            missing.Select(target => target.Id).ToArray(), token, projectFirstAssignment: true)
                            .ToDictionary(row => row.PositionId);
                        if (absences.Count != missing.Length || missing.Any(target =>
                            !absences.TryGetValue(target.Id, out var row) ||
                            !target.SelectedOriginal.MatchesAbsence(row, cursor.ProtocolEpoch, contract, target.Id)))
                            throw new SqlWriteDependencyException("Изменились позиция или отсутствие закупки. Обновите сводную.");
                        var firstDirectory = SqlSupplierChoice.ReadDirectory(conn, tx, cursor.ProtocolEpoch, token)
                            ?? throw new SqlWriteDependencyException("Недоступен полный справочник поставщиков.");
                        if (!SqlSupplierChoice.TryResolveDirectoryName(firstDirectory, input, out var known) &&
                            firstDirectory.Any(item => string.Equals(item.Name.Trim(), input, StringComparison.OrdinalIgnoreCase)))
                            throw new SqlWriteDependencyException("Имя поставщика неоднозначно. Проверьте справочник.");
                        var exact = pendingBurst is not null ? known : string.Equals(known?.Name, input, StringComparison.Ordinal) ? known : null;
                        var chosenName=exact?.Name??input;
                        if(mixedAssignment && exact is not null) resolvedName=exact.Name;
                        if (groupedSelection && exact is null && (known is not null || !allowNewName))
                            throw new SqlWriteDependencyException("Введите новое имя или точное имя существующего поставщика.");
                        var creationTargets = missing.Select(target => (absences[target.Id], target.SelectedOriginal.CatalogId)).ToArray();
                        var create = mixedAssignment
                            ? SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, ReadExisting().ToArray(),
                                creationTargets, exact, input, Guid.NewGuid(), session, wideMaterials: true, sameGroups: groupKeys,exactFacts:exactFacts)
                            : pendingBurst is not null && creationTargets.Length==1
                                ? SqlMaterialSupplierCreateCommand.CreateSummary(nonce,creationTargets[0].Item1,creationTargets[0].CatalogId,
                                    exact,chosenName,Guid.NewGuid(),session,exactFirstName:exact is null)
                                : SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce, creationTargets,
                                    exact, chosenName, Guid.NewGuid(), session, exactFirstName: exact is null && (pendingBurst is not null || groupedSelection || batch.Length > SqlProcurementFieldCommand.MaxPositions),
                                    sameGroups: groupKeys);
                        if (same && firstAssignment) create.RequireFirstSummaryGroup(conn, tx);
                        if(hasFacts) create.RequireMixedSummaryFactSnapshot(conn,tx,token);
                        return SqlWriteExecutor.Prepare(create.Intent, create);
                    }
                    var native = ReadExisting();
                    var directory = input.Length == 0 ? null : SqlSupplierChoice.ReadDirectory(conn, tx, cursor.ProtocolEpoch, token);
                    if (!SqlSupplierChoice.TryResolveDirectoryName(directory, input, out var choice))
                    {
                        if (!allowNewName || directory is null ||
                            directory.Any(item => string.Equals(item.Name.Trim(), input, StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidOperationException("Назначение возможно только для однозначного имени из справочника.");
                        var typed = SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(nonce, native.ToArray(),
                            input, Guid.NewGuid(), session, groupKeys,exactFacts);
                        if(hasFacts) typed.RequireMixedSummaryFactSnapshot(conn,tx,token);
                        return SqlWriteExecutor.Prepare(typed.Intent, typed);
                    }
                    if (native.All(row => Equals(row.Value.Value, choice?.Id))) return null;
                    resolvedName = choice?.Name ?? "";
                    resolvedId = choice?.Id;
                    var command = SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce, native,
                        Guid.NewGuid(), session, choice, Guid.NewGuid(), groupKeys,exactFacts);
                    if(hasFacts) command.RequireSummaryFactSnapshot(conn,tx,token);
                    var writer=SqlWriteExecutor.Prepare(command.Intent, command);
                    if(mode=="kp")
                        CaptureSupplierHandoff(writer,native,existing.ToDictionary(t=>t.Id,t=>t.SelectedOriginal),choice,input,capturedData);
                    return writer;

                    IReadOnlyList<SqlProcurementFieldOriginal> ReadExisting()
                    {
                        var current = SqlProcurementFieldOriginal.ReadCurrent(conn, tx,
                            existing.Select(target => ((long)contract, target.Id)).ToArray(),
                            SqlProcurementField.Supplier, schema32Fixture: true, materialSupplier: true);
                        var byId = current.ToDictionary(row => row.PositionId);
                        if (byId.Count != existing.Length || existing.Any(target => !byId.TryGetValue(target.Id, out var row) ||
                            row.MaterialCompanyId is not null || !target.SelectedOriginal.Matches(row, cursor.ProtocolEpoch, contract, target.Id)))
                            throw new SqlWriteDependencyException("Изменились поставщик или строка закупки. Обновите сводную.");
                        return current;
                    }
                }, CancellationToken.None);
                if (firstAssignment && captured is not null && capturedData is not null)
                {
                    firstWitnesses = witnesses.ToDictionary(t => t.Id, t => t.SelectedOriginal);
                    if (groupedSelection || pendingBurst is not null)
                        labels = SummaryFirstSupplierPreview(capturedData, captured, firstWitnesses, groupedSelection: groupedSelection || firstWitnesses.Count>1);
                }
                if ((groupedSelection || pendingBurst is not null) && firstAssignment && labels?.Count != ids.Length)
                    throw new SqlWriteDependencyException("Не подтверждён весь состав выбранных закупок. Обновите Сводную.");
                return captured;
            });
            if (prepared is null) return;
            requiresCreation = prepared.Adapter is SqlMaterialSupplierCreateCommand;
            if (!Ready())
            {
                if (!_detached && ReferenceEquals(estimate, _estimate))
                {
                    const string message = "Изменились данные или выделение, поставщик не отправлен.";
                    _cellRecovery.RecordFailure(_cellRecovery.Begin(ids, "supplier", input, "Поставщик выбранных позиций"),
                        false, message);
                    SetStatus(message, true);
                }
                return;
            }
            if(pendingBurst is not null)
            {
                var recovery=_cellRecovery.Begin(ids,"supplier",input,"Поставщик выбранных позиций");
                if(firstWitnesses is null || labels is null || labels.Count!=ids.Length ||
                    PendingFirstSummarySupplierSelection(rows) is not {} live || !ReferenceEquals(live.Burst,pendingBurst) ||
                    !live.Prior.CanPrecedeFirstSummarySupplier(prepared,firstWitnesses) ||
                    !ScopedQueueIntentCurrent(prepared,pendingBurst.Connection,pendingBurst.Nonce,pendingBurst.Cursor.ProtocolEpoch) || !Ready() ||
                    !EnqueueScopedBurstInput(pendingBurst,ids[0],"supplier",input,"Поставщик выбранных позиций",prepared,()=>
                    {
                        if(!OwnerCurrent() || !ReferenceEquals(capturedData,_costSummaryData))return null;
                        var cell=BeginPendingSummarySupplierLabels(pendingBurst,rows,labels.Values.First().Supplier,OwnerCurrent);
                        return cell is null?null:WithSummaryDraft(cell,prepared,new(labels,true,true,Text:true));
                    },CaptureScopedSummaryAckIdleRow(estimate,pendingBurst.Cursor,ids),preparedRecovery:recovery))
                {
                    const string reason="Исходный состав закупок изменился; поставщик не отправлен.";
                    _cellRecovery.RecordFailure(recovery,false,reason);SetStatus(reason,true);
                }
                return;
            }
            if (same && pending is null) pending = BeginSummaryDisplay(rows, "supplier", input, OwnerCurrent);
            // Mixed creation previously painted only the group label, leaving
            // the displayed physical rows and grouped/filter image unchanged
            // until the SQL reply. Use the same detached projection worker;
            // only the known canonical choice and the complete native before
            // image can supply an exact pending frame.
            SummaryMoneyDraft? draft = mixedAssignment && resolvedName is not null && capturedData is not null &&
                prepared.Adapter is SqlMaterialSupplierCreateCommand {IsSummaryMixed:true} mixed
                ? DeferredSummaryText(token=>mixed.PreviewMixedSummaryRows(capturedData,
                    witnesses.ToDictionary(t=>t.Id,t=>t.SelectedOriginal),token)) :
                labels is not null ? new(labels, true, true, Text: true) :
                !groupedSelection && firstWitnesses is not null && capturedData is not null ? FirstSummarySupplierDraft(capturedData, prepared, firstWitnesses) :
                resolvedName is not null && capturedData is not null
                    ? KnownSummarySupplierDraft(capturedData, prepared,
                        witnesses.Select(t => (t.Id, t.SelectedOriginal.ProcurementId, t.SelectedOriginal.SupplierId,
                            t.SelectedOriginal.SupplierName)), resolvedId, resolvedName) : null;
            var cellOutcome = pending;
            pending = null;
            if (parked is not null) parked.Command=prepared;
            await SubmitScopedCellAsync(prepared, ids, "Поставщик выбранных позиций", "supplier", input,
                ownerBeforeAdmission: () => OwnerCurrent() && (parked is null || !parked.Interrupted && MixedDraftCellCurrent(parked)), cellOutcome: outcome => NotifyPendingCellOutcome(cellOutcome, outcome),
                displayAccepted: () =>
                {
                    if (draft is not null && ReferenceEquals(capturedData, _costSummaryData))
                        cellOutcome = WithSummaryDraft(cellOutcome, prepared, draft);
                });
        }
        catch (Exception ex)
        {
            if (!_detached && ReferenceEquals(estimate, _estimate) && _visibleEstimateMode == "summary")
                SetStatus("Поставщик не сохранён: " + ex.Message, true);
        }
        finally
        {
            NotifyPendingCellOutcome(pending, PendingCellOutcome.Rejected);
            _summarySupplierReadPending = false;
            if (parked is not null)
            {
                SummaryGrid.CurrentCellChanged-=CellMoved;
                FinishMixedSummaryDraft(parked);
            }
        }
    }
}
