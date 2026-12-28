using GmcSmeta.Core.Db;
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
    private bool TryQueueOrdinaryExplicitPalette(EstimateDocument snapshot, SqlNoteWriteBaseline[] rows, string color,
        IReadOnlyList<string> groupKeys, IReadOnlyList<long> systemIds, Func<bool> current, Func<bool> targetsCurrent)
    {
        if (rows.Length is <2 or >SqlNoteWriteBatchAdapter.MaxIndependentPalettePositions ||
            groupKeys.Count!=0 || systemIds.Count!=0 || !PhysicalRootMoneyView || !OrdinaryEstimateMoneyOwner ||
            _doc.CompanyId is not null || !ReferenceEquals(snapshot,_estimate) || _scopedCursor is not {IsPartial:false} cursor ||
            _scopedReadNonce is not {} nonce || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(cursor,_scopedIdentityCursor) || _scopedCellBurst is not null ||
            !rows.Any(prior=>!prior.DesiredFromInput(color).Equals(prior.OriginalNote)))return false;
        var mounted=new List<EditableEstimateRow>(rows.Length);
        foreach(var prior in rows)
        {
            if(prior.PositionId is <=0 or >int.MaxValue || prior.NumericOwner is not null ||
                !SqlEstimateIdentityCommand.MatchesPlainRootNote(identity,prior,allowDirectColor:true) ||
                RowViewIndex.MountedPosition((int)prior.PositionId) is not {IsVirtual:false,IsSystem:false,IsSub:false,
                    IsAreaSummary:false,OutOfKp:false,Source.ParentPositionId:null} row ||
                RowColorPalette.Normalize(row.Source.CostColor)!=RowColorPalette.Normalize(prior.OriginalNote.Value as string))return false;
            mounted.Add(row);
        }
        var command=SqlSchema32NoteCommand.CreateEstimateColor(nonce,rows,Guid.NewGuid(),_scopedSession,color,Guid.NewGuid(),
            groupKeys,systemIds,independentEstimatePalette:true);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        var id=command.Intent.Changes[0].Target.Id;
        var ids=command.Intent.Changes.Select(c=>c.Target.Id).ToArray();
        var targets=ids.ToHashSet();
        if(!current() || !targetsCurrent() || !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch) ||
            IndependentRootInput(identity,"estimate",prepared,id,"cost_color") is null)
            throw new SqlWriteDependencyException("Изменился исходный состав цвета позиций. Запись не отправлена.");
        var burst=new ScopedCellBurst(snapshot,cursor,nonce,_sqlConnectionString,null);
        if(!EnqueueScopedBurstInput(burst,id,"cost_color",color,"Цвет строк",prepared,
            ()=>BeginScopedColorPreview(targets,color,physicalRows:mounted),
            preparedRecovery:_cellRecovery.Begin(ids,"cost_color",color,"Цвет строк")))
            throw new SqlWriteDependencyException("Не удалось поставить цвет позиций в очередь S-01.");
        return true;
    }

    // One-row and bounded explicit palettes share the ordinary input owner.
    // Company roots share the financial text lane; larger selections,
    // selectors, linked and unsupported roots keep the exclusive palette.
    private bool TryQueueOrdinaryPhysicalColor(EstimateDocument snapshot, SqlNoteWriteBaseline[] rows, string color,
        IReadOnlyList<string> groupKeys, IReadOnlyList<long> systemIds, Func<bool> current, Func<bool> targetsCurrent)
    {
        if (rows.Length>=2 && TryQueueOrdinaryExplicitPalette(snapshot,rows,color,groupKeys,systemIds,current,targetsCurrent))return true;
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
