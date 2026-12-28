using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedCatalogRenameTests
{
    private readonly string nonce = Guid.NewGuid().ToString("N");
    private readonly Guid session = Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor = new(Guid.NewGuid(),13,9,47);
    private SqlCatalogRenameCommand.Basis Original() => new(nonce,floor,new(27,"лист|шт","Лист","шт",2,new string('A',64)));

    [Fact]
    public void OnlyTheCompleteUnusedManagementEntryCanReplaceItsSameSnapshotPointRead()
    {
        var before=Original();
        var basis=before with { Item=before.Item with { Uses=0 } };
        var row=new SqlServerWorkspaceNavigation.CatalogEntry(27,"Лист","шт",0m,0m,0);
        Assert.True(basis.ConfirmsUnusedSelection(nonce,floor,row));
        // Same cursor values do not entitle a witness from another read to this shortcut.
        Assert.False(basis.ConfirmsUnusedSelection(nonce,new(floor.ProtocolEpoch,floor.Version,
            floor.TrackingStartVersion,floor.JournalTableObjectId),row));
        Assert.False(basis.ConfirmsUnusedSelection(Guid.NewGuid().ToString("N"),floor,row));
        Assert.False(before.ConfirmsUnusedSelection(nonce,floor,row));
        foreach(var other in new[]{row with { Id=32 },row with { Name=" Лист" },row with { Unit="кг" },
            row with { Uses=1 },row with { Price=0.001m },row with { PurchasePrice=0.001m },
            row with { EstimateOffer=(null,SqlWriteValue.From(0d),SqlWriteValue.From(null)) }})
            Assert.False(basis.ConfirmsUnusedSelection(nonce,floor,other));
    }

    [Fact]
    public void OwnRenameAndUndoPreserveBothPricesAndLinksAndRequireTheNativeAfterImage()
    {
        var before=Original();
        var cmd=new SqlCatalogRenameCommand(before,"Листовой металл","кг",Guid.NewGuid(),session);
        Assert.Equal("листовой металл|кг",cmd.Desired.Key);
        Assert.Equal(before.Item.Links,cmd.Desired.Links);
        Assert.All(cmd.Intent.Changes,c=>{Assert.Equal(SqlWriteEntity.CatalogItem,c.Target.Entity);Assert.Equal(27L,c.Target.Id);});
        Assert.Equal(new[]{"key","name","unit"},cmd.Intent.Changes.Select(c=>c.Target.Field));
        var after=before with { Item=cmd.Desired };
        var receipt=new SqlWriteReceipt(cmd.Intent,
            cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        Assert.Equal(before.Item,cmd.Inverse(session,ack,after).Desired);
        Assert.Throws<InvalidOperationException>(()=>cmd.Inverse(Guid.NewGuid(),ack,after));
        Assert.False(cmd.Matches(after with{ Item=after.Item with{ Id=128 } }));
        Assert.False(cmd.Matches(after with{ Item=after.Item with{ Links=new string('B',64) } }));
        Assert.False(cmd.Matches(after with{ Nonce=Guid.NewGuid().ToString("N") }));
        Assert.False(cmd.Matches(after with{ Cursor=new(Guid.NewGuid(),14,9,47) }));
        Assert.False(cmd.Matches(after with{ Cursor=new(floor.ProtocolEpoch,12,9,47) }));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.Inverse(session,ack,before));
        Assert.Throws<InvalidOperationException>(()=>cmd.Inverse(session,new(SqlWriteExecutionState.Unconfirmed),after));
    }

    [Fact]
    public void RedoReversesOnlyItsOwnConfirmedUndoWithFreshOperationAndUnchangedReferences()
    {
        var before=Original();
        var forward=new SqlCatalogRenameCommand(before,"Changed",before.Item.Unit,Guid.NewGuid(),session);
        static SqlWriteExecutionResult Ack(SqlCatalogRenameCommand c)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        var undo=forward.Inverse(session,Ack(forward),before with { Item=forward.Desired });
        var restored=before with { Item=undo.Desired };
        Assert.Equal(before.Item,restored.Item);
        var redo=undo.Inverse(session,Ack(undo),restored);
        Assert.Equal(forward.Desired,redo.Desired);
        Assert.Equal(3,new[]{forward,undo,redo}.Select(c=>c.Intent.OperationId).Distinct().Count());
        Assert.All(redo.Intent.Changes,c=>Assert.Equal(SqlWriteEntity.CatalogItem,c.Target.Entity));
        Assert.Throws<InvalidOperationException>(()=>undo.Inverse(session,Ack(forward),restored));
        Assert.Throws<InvalidOperationException>(()=>undo.Inverse(Guid.NewGuid(),Ack(undo),restored));
        Assert.Throws<InvalidOperationException>(()=>undo.Inverse(session,new(SqlWriteExecutionState.Unconfirmed),restored));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.Inverse(session,Ack(undo),restored with {
            Item=restored.Item with { Links=new string('B',64) } }));
        Assert.Equal(before.Item,redo.Inverse(session,Ack(redo),restored with { Item=redo.Desired }).Desired);
    }

    [Fact]
    public void IncompleteOrOversizeSourceAndNoOpAreNotWrites()
    {
        var before=Original();
        foreach(var invalid in new[]{before.Item with{Id=0},before.Item with{Uses=257},before.Item with{Uses=-1},
            before.Item with{Key="другая|шт"},before.Item with{Links=""}})
            Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogRenameCommand(before with{Item=invalid},
                "Новое имя","шт",Guid.NewGuid(),session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogRenameCommand(before,"Лист","шт",Guid.NewGuid(),session));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlCatalogRenameCommand(before,"","шт",Guid.NewGuid(),session));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("27", true)]
    [InlineData("28", false)]
    [InlineData("27,27", false)]
    public void LockedTargetCanOnlyBeAbsentOrTheSamePhysicalRow(string ids,bool expected)
    {
        using var rows=new DataTable();
        rows.Columns.Add("id",typeof(long));
        foreach(var value in ids.Split(',',StringSplitOptions.RemoveEmptyEntries)) rows.Rows.Add(long.Parse(value));
        using var reader=rows.CreateDataReader();
        Assert.Equal(expected,SqlCatalogRenameCommand.IsUnmerged(reader,27));
    }

    [Fact]
    public void OrdinaryCatalogRenameUsesOnlyNativeRangesAndTheExistingAdministrativeSetup()
    {
        var ranges=SqlCatalogRenameCommand.RangeIndexesSql;
        foreach(var required in new[]{"N'dbo.positions',N'catalog_item_id'","N'dbo.price_history',N'item_id'"})
            Assert.Contains(required,ranges);
        Assert.Contains("k.key_ordinal=1 AND k.is_included_column=0",ranges);
        Assert.Contains("ix.has_filter=0",ranges);
        Assert.Contains("ix.allow_row_locks=1",ranges);
        Assert.Contains("col.user_type_id=col.system_type_id",ranges);
        Assert.Contains(SqlCatalogRenameCommand.NativeStoragePredicate,ranges);
        Assert.Contains("i.is_unique=1",ranges);
        var ddl=SqlCatalogRenameCommand.PriceHistoryIndexDdl;
        Assert.Contains("CREATE INDEX [IX_gmc_catalog_price_history_item_id] ON dbo.price_history(item_id)",ddl);
        Assert.Contains("Cannot prepare the exact catalog range index",ddl);
        foreach(var forbidden in new[]{"DROP ","ALTER ","GRANT ","INSERT ","UPDATE ","DELETE "})
            Assert.DoesNotContain(forbidden,ddl,StringComparison.OrdinalIgnoreCase);
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        string Source(string path)=>File.ReadAllText(Path.Combine(root!.FullName,path));
        var installer=Source("src/GmcSmeta.Core/Db/SqlRuntimeInstaller.cs");
        var prepare=installer.IndexOf("SqlCatalogRenameCommand.EnsureRequiredRanges(conn,tx)",StringComparison.Ordinal);
        Assert.True(prepare>=0 && prepare<installer.IndexOf("INSERT dbo.gmc_write_adapters",StringComparison.Ordinal));
        Assert.Contains("kind!=SqlCatalogRenameCommand.FixtureKind || catalogRenameReady",installer);
        var upgrade=Source("src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs");
        Assert.Contains("EnableKind(conn,tx,target,deployment,epoch,SqlCatalogRenameCommand.FixtureKind",upgrade);
        Assert.Contains("SqlCatalogRenameCommand.ReviewedShape",upgrade);
        Assert.Contains("SqlCatalogRenameCommand.EnsureRequiredRanges(c,t)",upgrade);
        var program=Source("tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs");
        var status=program.Split("if (catalogRenameStatus || catalogMergeStatus || catalogHistoryMergeStatus || catalogLeafMergeStatus || catalogDeleteStatus || companyContactStatus || companyCreateStatus || companyDeleteStatus || companyMetadataStatus)")[1].Split("if (args[0]")[0];
        Assert.Contains("IsolationLevel.Snapshot",status);
        Assert.Contains("HasExactInstallation",status);
        Assert.Contains("SqlCatalogRenameCommand.ReviewedShape",status);
        Assert.DoesNotContain("EnsureRequiredRanges",status);
        Assert.Contains("Ready=enabled&&nativeRanges",status);
        var backup=program.IndexOf("var backupPath = Backup(",StringComparison.Ordinal);
        Assert.True(backup>=0 && backup<program.IndexOf("=> SqlRuntimeObjectCreateUpgrade.EnableCatalogRename",StringComparison.Ordinal));
        var writer=Source("src/GmcSmeta.Core/Db/SqlCatalogRenameCommand.cs");
        Assert.Contains("SqlCatalogPurchaseIndexes.CreateSql(3)",writer);
        Assert.Contains("SqlCatalogPurchaseIndexes.CreatePriceHistorySql()",writer);
        Assert.Contains("SqlCatalogFillWorkRanges.IndexNames(conn,tx,RangeIndexesSql",writer);
        Assert.Contains("SqlServerCatalog.RenameUnmerged",writer);
        Assert.Contains("Read(conn,tx,Desired.Id,true,default) != Desired",writer);
        var ui=Source("src/GmcSmeta.App/CatalogWindow.ScopedRename.cs");
        Assert.DoesNotContain("EnsureRequiredRanges",ui);
        Assert.Contains("SqlCatalogRenameCommand.FromEditor",ui);
    }

    [Fact]
    public void CapabilityIsExactAndOrdinaryInstallationCanEnableTheExistingTypedAdapter()
    {
        const string kind=SqlCatalogRenameCommand.FixtureKind;
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        using var sql=new SqlCommand();
        var proof=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(sql);
        Assert.Equal(kind,sql.Parameters["@manifestCatalogRenameKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),@manifestCatalogRenameKind)",proof);
        using var fence=new SqlCommand();
        SqlWriteProtocolAdmission.AppendCatalogRenameRecoveryFence(fence);
        Assert.Equal(kind,fence.Parameters["@catalogFenceKind"].Value);
        Assert.Contains(SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate,fence.CommandText);
        var cmd=new SqlCatalogRenameCommand(Original(),"Иное","шт",Guid.NewGuid(),session);
        Assert.Equal(nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(kind,cmd));
        using var enter=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(enter,cmd.Intent,schema32FixtureNonce:nonce);
        Assert.Contains("enabled=1 AND DATALENGTH(kind)=DATALENGTH(@kind)",enter.CommandText);
    }
}
