using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool HasScopedCatalogInsertCapability =>
        _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) == true &&
        (_scopedFirstSectionOriginal is { RequiresProtectedIdentity: true } ||
         _scopedPositionInsertOriginals?.Values.Any(section => section.RequiresProtectedIdentity) == true);

    private async Task OpenScopedCatalogFromEstimateAsync(bool browseOnly = false)
    {
        if (!CanOpenScopedCatalogFromEstimate() || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial:false } displayed || Window.GetWindow(this) is not MainWindow shell)
        {
            SetStatus(ScopedCatalogInsertUnavailable,true);
            return;
        }

        var connection=_sqlConnectionString;
        var visit=_scopedEstimateVisit;
        var contract=_contractId;
        var objectId=_objectId;
        var document=_doc;
        var estimate=_estimate;
        var session=_scopedSession;
        var anchor=EstimateGrid.SelectedItem as EditableEstimateRow;
        var source=anchor?.Source;
        var originals=_scopedPositionInsertOriginals;
        // A selected component denotes the parent family, not a component
        // insertion: the legacy command adds ordinary rows after that family.
        var parentId=source?.ParentPositionId;
        var placement = parentId is int parent && source is not null
            ? _rows.FirstOrDefault(row => row.Id == parent && row.Source.SystemId == source.SystemId &&
                !row.IsSystem && !row.IsSub && !row.Source.OutOfKp && IsRealCommandRow(row))
            : anchor;
        var placementSource=placement?.Source;
        long? after=placement is { IsSystem:false } ? placement.Id : null;
        var firstSection=_scopedFirstSectionOriginal;
        SqlRootPositionInsertCommand.Original? section=null;
        if (!browseOnly && placement is not null && anchor is { IsVirtual:false, IsAreaSummary:false } && !anchor.Source.OutOfKp &&
            CanStartScopedPositionInsert(anchor) && originals?.TryGetValue(anchor.Source.SystemId,out var candidate)==true &&
            candidate.RequiresProtectedIdentity &&
            (after is null || candidate.Members?.Any(row => row.Id == after && row.ParentId is null && row.Outside == false) == true))
            section=candidate;

        bool Current() => CanOpenScopedCatalogFromEstimate() && ReferenceEquals(Window.GetWindow(this),shell) &&
            visit==_scopedEstimateVisit && nonce==_scopedReadNonce && connection==_sqlConnectionString &&
            contract==_contractId && objectId==_objectId && ReferenceEquals(document,_doc) &&
            _scopedCursor is { IsPartial:false } live && live.IsCompletedContinuationOf(displayed);
        bool SameInsertOwner() => Current() && section is not null && anchor is not null &&
            ReferenceEquals(estimate,_estimate) && ReferenceEquals(originals,_scopedPositionInsertOriginals) &&
            ReferenceEquals(source,anchor.Source) && placement is not null && ReferenceEquals(placementSource,placement.Source) &&
            (ReferenceEquals(anchor,placement) || IsRealCommandRow(placement)) &&
            session==_scopedSession && _scopedStructureIdentity==section.Identity &&
            ReferenceEquals(EstimateGrid.SelectedItem,anchor) && ReferenceEquals(EstimateGrid.CurrentItem,anchor) &&
            EstimateGrid.SelectedItems.Count==1 && CommandSelectionCurrent([anchor]);
        bool BeforeAdmission() => SameInsertOwner() && IsEnabled && IsVisible &&
            !_serverConflict && _publishedEstimateRevision==_serverRevision &&
            !_inlineStagesOn && EstimateWriteStateCurrent() && ScopedOrderViewReady &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind)==true;
        if (!Current()) return;
        if (!browseOnly && section is null && firstSection is not null && IsEmptyScopedDocument(estimate, firstSection))
        {
            await OpenScopedCatalogFirstSectionAsync(shell, connection, nonce, objectId, document, estimate,
                displayed, firstSection, Current);
            return;
        }

        try
        {
            if(section is null || !SameInsertOwner())
            {
                new CatalogWindow(connection,nonce,Current,displayed,() => Current() ? _scopedCursor : null,
                    readOnlyHint:"Только просмотр. Для вставки выберите обычную строку или раздел с защищённым сохранением.")
                    {Owner=shell,Title="Из справочника — просмотр"}.ShowDialog();
                return;
            }
            var observed=displayed;
            async Task<IReadOnlyList<SqlServerWorkspaceNavigation.CatalogEntry>> ReadPage(string search,int skip,int take,
                CancellationToken token)
            {
                if(!SameInsertOwner() || _scopedCursor is not { } live)
                    throw new SqlWriteDependencyException("Изменился исходный раздел.");
                var floor=SqlFeedSnapshot.RequireRecoveryBasis(observed,live)!;
                var page=await SqlServerWorkspaceNavigation.CatalogOwnedPageAsync(connection,nonce,search,skip,take,floor,token,includeEstimateOffer:true);
                if(!SameInsertOwner() || _scopedCursor is not { } current || page.Cursor.IsPartial ||
                    !page.Cursor.IsCompletedContinuationOf(SqlFeedSnapshot.RequireRecoveryBasis(observed,current)!))
                    throw new SqlWriteDependencyException("Снимок справочника изменился.");
                observed=page.Cursor;
                return page.Rows;
            }
            var caption=_rows.FirstOrDefault(r=>r.IsSystem && r.Source.SystemId==section.SystemId)?.Name??section.Name;
            var picker=new CatalogPickerWindow(connection,caption,ReadPage,SameInsertOwner) {Owner=shell};
            if(picker.ShowDialog()!=true || picker.PickedScoped.Count==0 || !BeforeAdmission() ||
                !CanStartScopedPositionInsert(anchor)) return;

            var choices=picker.PickedScoped.ToArray();
            var picks=await SqlRootPositionInsertCommand.CaptureCatalogBatchPicksAsync(connection,nonce,section,
                choices.Select(c=>c.Entry.Id).ToArray(),observed);
            if(!BeforeAdmission() || !CanStartScopedPositionInsert(anchor)) return;
            if(picks.Length!=choices.Length || picks.Where((pick,i)=>!choices[i].Entry.MatchesEstimateOffer(pick)).Any())
                throw new SqlWriteDependencyException("Одна из позиций или её цена изменилась. Весь пакет отменён; выберите позиции заново.");

            var display=ScopedPasteDisplay(BeforeAdmission, checked((int)section.SystemId));
            var prepared=await Task.Run(() =>
            {
                var operation=Guid.NewGuid();
                var command=picks.Length==1
                    ? SqlRootPositionInsertCommand.CreateOwnedCatalogRoot(nonce,section,picks[0],choices[0].Qty,operation,session,after)
                    : SqlRootPositionInsertCommand.CreateOwnedCatalogBatch(nonce,section,
                        picks.Select((pick,i)=>(pick,choices[i].Qty)).ToArray(),operation,session,after);
                display.Prepare(CatalogDisplayRows(picks.Select((pick,i)=>(pick,choices[i].Qty))),command.RootBeforeInsertion);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            });
            if(!BeforeAdmission() || !CanStartScopedPositionInsert(anchor)) return;
            var preview=string.Join("\n",picks.Take(8).Select((pick,i)=>
            {
                var price=Money.Format(Convert.ToDecimal(pick.Price.Value));
                var purchase=pick.PurchasePrice.Value is null ? "не указана" : Money.Format(Convert.ToDecimal(pick.PurchasePrice.Value));
                return $"{pick.Name}: {choices[i].Qty:G} {pick.Unit}. Цена: {price}; закупка: {purchase}.";
            }));
            if(picks.Length>8) preview+=$"\nЕщё позиций: {picks.Length-8}.";
            var targetPlacement=after is null ? "В конец раздела" : $"После позиции «{placement!.Name}» со всеми её комплектующими";
            if(MessageBox.Show(shell,$"Добавить позиций: {picks.Length}\nРаздел: {caption}\n{targetPlacement}\n\n{preview}",
                "Из справочника",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                return;
            if(!BeforeAdmission() || !CanStartScopedPositionInsert(anchor)) return;
            await SubmitScopedEstimateAsync(prepared,"Добавление из справочника","root_position_creation",
                picks.Length==1?picks[0].Name:$"Позиций: {picks.Length}",ownerBeforeAdmission:BeforeAdmission,
                displayAccepted: display.Begin, cellOutcome: display.Settle);
        }
        catch (Exception ex) { if (Current()) SetStatus(ex.Message,true); }
    }
}
