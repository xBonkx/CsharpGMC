using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridSearchQueryTests
{
    [Theory]
    [InlineData("КЛАПАН\tду", true)]
    [InlineData("ду  клапан", true)]
    [InlineData("п1\nсевер КЛАПАН", true)]
    [InlineData("клапан юг", false)]
    [InlineData(" \t\n", true)]
    public void AllWordsMatchAcrossAvailableFields(string query, bool expected) =>
        Assert.Equal(expected, GridSearchQuery.MatchesAll(GridSearchQuery.Words(query),
            "Клапан ДУ", "П1", "Север"));

    [Theory]
    [InlineData("КЛАПАН\tП1\nсевер заявка счёт замена", true)]
    [InlineData("замена счёт отсутствует", false)]
    [InlineData("СЕВЕР", false)]
    [InlineData(" ", true)]
    public void SharedSearchRetainsAdditionalProcurementFields(string query, bool expected)
    {
        IReadOnlyList<string> words = GridSearchQuery.Words(query);
        var supplier = query == "СЕВЕР" ? null : "Север";
        Assert.Equal(expected, GridSearchQuery.MatchesAll(words,
            "Клапан ДУ", "П1", supplier, "Заявка 7", "Счёт 3", "Замена"));
        Assert.Equal(expected, ProcurementScopeFilter.MatchesPrepared(1, null, "П1",
            supplier, Array.Empty<long>(), null, words,
            "Клапан ДУ", "Заявка 7", "Счёт 3", "Замена"));
    }

    [Fact]
    public void SharedSingleFieldSearchKeepsHistoryAndSystemSelectionSemantics()
    {
        const string query = "ДУ\tклапан\n";
        const string label = "Клапан ДУ";
        Assert.True(HistoryPresentation.MatchesWords(query, label));
        Assert.True(SummarySystemSelection.MatchesSearch(label, query));
        Assert.False(HistoryPresentation.MatchesWords(query, null));
        Assert.True(HistoryPresentation.MatchesWords(" ", null));
    }

    [Fact]
    public void RateTransferAndOverviewUseSharedMatcher()
    {
        var rate = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        Assert.Contains("GridSearchQuery.Words(SourceSearch.Text)", rate);
        Assert.Contains("GridSearchQuery.Words(search.Text)", rate);
        Assert.Equal(2, rate.Split("GridSearchQuery.MatchesAll(words, title)").Length - 1);
        Assert.DoesNotContain("private static bool MatchesWords", rate);
        Assert.True(GridSearchQuery.MatchesAll(GridSearchQuery.Words("пв\tклапан\n"), "Клапан · ПВ"));
    }

    [Fact]
    public void PreparedReadOnlyWordListHasSameMatchingRules()
    {
        IReadOnlyList<string> words = Array.AsReadOnly(new[] { "П1", "клапан", "СЕВЕР" });
        Assert.True(GridSearchQuery.MatchesAll(words, "Клапан ДУ", "П1", "Север"));
        Assert.False(GridSearchQuery.MatchesAll(words, "Клапан ДУ", "П1"));
        Assert.True(GridSearchQuery.MatchesAll(Array.Empty<string>(), ""));
    }

    [Theory]
    [InlineData("П1 клапан", "КЛАПАН\tп1", true)]
    [InlineData("П1 клапан", "клапан П1 клапан", true)]
    [InlineData("П1 клапан", "клапан клапан", false)]
    [InlineData("П1", "П10", false)]
    [InlineData(null, " \t\n", true)]
    [InlineData("", "П1", false)]
    public void EquivalentQueriesCompareSetsOfWholeTerms(string? left, string? right, bool expected)
    {
        Assert.Equal(expected, GridSearchQuery.EquivalentQueries(left, right));
        Assert.Equal(expected, GridSearchQuery.EquivalentWords(GridSearchQuery.Words(left), GridSearchQuery.Words(right)));
        Assert.Equal(expected, GridSearchQuery.EquivalentQueries(right, left));
    }

    [Fact]
    public void DisplayOnlyChangesCanReuseSearchWithoutRetokenizing()
    {
        const string left = "Клапан\u00a0П1\u2003Север";
        const string right = "\tКЛАПАН  п1\u0085север\r\n";
        // Pre-warm before measuring the actual helper. Use the accumulated
        // result, not xUnit assertions, inside the allocation measurement.
        var matches = 0;
        for (var i = 0; i < 2_500; i++)
            if (GridSearchQuery.EquivalentQueries(left, right)) matches++;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 2_500; i++)
            if (GridSearchQuery.EquivalentQueries(left, right)) matches++;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(5_000, matches);
        Assert.Equal(0, allocated);
        Assert.False(GridSearchQuery.EquivalentQueries("П1 П2", "П1\u200bП2"));
    }

    [Fact]
    public void ShortChangedQueriesCompareWholeTermsWithoutRetokenizing()
    {
        const string left = "Клапан\u00a0П1\u2003Север";
        const string reordered = "\tсевер КЛАПАН  п1\u0085север\r\n";
        const string changed = "КЛАПАН П1 Севе";
        var matches = 0;
        for (var i = 0; i < 2_500; i++)
        {
            if (GridSearchQuery.EquivalentQueries(left, reordered)) matches++;
            if (!GridSearchQuery.EquivalentQueries(left, changed)) matches++;
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 2_500; i++)
        {
            if (GridSearchQuery.EquivalentQueries(left, reordered)) matches++;
            if (!GridSearchQuery.EquivalentQueries(left, changed)) matches++;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(10_000, matches);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void QueryComparisonAgreesWithWordSetsAtAndBeyondTheShortLimit()
    {
        string?[] queries =
        [
            null, "", "\u00a0\t\u0085", "\u200b", "П1 клапан", "КЛАПАН\u00a0п1\u2003клапан",
            "A B C D E F G H", "h G f E d C b A", "h G f E d C b A h",
            "h G f E d C b A I", "a B c D e F g H X", "П1\u200bП2", "П1 П2",
            "фильтр фильтр фильтр фильтр фильтр фильтр фильтр фильтр фильтр", "ФИЛЬТР"
        ];
        foreach (var left in queries)
            foreach (var right in queries)
                Assert.Equal(GridSearchQuery.EquivalentWords(GridSearchQuery.Words(left), GridSearchQuery.Words(right)),
                    GridSearchQuery.EquivalentQueries(left, right));
    }

    [Fact]
    public void EquivalentLongQueriesUseTheSameSetSemantics()
    {
        var terms = Enumerable.Range(1, 25).Select(i => "Система" + i).ToArray();
        var reversed = terms.Reverse().Select(x => x.ToUpperInvariant()).Concat(new[] { terms[0] }).ToArray();
        Assert.True(GridSearchQuery.EquivalentWords(terms, reversed));
        Assert.False(GridSearchQuery.EquivalentWords(terms, reversed.Skip(1).ToArray()));
        Assert.False(GridSearchQuery.EquivalentWords(terms, terms.Append("Лишнее").ToArray()));
    }

    [Fact]
    public void EstimateDoesNotRequireExtraFields()
    {
        Assert.True(GridSearchQuery.MatchesAll(GridSearchQuery.Words("ду клапан"), "Клапан ДУ"));
        Assert.False(GridSearchQuery.MatchesAll(GridSearchQuery.Words("клапан север"), "Клапан ДУ"));
    }

    [Fact]
    public void EstimateAndKsUseOneHierarchyMatcher()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core"))) root=root.Parent;
        Assert.NotNull(root);
        string Source(string file)=>File.ReadAllText(Path.Combine(root!.FullName,"src",file));
        Assert.Contains("GridSearchQuery.MatchHierarchy(Rows, words, parents,",Source("GmcSmeta.Core/Domain/EstimateSearchIndex.cs"));
        Assert.Contains("new EstimateSearchIndex(rows).Match(query)",Source("GmcSmeta.Core/Domain/Estimate.cs"));
        Assert.Contains("GridSearchQuery.MatchHierarchy(rows, words, parents,",Source("GmcSmeta.App/ActsEditorView.xaml.cs"));
    }

    [Fact]
    public void HierarchySearchSharesMatchesAcrossParentOrdersAndKeepsOnlyEligibleBranches()
    {
        // Child bands can precede their parent in a KS sheet. The same matching
        // rule must work from actual parent identities, without renumbering.
        var rows=new[]
        {
            (Id:11,Name:"Северная",Eligible:false), (Id:101,Name:"Насос открытый",Eligible:true),
            (Id:102,Name:"Насос частичный",Eligible:false), (Id:12,Name:"Южная",Eligible:false),
            (Id:103,Name:"Клапан",Eligible:true), (Id:10,Name:"Вентиляция П1",Eligible:false),
            (Id:20,Name:"Отопление",Eligible:false),(Id:201,Name:"Радиатор",Eligible:true)
        };
        int[] parents=[5,0,0,5,3,-1,-1,6];
        int[] Match(string query,bool eligible=false)
        {
            var visible=GridSearchQuery.MatchHierarchy(rows,GridSearchQuery.Words(query),parents,
                r=>r.Name,eligible ? (r=>r.Eligible) : null);
            return rows.Where((_,i)=>visible[i]).Select(r=>r.Id).Order().ToArray();
        }
        Assert.Equal(new[]{10,11,12,101,102,103},Match("п1 ВЕНТИЛЯЦИЯ"));
        Assert.Equal(new[]{10,11,12,101,103},Match("Вентиляция",true));
        Assert.Equal(new[]{10,11,101},Match("северная",true));
        Assert.Equal(new[]{10,11,102},Match("частичный насос"));
        Assert.Empty(Match("частичный насос",true));
        Assert.Empty(Match("северная насос")); // words must match one name, as in KP.
        Assert.Equal(new[]{20,201},Match("Отопление"));
        Assert.Equal(rows.Select(r=>r.Id).Order(),Match(" "));
        using var cts=new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(()=>GridSearchQuery.MatchHierarchy(rows,["насос"],parents,r=>r.Name,token:cts.Token));
    }

}
