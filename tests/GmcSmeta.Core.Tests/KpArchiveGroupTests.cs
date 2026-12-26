using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KpArchiveGroupTests
{
    private static DocRow Root(int id = 100) => new(id, 1, "kp", "КП", "КП", "КП", "", "", false,
        0, 0, 0, 0) { LegalIdentity = new(null, false, "", "", null, "") };

    private static DocRow Stage(int id, int number = 1) => Root(id) with { StageOf = 100, StageNo = number };

    [Fact]
    public void FullPhysicalGroupMovesBetweenModesWithoutFlatteningOrAffectingSiblings()
    {
        var root = Root();
        var stage1 = Stage(11);
        var stage2 = Stage(22, 2);
        var unrelated = Root(99);
        var obj = new ObjectRow(1, "Object", "", "", false, "");
        var all = new[] { stage2, root, unrelated, stage1 };
        Assert.Equal(new[] { stage1, stage2 },
            SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, all));
        var archived = all.Select(d => d.Id != unrelated.Id ? d with { KpArchivedOn = "2026-12-24" } : d).ToArray();
        var archivedRoot = archived.Single(d => d.Id == root.Id);
        var archivedStages = SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(archivedRoot, archived);
        Assert.Equal(new[] { 11, 22 }, archivedStages!.Select(d => d.Id));
        Assert.Equal(unrelated, Assert.Single(Navigation.VisibleDocuments(obj, archived, NavigationMode.Kp)));
        var archiveTree = Assert.Single(Navigation.Documents(Navigation.VisibleDocuments(obj, archived, NavigationMode.Archive).ToArray()));
        Assert.Equal(root.Id, archiveTree.Document.Id);
        Assert.Equal(new[] { 11, 22 }, archiveTree.Children.Select(d => d.Document.Id));
        Assert.Equal(4, Navigation.VisibleDocuments(obj, all, NavigationMode.Kp).Count());
        Assert.Empty(Navigation.VisibleDocuments(obj, all, NavigationMode.Archive));
    }

    [Fact]
    public void GroupDoesNotAbsorbForeignLegalLockedRestNestedOrPartiallyArchivedMember()
    {
        var root = Root();
        var stage = Stage(11);
        foreach (var bad in new[]
        {
            stage with { ObjectId = 2 }, stage with { Kind = "dop" }, stage with { Locked = true },
            stage with { StageRest = true }, stage with { BaseContractId = 200 },
            stage with { CompanyId = 9 }, stage with { KpArchivedOn = "2026-12-24" },
            stage with { LegalIdentity = new(7, true, "7", "", null, "") },
            stage with { LegalIdentity = new(null, false, "", "", null, "A") },
            stage with { StageNo = 0 }, stage with { LegalIdentity = null }
        })
            Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, [root, bad]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,
            [root, stage, Root(33) with { StageOf = stage.Id }]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,
            [root, stage, Root(33) with { BaseContractId = stage.Id }]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,
            [root, stage, Root(33) with { BaseContractId = root.Id }]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root with { StageNo = 5 }, [root, stage]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, [root, stage, stage]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,
            Enumerable.Range(1, SqlServerWorkspace.SqlKpArchiveCommand.MaxStages + 1).Select(i => Stage(i))));
    }

    [Fact]
    public void ExactlyOneLockedRemainderTravelsWithWholeGroupAndStaysReadOnly()
    {
        var root = Root();
        var stage = Stage(11);
        var rest = Stage(22, 2) with { StageRest = true, Locked = true };
        var all = new[] { root, rest, stage };
        Assert.Equal(new[] { stage, rest }, SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, all));
        var archived = all.Select(d => d with { KpArchivedOn = "2026-12-24" }).ToArray();
        var archivedRoot = archived.Single(d => d.Id == root.Id);
        var archiveTree = Assert.Single(Navigation.Documents(Navigation.VisibleDocuments(
            new ObjectRow(1, "Object", "", "", false, ""), archived, NavigationMode.Archive).ToArray()));
        Assert.Equal(new[] { stage.Id, rest.Id }, archiveTree.Children.Select(d => d.Document.Id));
        Assert.True(archiveTree.Children.Last().Document.Locked);
        Assert.True(archiveTree.Children.Last().Document.StageRest);
        Assert.Equal("Остаток", StageMutationPolicy.DisplayName(archiveTree.Children.Last().Document, archivedRoot));
        Assert.Equal(2, SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(archivedRoot, archived)!.Length);
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,
            [root, stage, rest, rest with { Id = 33, StageNo = 3 }]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,
            [root, stage, rest with { Locked = false }]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,
            [root, stage with { Locked = true }, rest]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(archivedRoot,
            [archivedRoot, archived.Single(d => d.Id == stage.Id), rest]));
    }

    [Fact]
    public void RestoreRequiresAllArchivedStagesOrUsesHistoricalRootOnlyRoute()
    {
        var root = Root() with { KpArchivedOn = "2026-12-24" };
        var first = Stage(11) with { KpArchivedOn = root.KpArchivedOn };
        var active = Stage(22, 2);
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, [root, first, active]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,
            [root, first, active with { KpArchivedOn = "2026-12-23" }]));
        Assert.Equal(new[] { active },SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, [root, active]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,[root,active with{Locked=true}]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,[root,active,Root(33) with{StageOf=active.Id}]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,[root,active with{ObjectId=9}]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root,[root,active,Stage(44,active.StageNo)]));
        Assert.Null(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root with{Locked=true},[root]));
        Assert.Empty(SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, [root])!);
        Assert.Equal(new[] { first }, SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, [root, first]));
    }
    [Fact]
    public void LinkedHistoricalRestoreOffersOnlyTheRootWithItsExactActiveParentAndSingleLegalCard()
    {
        var parent = Root(7);
        var linked = Root() with { BaseContractId = 7, KpArchivedOn = "2026-12-24",
            LegalIdentity = new(9, true, "Historical card", "", null, "") };
        static DocRow[]? Select(DocRow root, params DocRow[] other) =>
            SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(root, other.Prepend(root));

        Assert.Empty(Select(linked, parent)!);
        Assert.Empty(Select(linked with { BaseContractId = null })!);
        Assert.Empty(Select(linked with { LegalIdentity = parent.LegalIdentity }, parent)!);
        Assert.Null(Select(linked));
        Assert.Null(Select(linked, parent, parent));
        foreach (var bad in new[]
        {
            linked with { KpArchivedOn = "" }, linked with { Locked = true }, linked with { StageNo = 5 },
            linked with { Kind = "main", Locked = true }, linked with { Kind = "dop", Locked = true },
            linked with { StageRest = true }, linked with { BaseContractId = linked.Id },
            linked with { LegalIdentity = linked.LegalIdentity! with { ActiveCard = false } },
            linked with { LegalIdentity = linked.LegalIdentity! with { AnnexNumber = "A" } },
            linked with { LegalIdentity = linked.LegalIdentity! with { CompanyId = 2 } },
            linked with { LegalIdentity = null }
        })
            Assert.Null(Select(bad, parent));
        foreach (var bad in new[]
        {
            parent with { ObjectId = 8 }, parent with { CompanyId = 2 }, parent with { Locked = true },
            parent with { Kind = "main" }, parent with { KpArchivedOn = linked.KpArchivedOn },
            parent with { StageOf = 60 }, parent with { StageNo = 2 }, parent with { BaseContractId = 50 },
            parent with { LegalIdentity = linked.LegalIdentity }
        })
            Assert.Null(Select(linked, bad));
        Assert.Null(Select(linked, parent, Stage(11)));
        Assert.Null(Select(linked, parent, Root(33) with { BaseContractId = linked.Id }));
        Assert.Null(Select(linked, parent, Root(33) with { BaseContractId = parent.Id }));
        Assert.Null(Select(linked, parent, Root(33) with { StageOf = parent.Id }));
        Assert.Null(Select(linked, parent, Root(33) with { ObjectId = 9, LegalIdentity = linked.LegalIdentity }));
        Assert.Null(Select(linked, parent, Root(33) with { Kind = "dop", Locked = true,
            BaseContractId = parent.Id, LegalIdentity = linked.LegalIdentity }));
        var main = Root(33) with { Kind = "main", Locked = true, LegalIdentity = linked.LegalIdentity! with { AnnexNumber = "A-01" } };
        var firstDs = Root(34) with { Kind = "dop", Locked = true, BaseContractId = main.Id, LegalIdentity = linked.LegalIdentity };
        var secondDs = firstDs with { Id = 35, Locked = false };
        Assert.Null(Select(linked with { BaseContractId = null }, main, firstDs, secondDs));
    }

    [Fact]
    public void RetainedStageMustPreserveExactNativeNullMarkerOrAbsence()
    {
        Func<bool,bool,string?,bool> matches=SqlServerWorkspace.SqlKpArchiveCommand.MatchesRetainedMarker;
        Assert.True(matches(false,false,null));
        Assert.True(matches(true,true,null));
        Assert.False(matches(true,false,null));
        Assert.False(matches(false,true,null));
        Assert.False(matches(true,true,"2026-12-24"));
    }
}
