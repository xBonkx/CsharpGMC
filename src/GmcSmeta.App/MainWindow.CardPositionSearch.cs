using CardPositionHit = GmcSmeta.Core.Domain.AgreementPositionSearch.Hit;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private sealed record CardSearchOwner(ObjectRow Object, ObjectDocuments Documents, long Generation,
        string Connection, string? Nonce, SqlWriteFeedCursor? Cursor, string Revision);
    private sealed record SearchAgreement(long Id, string Label, ObjectDocumentCard[] Cards);
    private CardSearchOwner? _cardSearchOwner;
    private readonly GridSearchRequestSlot _cardSearchWork = new();
    private readonly GridSearchRequestSlot _cardSearchOpen = new();

    private void ResetCardPositionSearch(bool keepLayout)
    {
        if (_cardSearchOwner is null && CardSearchBar.Visibility == Visibility.Collapsed) return;
        _cardSearchOwner = null;
        _cardSearchWork.Cancel();
        _cardSearchOpen.Cancel();
        // Invalidate async results now, clear the visible page only at publication.
        if (keepLayout) return;
        CardSearchBar.Visibility = CardSearchResults.Visibility = Visibility.Collapsed;
        CardSearchResults.ItemsSource = CardSearchAgreement.ItemsSource = null;
        CardPositionSearch.Clear();
    }

    private void BindCardPositionSearch(ObjectRow obj, ObjectDocuments docs, string connection,
        string? nonce, SqlWriteFeedCursor? cursor, string revision)
    {
        var groups = docs.Cards.Where(c => c.Estimate.SearchPositions is not null &&
            AgreementPositionSearch.Searchable(c.Document, obj.Id))
            .GroupBy(c => c.Document.LegalIdentity!.AgreementId!.Value)
            .Select(g =>
            {
                var legal = g.First().Document.LegalIdentity!;
                return new SearchAgreement(g.Key, WorkspaceSearchPolicy.AgreementFilterTitle(g.Key,
                    legal.Number, legal.Date), g.ToArray());
            }).ToArray();
        if (groups.Length == 0) return; // No explicit active card: never fall back to an object/name search.
        foreach (var duplicate in groups.Select((group, index) => (group, index))
                     .GroupBy(x => x.group.Label).Where(g => g.Count() > 1))
        {
            var ordinal = 0;
            foreach (var (group, index) in duplicate.OrderBy(x => x.group.Id))
                groups[index] = group with { Label = $"{group.Label} ({++ordinal})" };
        }
        CardSearchAgreement.Visibility = groups.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        CardSearchAgreement.ItemsSource = groups;
        CardSearchAgreement.SelectedIndex = groups.Length == 1 ? 0 : -1;
        _cardSearchOwner = new(obj, docs, _navigationDataGeneration, connection, nonce, cursor, revision);
        CardSearchBar.Visibility = Visibility.Visible;
        CardSearchAgreement_Changed(CardSearchAgreement, null);
    }

    private bool CardSearchCurrent(CardSearchOwner owner) =>
        ReferenceEquals(owner, _cardSearchOwner) && !_startupClosed && !_objectCardTransitionPending &&
        owner.Connection == _sqlConnectionString && owner.Nonce == ScopedShellNonce &&
        (owner.Nonce is null || owner.Cursor?.IsSameCompletedCheckpoint(ScopedShellCursor) == true) &&
        owner.Generation == _navigationDataGeneration && owner.Object.Id == _displayedObjectId &&
        ReferenceEquals(_selectedObject, owner.Object) && ReferenceEquals(ObjectTotals.DataContext, owner.Documents) &&
        ReferenceEquals(PageHost.Content, ObjectPage) && CurrentMode == NavigationMode.Contracts;

    private void CardSearchAgreement_Changed(object sender, SelectionChangedEventArgs? e)
    {
        if (_cardSearchOwner is null) return;
        CardPositionSearch.IsEnabled = CardSearchAgreement.SelectedItem is SearchAgreement;
        GridSearchChrome.SetPlaceholder(CardPositionSearch, CardPositionSearch.IsEnabled
            ? "Поиск позиций по договору…" : "Сначала выберите договор");
        ApplyCardPositionSearch();
    }

    private void CardPositionSearch_Changed(object sender, TextChangedEventArgs e) => ApplyCardPositionSearch();

    private async void ApplyCardPositionSearch()
    {
        if (_cardSearchOwner is not { } owner) return;
        _cardSearchWork.Cancel();
        _cardSearchOpen.Cancel();
        CardSearchResults.ItemsSource = null;
        CardSearchResults.Visibility = Visibility.Collapsed;
        // Clearing the filter restores the same card page, not a fresh
        // snapshot. It needs the very same owner proof as a new search.
        if (!CardSearchCurrent(owner))
        {
            if (!ReferenceEquals(owner, _cardSearchOwner)) return;
            ObjectCardsStatus.Text = "Карточка изменилась. Обновите её (F5).";
            ObjectCardsStatus.Visibility = Visibility.Visible;
            ObjectCardsScroll.Visibility = Visibility.Hidden;
            ObjectCardPager.Visibility = Visibility.Collapsed;
            return;
        }

        var query = CardPositionSearch.Text;
        if (CardSearchAgreement.SelectedItem is not SearchAgreement group || string.IsNullOrWhiteSpace(query))
        {
            ObjectCardsStatus.Visibility = Visibility.Collapsed;
            ObjectCardsScroll.Visibility = Visibility.Visible;
            PublishObjectCardPage(_objectCardPage, false);
            return;
        }
        // Hide (do not replace or unmeasure) the WrapPanel, preserving its page and scroll offset.
        ObjectCardsScroll.Visibility = Visibility.Hidden;
        ObjectCardPager.Visibility = Visibility.Collapsed;
        ObjectCardsStatus.Text = "Поиск позиций…";
        ObjectCardsStatus.Visibility = Visibility.Visible;
        using var request = _cardSearchWork.Begin();
        bool Current() => request.IsCurrent && CardSearchCurrent(owner) &&
            ReferenceEquals(group, CardSearchAgreement.SelectedItem) && query == CardPositionSearch.Text;
        void Publish(CardPositionHit[] hits)
        {
            if (!Current()) return;
            var selected = CardSearchResults.SelectedItem as CardPositionHit;
            CardSearchResults.ItemsSource = hits;
            if (!Current()) return;
            if (selected is not null) CardSearchResults.SelectedItem = selected;
            if (!Current()) return;
            CardSearchResults.Visibility = hits.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (!Current()) return;
            ObjectCardsStatus.Text = hits.Length == 0 ? "Совпадений в выбранном договоре нет." : "";
            ObjectCardsStatus.Visibility = hits.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        int viewportRows = EstimateRowViewIndex.OpeningViewportRowBudget(ObjectCardsScroll.ActualHeight, 0,
            OpeningGridRows.RowHeightBound(CardSearchResults));
        IProgress<CardPositionHit[]> firstPage = new Progress<CardPositionHit[]>(Publish);
        try
        {
            var result = await Task.Run(() => AgreementPositionSearch.Match(group.Cards, owner.Object.Id, group.Id, query,
                viewportRows, firstPage, request.Token), request.Token);
            Publish(result);
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (Current())
            {
                CardSearchResults.Visibility = Visibility.Collapsed;
                ObjectCardsStatus.Text = "Не удалось выполнить поиск: " + ex.Message;
                ObjectCardsStatus.Visibility = Visibility.Visible;
            }
        }
    }

    private void CardSearchResult_Open(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(CardSearchResults, source) is DataGridRow { Item: CardPositionHit hit })
        { e.Handled = true; OpenCardPosition(hit); }
    }

    private void CardSearchResult_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && CardSearchResults.IsVisible && ContextMenuTarget.KeyboardRow<CardPositionHit>(CardSearchResults) is { } hit)
        { e.Handled = true; OpenCardPosition(hit); }
    }

    private async void OpenCardPosition(CardPositionHit hit)
    {
        if (_cardSearchOwner is not { } owner || CardSearchAgreement.SelectedItem is not SearchAgreement group ||
            !ReferenceEquals(CardSearchResults.SelectedItem, hit) ||
            hit.Card.Document.LegalIdentity?.AgreementId != group.Id) return;
        if (!CardSearchCurrent(owner)) { ApplyCardPositionSearch(); return; }
        var doc = hit.Card.Document;
        using var request = _cardSearchOpen.Begin();
        bool Current() => request.IsCurrent && CardSearchCurrent(owner) && DocumentsWorkspaceSurface.IsVisible &&
            ReferenceEquals(CardSearchAgreement.SelectedItem, group) && DocumentLocallyCurrent(doc);
        try
        {
            if (!Current()) return;
            if (owner.Nonce is { } nonce)
            {
                var actual = await Workspace.ReadOwnedDocumentLinkMetadataAsync(owner.Connection, nonce, owner.Object.Id,
                    doc.Id, owner.Cursor, token: request.Token);
                if (!Current()) return;
                if (actual.Object != owner.Object || actual.Document != DocumentMetadata(doc) ||
                    !actual.Cursor.IsCompletedContinuationOf(owner.Cursor))
                    throw new InvalidOperationException("Приложение изменилось. Обновите карточку (F5).");
                RetainScopedNavigationCursor(actual.Cursor);
            }
            else
            {
                using var conn = await SqlServerDatabase.OpenAsync(owner.Connection, request.Token);
                var revision = await SqlServerDatabase.RevisionAsync(conn, request.Token);
                if (!Current()) return;
                if (revision != owner.Revision) throw new InvalidOperationException("Карточка изменилась. Обновите её (F5).");
            }
            OpenEstimate(doc.Id, hit.Position.Id);
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception ex) { if (Current()) StatusText.Text = "Не удалось открыть позицию: " + ex.Message; }
    }
}
