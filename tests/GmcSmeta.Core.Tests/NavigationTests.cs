using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public class NavigationTests
{
    private static readonly ObjectRow[] Objects =
    {
        new(1, "Вентиляция", "", "", false, ""),
        new(2, "Пустой объект", "", "", false, ""),
        new(3, "Завершённый объект", "", "", true, "2025-01-01")
    };
    private static DocRow Doc(int id, int obj, string kind) =>
        new(id, obj, kind, "", "", "", "", "", false, 0, 0, 0, 0);
    private static readonly DocRow[] Docs = { Doc(1, 1, "kp"), Doc(2, 1, "main"), Doc(3, 1, "dop"), Doc(4, 3, "main") };

    [Fact]
    public void Contracts_ShowsMainAndDopWithoutKpOrArchive()
    {
        var group = Assert.Single(Navigation.Select(Objects, Docs, NavigationMode.Contracts));
        Assert.Equal(1, group.Object.Id);
        Assert.Equal(new[] { 2, 3 }, group.Documents.Select(d => d.Id));
    }

    [Fact]
    public void Kp_ShowsProposalsAndNewEmptyObjects()
    {
        var groups = Navigation.Select(Objects, Docs, NavigationMode.Kp);
        Assert.Equal(new[] { 1, 2 }, groups.Select(g => g.Object.Id));
        Assert.Equal(1, Assert.Single(groups[0].Documents).Id);
        Assert.Empty(groups[1].Documents);
    }

    [Fact]
    public void EmptyFolderCanBeInContractsWithoutCreatingDocument()
    {
        var moved = Objects[1] with { EmptyMode = NavigationMode.Contracts };
        var objects = new[] { moved };
        Assert.Empty(Navigation.Select(objects, Docs, NavigationMode.Kp));
        Assert.Empty(Assert.Single(Navigation.Select(objects, Docs, NavigationMode.Contracts)).Documents);
        Assert.Empty(Navigation.Select(objects, Docs, NavigationMode.Archive));
        Assert.Empty(Navigation.Select(objects, new[] { Doc(12, moved.Id, "kp") }, NavigationMode.Contracts));
        Assert.Single(Navigation.Select(objects, new[] { Doc(12, moved.Id, "kp") }, NavigationMode.Kp));
    }

    [Fact]
    public void Archive_ContainsOnlyArchivedObjects()
    {
        var group = Assert.Single(Navigation.Select(Objects, Docs, NavigationMode.Archive));
        Assert.Equal(3, group.Object.Id);
        Assert.Equal(4, Assert.Single(group.Documents).Id);
    }

    [Fact]
    public void IndividualKpArchiveDoesNotHideContractsOrOtherProposals()
    {
        var obj = Objects[0];
        var archived = Doc(7, obj.Id, "kp") with { KpArchivedOn = "2026-12-09", Order = 100 };
        var active = Doc(8, obj.Id, "kp") with { Order = 1 };
        var docs = new[] { archived, active, Docs[1], Docs[2] };
        Assert.Equal(new[] { 8 }, Assert.Single(Navigation.Select(new[] { obj }, docs, NavigationMode.Kp)).Documents.Select(d => d.Id));
        Assert.Equal(new[] { 2, 3 }, Assert.Single(Navigation.Select(new[] { obj }, docs, NavigationMode.Contracts)).Documents.Select(d => d.Id));
        var archive = Assert.Single(Navigation.Years(new[] { obj }, docs, NavigationMode.Archive, 2026));
        Assert.Equal("2026", archive.Year);
        Assert.Equal(obj, Assert.Single(archive.Objects).Object);
        Assert.Equal(7, Assert.Single(archive.Objects[0].Documents).Id);
        Assert.Equal(new[] { 8 }, Workspace.CountedDocumentIds(docs, NavigationMode.Kp));
        Assert.Equal(new[] { 7 }, Navigation.VisibleDocuments(obj, docs, NavigationMode.Archive).Select(d => d.Id));
        var restored = docs.Select(d => d.Id == archived.Id ? d with { KpArchivedOn = "" } : d).ToArray();
        Assert.Empty(Navigation.Select(new[] { obj }, restored, NavigationMode.Archive));
        Assert.Equal(new[] { 7, 8 }, Assert.Single(Navigation.Select(new[] { obj }, restored, NavigationMode.Kp)).Documents.Select(d => d.Id));
        Assert.Equal(docs.Length, Assert.Single(Navigation.Select(new[] { obj with { Archived = true } }, docs, NavigationMode.Archive)).Documents.Count);
    }

    [Fact]
    public void Search_IsCaseInsensitiveAndPreservesMode()
    {
        var group = Assert.Single(Navigation.Select(Objects, Docs, NavigationMode.Kp, " ВЕНТ "));
        Assert.Equal(1, group.Object.Id);
        Assert.Equal(1, Assert.Single(group.Documents).Id);
        Assert.Empty(Navigation.Select(Objects, Docs, NavigationMode.Contracts, "Завершённый"));
    }

    [Fact]
    public void Years_UseObjectCreationAndArchiveCompletionNotDocumentDate()
    {
        var objects = new[]
        {
            Objects[0] with { CreatedAt = "2024-12-01 00:00:00" },
            Objects[1] with { CreatedAt = "2026-01-01" },
            Objects[2] with { CreatedAt = "2020-01-01", ArchivedOn = "2025-01-01" }
        };
        Assert.Equal(new[] { "2026", "2024" }, Navigation.Years(objects, Docs, NavigationMode.Kp, 2026).Select(y => y.Year));
        Assert.Equal("2025", Assert.Single(Navigation.Years(objects, Docs, NavigationMode.Archive, 2026)).Year);
        Assert.Equal("Без года", Assert.Single(Navigation.Years(new[] { objects[2] with { ArchivedOn = "" } }, Docs, NavigationMode.Archive, 2026)).Year);
    }

    [Fact]
    public void Stages_AreNestedSortedAndRemainderIsLast()
    {
        var docs = new[]
        {
            Doc(1, 1, "kp"),
            Doc(4, 1, "kp") with { StageOf = 1, StageNo = 1, StageRest = true },
            Doc(3, 1, "kp") with { StageOf = 1, StageNo = 2 },
            Doc(2, 1, "kp") with { StageOf = 1, StageNo = 1 },
            Doc(5, 1, "kp") with { StageOf = 999 }
        };
        var roots = Navigation.Documents(docs);
        Assert.Equal(new[] { 1, 5 }, roots.Select(n => n.Document.Id));
        Assert.Equal(new[] { 2, 3, 4 }, roots[0].Children.Select(n => n.Document.Id));
    }

    [Fact]
    public void Stages_NestUnderStagesByReferenceEtalon()
    {
        // Эталон python (MainWindow.refresh): items[c.stage_of] if c.stage_of in items else oi —
        // подэтап вкладывается в этап, родитель не обязан быть корневым КП.
        var docs = new[]
        {
            Doc(4, 1, "kp"),
            Doc(5, 1, "kp") with { StageOf = 4, StageNo = 1 },
            Doc(6, 1, "kp") with { StageOf = 5, StageNo = 2 },
            Doc(7, 1, "kp") with { StageOf = 4, StageNo = 3, StageRest = true }
        };
        var roots = Navigation.Documents(docs);
        var parent = Assert.Single(roots);
        Assert.Equal(4, parent.Document.Id);
        Assert.Equal(new[] { 5, 7 }, parent.Children.Select(n => n.Document.Id));
        var stage = Assert.Single(parent.Children, n => n.Document.Id == 5);
        Assert.Equal(6, Assert.Single(stage.Children).Document.Id);
    }

    [Theory]
    [InlineData(false, false, false, false, "File", false)]
    [InlineData(false, false, true, false, "Parent", false)]
    [InlineData(true, true, false, false, "Stage", false)]
    [InlineData(true, true, false, true, "Remainder", true)]
    [InlineData(true, false, false, false, "File", false)]
    [InlineData(true, false, false, true, "File", false)]
    [InlineData(true, false, true, true, "Parent", false)]
    [InlineData(true, true, true, false, "Stage", false)]
    public void NavigationHeader_UsesVisibleHierarchy(bool hasStageOf, bool nested,
        bool hasChildren, bool remainder, string role, bool italic)
    {
        var doc = Doc(7, 1, "kp") with { StageOf = hasStageOf ? 1 : null, StageRest = remainder };
        var header = new NavigationDocumentHeader(doc, nested, hasChildren);
        Assert.Equal(role, header.IconRole);
        Assert.Equal(italic, header.IsItalic);
        Assert.Same(doc, header.Document);
    }

    [Fact]
    public void StageCaptionsHideOnlyVerifiedParentPrefix()
    {
        var parent = Doc(1, 1, "kp") with { Name = "2 Родительское КП (100%)" };
        var child = Doc(2, 1, "kp") with
        {
            StageOf = 1, Name = "2 Родительское КП (100%) — ДС — 2",
            Date = "30.10.2026"
        };
        var header = new NavigationDocumentHeader(child, true, false) { StageParent = parent };
        Assert.Equal("ДС — 2", header.DisplayName);
        Assert.Equal("КП от 30.10.2026 — ДС — 2", StageMutationPolicy.DisplayTitle(child, parent));
        Assert.Equal("Остаток", StageMutationPolicy.DisplayName(child with { StageRest = true }, parent));
        Assert.Equal(child.Name, StageMutationPolicy.DisplayName(child, parent with { ObjectId = 9 }));
        Assert.Equal(child.Name, StageMutationPolicy.DisplayName(child, null));
        Assert.Equal("2 Родительское КП (100%) — ДС — 2", child.Name);
    }

    [Fact]
    public void Search_MatchesVisibleDocumentsButKeepsWholeObject()
    {
        var docs = new[] { Docs[0] with { Title = "КП № ABC — Дымоудаление" }, Docs[1] };
        var group = Assert.Single(Navigation.Select(Objects, docs, NavigationMode.Kp, "дымоудаление"));
        Assert.Equal(1, group.Object.Id);
        Assert.Empty(Navigation.Select(Objects, docs, NavigationMode.Contracts, "ABC"));
    }

    [Fact]
    public void Search_MultipleWordsMatchObjectAndDocumentRegardlessOfOrder()
    {
        var objects = new[] { Objects[0] with { Name = "Вентиляция торгового центра" } };
        var docs = new[]
        {
            Docs[0] with { Title = "КП № 19 — Дымоудаление" },
            Docs[1] with { Title = "Договор № 88 — Обслуживание" }
        };

        Assert.Single(Navigation.Select(objects, docs, NavigationMode.Kp, "ДЫМ   вентиляция"));
        Assert.Single(Navigation.Select(objects, docs, NavigationMode.Kp,
            "центра\tДЫМОУДАЛЕНИЕ\nторгового"));
        Assert.Single(Navigation.Select(objects, docs, NavigationMode.Contracts,
            "обслуживание ВЕНТ"));
        // A КП title must not leak into the contracts tab.
        Assert.Empty(Navigation.Select(objects, docs, NavigationMode.Contracts,
            "вент дымоудаление"));
    }

    [Fact]
    public void Search_MultipleWordsCannotCombineDifferentDocuments()
    {
        var docs = new[]
        {
            Docs[0] with { Title = "КП № 1 — Пожарная сигнализация" },
            Docs[0] with { Id = 9, Title = "КП № 2 — Дымоудаление" }
        };

        Assert.Empty(Navigation.Select(new[] { Objects[0] }, docs,
            NavigationMode.Kp, "пожарная дымоудаление"));
        Assert.Single(Navigation.Select(new[] { Objects[0] }, docs,
            NavigationMode.Kp, "пожарная сигнализация"));
    }

    [Theory]
    [InlineData(" 28.10.2026 ", "28.10")]
    [InlineData("28.10.25", "28.10.25")]
    [InlineData("28.10.2025", "28.10.25")]
    [InlineData("как введено", "как введено")]
    [InlineData("", "")]
    public void DateLabel_MatchesPython(string input, string expected) =>
        Assert.Equal(expected, Navigation.ShortDate(input, 2026));

    [Theory]
    [InlineData("")]
    [InlineData("ВЕНТ")]
    [InlineData("ВЕНТ альфа")]
    [InlineData("альфа бета")]
    [InlineData("альфа")]
    [InlineData("пустой")]
    [InlineData("завершённый")]
    public void SearchScratchBufferPreservesScopeAndSingleDocumentMatching(string query)
    {
        var docs = new[] { Doc(1, 1, "kp") with { Name = "альфа" },
            Doc(2, 1, "kp") with { Name = "бета" }, Docs[1], Docs[3] };
        foreach (var mode in new[] { NavigationMode.Kp, NavigationMode.Contracts, NavigationMode.Archive })
        {
            var index = new NavigationSearchIndex(Navigation.Select(Objects, docs, mode));
            var expected = Navigation.Select(Objects, docs, mode, query).Select(g => g.Object.Id).OrderBy(id => id);
            Assert.Equal(expected, index.Match(query).OrderBy(id => id));
            Assert.Equal(expected, index.Match(query).OrderBy(id => id));
        }
    }
}
