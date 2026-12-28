using GmcSmeta.Core.Db;
using RootInput = GmcSmeta.Core.Db.SqlEstimateIdentityCommand.IndependentRootInput;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static bool HasDirectColorPrefix(ScopedCellBurst burst) =>
        burst.FinancialRootBasis is null &&
        burst.Accepted.FirstOrDefault()?.Command.Adapter is (SqlSchema32NoteCommand { IsDirectEstimateColor: true } or
            SqlSchema32NoteCommand { IsIndependentEstimatePalette: true });

    private static bool HasCompanyColorReservation(ScopedCellBurst burst) =>
        burst.FinancialRootBasis is not null && burst.FinancialTextReservations?.Keys.Any(k=>k.Field=="cost_color")==true;

    private bool CanEditAfterCompanyColor(ScopedCellBurst burst, EditableEstimateRow row,string? field) =>
        PhysicalRootMoneyView && _visibleEstimateMode=="estimate" &&
        (field is ("qty" or "price" or "purchase_price" or "work_price") ||
            field is ("note" or "name" or "unit") && burst.FinancialTextReservations is {Count:1} && burst.CompanyRows?.Contains(row.Id)!=true) &&
        row is { IsVirtual:false, IsSystem:false, IsGroup:false, IsSub:false,
            IsAreaSummary:false, OutOfKp:false, Source.ParentPositionId:null } &&
        ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) &&
        burst.FinancialTextReservations?.ContainsKey(((long)row.Id,"cost_color"))!=true;

    private bool FinancialRootColorEditorReady(EditableEstimateRow row,out ScopedFinancialBasis? basis,out SqlNoteWriteBaseline? color)
    {
        basis=_scopedEstimateFinancial;color=null;
        return basis is not null && PhysicalRootMoneyView && EstimateTablePanel.IsVisible &&
            row is {IsVirtual:false,IsSystem:false,IsGroup:false,IsSub:false,IsAreaSummary:false,OutOfKp:false,
                Source.ParentPositionId:null} &&
            ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) &&
            _scopedCells?.AdditionalText.TryGetValue((row.Id,"cost_color"),out color)==true &&
            color.IsIndependentCompanyRootColor && color.NoteOwner==basis.Original.Identity &&
            RowColorPalette.Normalize(row.Source.CostColor)==RowColorPalette.Normalize(color.OriginalNote.Value as string) &&
            FinancialRootNoteAvailable(row.Id,"estimate",basis,color);
    }

    private bool CanEditAfterDirectColor(ScopedCellBurst burst, EditableEstimateRow row, string? field) =>
        PhysicalRootMoneyView && _visibleEstimateMode=="estimate" &&
        (field is ("note" or "name" or "unit") || SqlEstimateIdentityCommand.IsPlainTextNumberField(field)) &&
        row is { IsVirtual:false, IsSystem:false, IsGroup:false, IsSub:false,
            IsAreaSummary:false, OutOfKp:false, Source.ParentPositionId:null } &&
        ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) &&
        IndependentRootCandidate(burst,row.Id,field,"estimate");

    // The actual next FIFO slot must still own its disjoint original. Name/unit
    // enqueue directly, whereas the numbers and note use AcceptScopedCellBurst.
    private bool CanAppendAfterDirectColor(ScopedCellBurst burst,SqlWritePreparedCommand prepared,string field) =>
        prepared.Intent.Changes.LastOrDefault()?.Target.Field==field &&
        (prepared.Adapter switch
        {
            SqlPurchasePriceKeyCommand colorNext => colorNext.IsOrdinaryInputLiteral ||
                field=="purchase_price" && colorNext.IsOrdinaryProtectedNumber &&
                prepared.Intent.Changes is [{Target.Field:"formula_purchase_price",Expected.Value:null,Desired.Value:null},_],
            SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true} => field=="note",
            SqlEstimateIdentityCommand => field is "name" or "unit",
            _ => false
        }) && CanAppendIndependentRootInput(burst,prepared,"estimate");

    // Explicit bounded root palettes use one existing atomic command/ticket.
    // All selected originals (including unchanged members) remain reserved.
    private async Task<bool> TryQueueOrdinaryExplicitPaletteAsync(EstimateDocument snapshot, SqlNoteWriteBaseline[] rows, string color,
        IReadOnlyList<string> groupKeys, IReadOnlyList<long> systemIds, Func<bool> current, Func<bool> targetsCurrent)
    {
        if (rows.Length is <2 or >SqlNoteWriteBatchAdapter.MaxIndependentPalettePositions ||
            groupKeys.Count!=0 || systemIds.Count!=0 || !PhysicalRootMoneyView || !OrdinaryEstimateMoneyOwner ||
            _doc.CompanyId is not null || !ReferenceEquals(snapshot,_estimate) || _scopedCursor is not {IsPartial:false} cursor ||
            _scopedReadNonce is not {} nonce || _scopedEstimateIdentity is not {} identity || _scopedCells is not {} cells ||
            !ReferenceEquals(cursor,_scopedIdentityCursor) || _scopedCellBurst is not null ||
            !rows.Any(prior=>!prior.DesiredFromInput(color).Equals(prior.OriginalNote)))return false;
        var worker=rows.Length>SqlNoteWriteBatchAdapter.MaxPositions;
        if(worker && (EstimateGrid.Items.Filter is not null || EstimateGrid.Items.GroupDescriptions?.Count>0))return false;
        var index=RowViewIndex;
        var mounted=new List<EditableEstimateRow>(rows.Length);
        foreach(var prior in rows)
        {
            if(prior.PositionId is <=0 or >int.MaxValue || prior.NumericOwner is not null ||
                !SqlEstimateIdentityCommand.MatchesPlainRootNote(identity,prior,allowDirectColor:true) ||
                index.MountedPosition((int)prior.PositionId) is not {IsVirtual:false,IsSystem:false,IsGroup:false,IsSub:false,
                    IsAreaSummary:false,OutOfKp:false,Source.ParentPositionId:null} row ||
                RowColorPalette.Normalize(row.Source.CostColor)!=RowColorPalette.Normalize(prior.OriginalNote.Value as string))return false;
            mounted.Add(row);
        }
        var ids=rows.Select(o=>o.PositionId).Order().ToArray();
        var targets=ids.ToHashSet();
        if(targets.Count!=ids.Length)return false;
        var connection=_sqlConnectionString;var session=_scopedSession;var operation=Guid.NewGuid();var group=Guid.NewGuid();
        RootInput.Prefix? openingProof=null;
        SqlWritePreparedCommand PreparePalette()
        {
            var command=SqlSchema32NoteCommand.CreateEstimateColor(nonce,rows,operation,session,color,group,
                [],[],independentEstimatePalette:true);
            if(!command.Intent.Changes.Select(c=>c.Target.Id).SequenceEqual(ids))
                throw new SqlWriteDependencyException("Изменился состав цвета позиций. Запись не отправлена.");
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            if(RootInput.CapturePalette(identity,prepared,cells.AdditionalText) is not {} native ||
                (openingProof=RootInput.Prefix.Empty.Append(native)) is null)
                throw new SqlWriteDependencyException("Изменился исходный состав цвета позиций. Запись не отправлена.");
            return prepared;
        }
        void Accept(SqlWritePreparedCommand prepared,Action<PendingCellOutcome>? preview=null)
        {
            var id=ids[0];
            if(!ScopedQueueIntentCurrent(prepared,connection,nonce,cursor.ProtocolEpoch) ||
                openingProof is not {Inputs:[var first]} proof || first.Position!=id ||
                !ReferenceEquals(first.Command,prepared) || !ReferenceEquals(identity,_scopedEstimateIdentity) ||
                !ReferenceEquals(cells,_scopedCells) || !ReferenceEquals(cursor,_scopedIdentityCursor) ||
                rows.Any(o=>!ReferenceEquals(o,cells.AdditionalText.GetValueOrDefault((o.PositionId,"cost_color")))))
                throw new SqlWriteDependencyException("Изменился исходный состав цвета позиций. Запись не отправлена.");
            // Reuse the complete native opening proof from the worker.
            // Admission of every later slot still uses the shared immutable prefix.
            var burst=new ScopedCellBurst(snapshot,cursor,nonce,connection,null)
            {
                AcceptedRootProof=new(identity,cells,proof)
            };
            if(!EnqueueScopedBurstInput(burst,id,"cost_color",color,"Цвет строк",prepared,
                ()=>preview??BeginScopedColorPreview(targets,color,physicalRows:mounted),
                preparedRecovery:_cellRecovery.Begin(ids,"cost_color",color,"Цвет строк")))
                throw new SqlWriteDependencyException("Не удалось поставить цвет позиций в очередь S-01.");
        }
        if(!worker)
        {
            var prepared=PreparePalette();
            if(!current() || !targetsCurrent())throw new SqlWriteDependencyException("Исходные данные изменились.");
            Accept(prepared);
            return true;
        }

        // SaveScopedColorAsync already verified selection membership. Freeze that publication and its
        // physical sources; moving the selection is fine, replacing the source or its rows is not.
        var items=EstimateGrid.ItemsSource;var publication=EstimateGridRowUpdates.PublicationVersionFor(EstimateGrid);
        var itemCount=EstimateGrid.Items.Count;var visit=_scopedEstimateVisit;var metadata=_doc;var revision=_serverRevision;
        var frozen=mounted.Select(row=>(Row:row,Source:row.Source)).ToArray();
        bool Owner() => session==_scopedSession && connection==_sqlConnectionString && nonce==_scopedReadNonce &&
            visit==_scopedEstimateVisit && revision==_serverRevision && ReferenceEquals(metadata,_doc) &&
            ReferenceEquals(snapshot,_estimate) && ReferenceEquals(cursor,_scopedCursor) && ReferenceEquals(identity,_scopedEstimateIdentity) &&
            ReferenceEquals(cursor,_scopedIdentityCursor) && ReferenceEquals(cells,_scopedCells) &&
            ReferenceEquals(items,EstimateGrid.ItemsSource) && publication==EstimateGridRowUpdates.PublicationVersionFor(EstimateGrid) &&
            itemCount==EstimateGrid.Items.Count && EstimateGrid.Items.Filter is null && EstimateGrid.Items.GroupDescriptions?.Count is not >0 &&
            ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            PhysicalRootMoneyView && OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && _scopedCellBurst is null &&
            EstimateTablePanel.IsVisible && EstimateWriteStateCurrent() && !GridEditInteraction.HasActiveCellEditor(EstimateGrid) &&
            ScopedColorReady(snapshot,ids) && frozen.All(p=>ReferenceEquals(index.MountedPosition(p.Row.Id),p.Row) &&
                ReferenceEquals(p.Row.Source,p.Source));
        Action<PendingCellOutcome>? entered=null;
        try
        {
            // The preparation guard ends before the real atomic queue ticket. A disjoint next input
            // can join that same FIFO without waiting for the palette's SQL acknowledgement.
            await RunScopedPalettePreparationAsync(PreparePalette,Owner,prepared=>
            {
                Accept(prepared,entered);
                return Task.CompletedTask;
            },progress:null,beforePreparation:()=>entered=BeginScopedColorPreview(targets,color,physicalRows:mounted));
            return true;
        }
        catch
        {
            NotifyPendingCellOutcome(entered,PendingCellOutcome.Rejected);
            throw;
        }
    }

    // One-row and bounded explicit palettes share the ordinary input owner.
    // Company roots share the financial text lane; selectors,
    // linked and unsupported roots keep the exclusive palette.
    private async Task<bool> TryQueueOrdinaryPhysicalColorAsync(EstimateDocument snapshot, SqlNoteWriteBaseline[] rows, string color,
        IReadOnlyList<string> groupKeys, IReadOnlyList<long> systemIds, Func<bool> current, Func<bool> targetsCurrent)
    {
        if (rows.Length>=2 && await TryQueueOrdinaryExplicitPaletteAsync(snapshot,rows,color,groupKeys,systemIds,current,targetsCurrent))return true;
        if (rows is not [var prior] || groupKeys.Count!=0 || systemIds.Count!=0 ||
            !PhysicalRootMoneyView || !OrdinaryEstimateMoneyOwner ||
            !ReferenceEquals(snapshot,_estimate) || _scopedCursor is not { IsPartial:false } cursor ||
            _scopedReadNonce is not {} nonce || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(cursor,_scopedIdentityCursor) || _scopedCellBurst is not null ||
            prior is not { Schema32Fixture:true, ParentId:null, StageSourceId:null, Field:"cost_color" } ||
            prior.PositionId is <=0 or >int.MaxValue ||
            RowViewIndex.MountedPosition((int)prior.PositionId) is not { IsVirtual:false, IsSystem:false, IsSub:false,
                IsAreaSummary:false, OutOfKp:false, Source.ParentPositionId:null } row ||
            prior.DesiredFromInput(color).Equals(prior.OriginalNote))
            return false;

        if (_doc.CompanyId is >0)
        {
            if (!FinancialRootColorEditorReady(row,out var basis,out var companyColor) ||
                !ReferenceEquals(prior,companyColor))return false;
            if (!current() || !targetsCurrent() ||
                !QueueCompanyRow(row,prior.PositionId,row.Source.Name,color,basis,null,
                    addressedNote:prior,financialField:"cost_color",financialEditorCurrent:targetsCurrent))
                throw new SqlWriteDependencyException("Изменился исходный цвет позиции организации. Запись не отправлена.");
            return true;
        }
        if (_doc.CompanyId is not null || prior.EstimateScalarOnly ||
            !SqlEstimateIdentityCommand.MatchesPlainRootNote(identity,prior,allowDirectColor:true))return false;
        var command=SqlSchema32NoteCommand.Create(nonce,prior,Guid.NewGuid(),_scopedSession,color,requireUnsignedColor:true);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        if (!command.IsDirectEstimateColor || !current() || !targetsCurrent() ||
            !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch) ||
            IndependentRootInput(identity,"estimate",prepared,prior.PositionId,"cost_color") is null)
            throw new SqlWriteDependencyException("Изменился исходный цвет позиции. Запись не отправлена.");
        var burst=new ScopedCellBurst(snapshot,cursor,nonce,_sqlConnectionString,null);
        if (!EnqueueScopedBurstInput(burst,prior.PositionId,"cost_color",color,row.Source.Name,prepared,
            () => BeginScopedColorPreview(new HashSet<long>{prior.PositionId},color,row)))
            throw new SqlWriteDependencyException("Не удалось поставить цвет позиции в очередь S-01.");
        return true;
    }
}
