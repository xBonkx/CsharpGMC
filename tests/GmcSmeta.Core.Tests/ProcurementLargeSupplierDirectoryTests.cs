using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementLargeSupplierDirectoryTests
{
    [Fact]
    public void PagesKeepExactIdentityEvenForDisplayEquivalentNamesBeyond5000()
    {
        var epoch = Guid.NewGuid();
        var rows = Enumerable.Range(5001, 101).Select(i => (Id:(long)i,Name: i==5001 ? " Aсс " : i==5002 ? "AСС" : "Поставщик")).ToArray();
        var first = SqlSupplierChoice.MakeDirectoryPage(5000,rows,epoch);
        Assert.Equal(100,first.Choices.Count);
        Assert.Equal(5100L,first.NextAfterId);
        Assert.Equal(" Aсс ",first.Choices[0].Name);
        Assert.Equal(5001L,first.Choices[0].Id);
        Assert.Equal(5002L,first.Choices[1].Id);
        Assert.All(first.Choices,c => Assert.Equal(epoch,c.ProtocolEpoch));
        var last = SqlSupplierChoice.MakeDirectoryPage(first.NextAfterId!.Value,rows[100..],epoch);
        Assert.Equal(5101L,Assert.Single(last.Choices).Id);
        Assert.Null(last.NextAfterId);
        var noMatch = SqlSupplierChoice.MakeDirectoryPage(5000,rows,epoch,"Несуществующий поставщик");
        Assert.Empty(noMatch.Choices);
        Assert.Equal(5100L,noMatch.NextAfterId); // A rare search cannot scan the remaining directory.
        Assert.All(SqlSupplierChoice.MakeDirectoryPage(5000,rows,epoch,"поставщик").Choices,
            item=>Assert.True(item.Id>=5003 && item.Id<=5100));
        Assert.False(SqlSupplierChoice.TryResolveDirectoryName(null,"AСС",out _));
        Assert.False(SqlSupplierChoice.TryResolveDirectoryName(first.Choices,"AСС",out _));
        Assert.True(SqlSupplierChoice.TryResolveDirectoryName(null,"",out var cleared));
        Assert.Null(cleared);
    }

    [Fact]
    public void RejectsWrongPageBoundsAndAmbiguousPhysicalIdentity()
    {
        var epoch = Guid.NewGuid();
        Assert.Throws<InvalidDataException>(() => SqlSupplierChoice.MakeDirectoryPage(42,[(42,"old")],epoch));
        Assert.Throws<InvalidDataException>(() => SqlSupplierChoice.MakeDirectoryPage(8,[(10,"A"),(10,"B")],epoch));
        Assert.Throws<InvalidDataException>(() => SqlSupplierChoice.MakeDirectoryPage(8,[(10,"A"),(9,"B")],epoch));
        Assert.Empty(SqlSupplierChoice.MakeDirectoryPage(8,[(10,"   ")],epoch).Choices);
        Assert.Throws<InvalidDataException>(() => SqlSupplierChoice.MakeDirectoryPage(0,
            Enumerable.Range(1,102).Select(i=>((long)i,"Name")).ToArray(),epoch));
    }

    [Fact]
    public void ChosenNativeIdentityUsesSameReceiptAndUndoAsExistingAssignment()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(identity,value);
        Set(nameof(identity.Schema32Fixture),true);
        Set(nameof(identity.ProtocolEpoch),epoch);
        Set(nameof(identity.PositionId),31L);
        Set(nameof(identity.ContractId),32L);
        Set(nameof(identity.ObjectId),33L);
        Set(nameof(identity.SystemId),34L);
        foreach (var field in new[]{ nameof(identity.Name), nameof(identity.Unit), nameof(identity.Form), nameof(identity.CatalogId) })
            Set(field,SqlWriteValue.From(null));

        var original = new SqlProcurementFieldOriginal(identity, 75, SqlProcurementField.Supplier, SqlWriteValue.From(9L),
            SqlWriteValue.From("shop"), "Цех");
        var selected = Assert.Single(SqlSupplierChoice.MakeDirectoryPage(5000, [(5517,"Имя  ")], epoch).Choices);
        SqlProcurementFieldCommand Assign(SqlSupplierChoice? choice) =>
            SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce, [original], Guid.NewGuid(), owner, choice, Guid.NewGuid());

        var command = Assign(selected);
        Assert.Contains(command.Intent.Expectations,e => e.Target == new SqlWriteTarget(SqlWriteEntity.Supplier,5517,"name") &&
            e.Expected.Equals(SqlWriteValue.From("Имя  ")));
        Assert.Contains(command.Intent.Changes,c => c.Target == new SqlWriteTarget(SqlWriteEntity.Procurement,75,"supplier_id") &&
            c.Expected.Equals(SqlWriteValue.From(9L)) && c.Desired.Equals(SqlWriteValue.From(5517L)));
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.Equal("Имя  ",Assert.Single(command.AdvanceConfirmed(owner,ack)).SupplierName);
        var inverse = command.CreateInverse(owner,ack,Guid.NewGuid());
        Assert.Contains(inverse.Intent.Changes,c=>c.Target.Field == "supplier_id" && c.Desired.Equals(SqlWriteValue.From(9L)));
        Assert.Contains(inverse.Intent.Changes,c=>c.Target.Field == "source" && c.Desired.Equals(SqlWriteValue.From("shop")));
        Assert.Throws<ArgumentException>(()=>Assign(new(5517,"Имя  ",Guid.NewGuid())));
        Assert.Throws<ArgumentException>(()=>Assign(new(9,"Цех переименован",epoch)));
    }

    [Fact]
    public void OverflowPickerUsesExactChoiceAndOriginalContextBeforeOneCommonWriter()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.ScopedCells.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var pane = File.ReadAllText(Path.Combine(app,"ProcurementPane.ScopedCells.cs"));
        int begin = pane.IndexOf("private void AssignScopedBuySupplier",StringComparison.Ordinal);
        pane = pane[begin..pane.IndexOf("private static readonly SqlProcurementField[] ScopedDetailFields",begin,StringComparison.Ordinal)];
        Assert.Contains("if (basis.Suppliers is null)",pane);
        Assert.Contains("visit != _controlExportVisibilityGeneration",pane);
        Assert.Contains("selectionVersion != _scopedBuySelectionVersion",pane);
        Assert.Contains("originals.SequenceEqual(current)",pane);
        Assert.Contains("choice = picker.Choice",pane);
        var recheck = pane.LastIndexOf("if (!Current())",StringComparison.Ordinal);
        Assert.True(recheck>pane.IndexOf("picker.ShowDialog()",StringComparison.Ordinal));
        Assert.True(recheck<pane.IndexOf("AssignOwnedSchema32Supplier",StringComparison.Ordinal));
        Assert.Single(pane.Split("AssignOwnedSchema32Supplier(",StringSplitOptions.None).Skip(1));
        var picker = File.ReadAllText(Path.Combine(app,"ProcurementSupplierPickerDialog.cs"));
        Assert.Contains("Choice = row.Choice",picker);
        Assert.Contains("ReferenceEquals(entry, row)",picker);
        Assert.Contains("_request?.Cancel()",picker);
        var sql = File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlSupplierChoice.cs"));
        Assert.Contains("SELECT TOP (@limit) id,name FROM dbo.suppliers",sql);
        Assert.Contains("cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, observed, out _, SqlPositionFeedFields.Supplier)",sql);
        Assert.Contains("WHERE id>@after",sql);
        Assert.DoesNotContain("CHARINDEX",sql);
        Assert.Contains("name.Contains(search",sql);
        Assert.Contains("ReferenceEquals(request, _request)",picker);
        Assert.Contains("DialogResult = true",picker);
        Assert.DoesNotContain("ExecutePrepared",picker);
    }
}
