using System.Data;
using System.Data.Common;
using System.Reflection;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ActiveLegalOwnerNavigationTests
{
    private static ObjectRow Owner(bool hasCard, NavigationMode emptyMode = NavigationMode.Kp, bool archived = false) =>
        new(1, "Owner", "", "", archived, "")
        { EmptyMode = emptyMode, HasActiveLegalCard = hasCard };

    private static DocRow Kp => new(12, 1, "kp", "Estimate", "", "", "", "", false, 0m, 0m, 0m, 0);

    [Theory]
    [InlineData(NavigationMode.Kp)]
    [InlineData(NavigationMode.Contracts)]
    public void EmptyActiveLegalOwnerRemainsInContractsWithoutChangingEmptyMode(NavigationMode emptyMode)
    {
        var owner = Owner(true, emptyMode);
        var visible = Assert.Single(Navigation.Select([owner], [], NavigationMode.Contracts));
        Assert.Same(owner, visible.Object);
        Assert.Empty(visible.Documents);
        Assert.Equal(emptyMode == NavigationMode.Kp,
            Navigation.Select([owner], [], NavigationMode.Kp).Count == 1);
        Assert.Empty(Navigation.Select([owner], [], NavigationMode.Archive));
        Assert.Single(Navigation.Select([owner], [], NavigationMode.Contracts, "Owner"));
        Assert.Empty(Navigation.Select([owner], [], NavigationMode.Contracts, "Other"));
    }

    [Fact]
    public void ActiveLegalCardIsReachableEvenWithOnlyUnrelatedKpDocuments()
    {
        var owner = Owner(true);
        var contracts = Assert.Single(Navigation.Select([owner], [Kp], NavigationMode.Contracts));
        Assert.Empty(contracts.Documents);
        Assert.Equal(12, Assert.Single(Assert.Single(Navigation.Select([owner], [Kp], NavigationMode.Kp)).Documents).Id);
        Assert.Empty(Navigation.Select([owner], [Kp], NavigationMode.Archive));
    }

    [Fact]
    public void OrdinaryEmptyFoldersAndArchivedOwnersKeepPreviousMembershipRules()
    {
        var noCard = Owner(false);
        Assert.Empty(Navigation.Select([noCard], [], NavigationMode.Contracts));
        Assert.Single(Navigation.Select([noCard], [], NavigationMode.Kp));
        Assert.Single(Navigation.Select([Owner(false, NavigationMode.Contracts)], [], NavigationMode.Contracts));
        Assert.Empty(Navigation.Select([noCard], [Kp], NavigationMode.Contracts));
        var archived = Owner(true, archived: true);
        Assert.Empty(Navigation.Select([archived], [], NavigationMode.Contracts));
        Assert.Empty(Navigation.Select([archived], [], NavigationMode.Kp));
        Assert.Single(Navigation.Select([archived], [], NavigationMode.Archive));
    }

    private static MethodInfo Method(string name) =>
        typeof(Workspace).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;

    [Fact]
    public void LegalOwnerBitIsPartOfExistingScopedObjectBatchOnly()
    {
        string Query(bool sqlServer, bool native, bool legal) =>
            (string)Method("ObjectQuery").Invoke(null, [1, sqlServer, native, legal])!;
        const string exists = "EXISTS(SELECT 1 FROM dbo.agreements a WHERE a.object_id=objects.id AND a.archived=0)";
        var scoped = Query(true, true, true);
        Assert.Contains(exists, scoped);
        Assert.Equal(1, scoped.Split(exists, StringSplitOptions.None).Length - 1);
        Assert.Contains("objects.archived=0", scoped);
        Assert.Contains("WHERE id=@object", scoped);
        Assert.DoesNotContain("dbo.agreements", Query(true, true, false));
        Assert.DoesNotContain("dbo.agreements", Query(true, false, true));
        Assert.DoesNotContain("dbo.agreements", Query(false, false, false));
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(9, false)]
    [InlineData(11, false)]
    [InlineData(12, false)]
    [InlineData(12, true)]
    public void ScopedAndLegacyObjectRowsDecodeExactOptionalBit(int fields, bool active)
    {
        using var table = new DataTable();
        Type[] types = [typeof(int), typeof(string), typeof(string), typeof(string), typeof(bool),
            typeof(string), typeof(string), typeof(string), typeof(string), typeof(bool), typeof(string), typeof(bool)];
        for (var i = 0; i < fields; i++) table.Columns.Add("c" + i, types[i]);
        object[] values = [1, "Owner", "", "", false, "", "", "", "kp", true, DBNull.Value, active];
        table.Rows.Add(values.Take(fields).ToArray());
        using DbDataReader reader = table.CreateDataReader();
        var rows = (List<ObjectRow>)Method("ReadObjectRows").Invoke(null, [reader, CancellationToken.None])!;
        var owner = Assert.Single(rows);
        Assert.Equal(NavigationMode.Kp, owner.EmptyMode);
        Assert.Equal(active, owner.HasActiveLegalCard);
    }
}
