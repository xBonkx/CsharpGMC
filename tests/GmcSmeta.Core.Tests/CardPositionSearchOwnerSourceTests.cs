namespace GmcSmeta.Core.Tests;

public sealed class CardPositionSearchOwnerSourceTests
{
    [Fact]
    public void ClearingOrDeselectingSearchUsesSameExactOwnerBeforeRestoringCards()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.CardPositionSearch.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MainWindow.CardPositionSearch.cs"));
        var owner = source[source.IndexOf("private bool CardSearchCurrent", StringComparison.Ordinal)..
            source.IndexOf("private void CardSearchAgreement_Changed", StringComparison.Ordinal)];
        Assert.Contains("owner.Cursor?.IsSameCompletedCheckpoint(ScopedShellCursor) == true", owner);
        Assert.Contains("owner.Generation == _navigationDataGeneration", owner);
        Assert.Contains("ReferenceEquals(ObjectTotals.DataContext, owner.Documents)", owner);
        Assert.Contains("ReferenceEquals(PageHost.Content, ObjectPage)", owner);
        var apply = source[source.IndexOf("private async void ApplyCardPositionSearch", StringComparison.Ordinal)..
            source.IndexOf("private void CardSearchResult_Open", StringComparison.Ordinal)];
        var gate = apply.IndexOf("if (!CardSearchCurrent(owner))", StringComparison.Ordinal);
        var empty = apply.IndexOf("if (CardSearchAgreement.SelectedItem is not SearchAgreement group || string.IsNullOrWhiteSpace(query))", StringComparison.Ordinal);
        var publish = apply.IndexOf("PublishObjectCardPage(_objectCardPage, false);", StringComparison.Ordinal);
        Assert.True(gate >= 0 && empty > gate && publish > empty);
        Assert.Contains("if (!ReferenceEquals(owner, _cardSearchOwner)) return;", apply[gate..empty]);
        Assert.Contains("Карточка изменилась. Обновите её (F5).", apply[gate..empty]);
        Assert.Contains("ObjectCardsScroll.Visibility = Visibility.Hidden;", apply[gate..empty]);
        Assert.Contains("ObjectCardPager.Visibility = Visibility.Collapsed;", apply[gate..empty]);
        Assert.Contains("ObjectCardsScroll.Visibility = Visibility.Visible;", apply[empty..publish]);
        Assert.Contains("_cardSearchWork.Cancel();", apply);
        Assert.Contains("_cardSearchOpen.Cancel();", apply);
    }
}
