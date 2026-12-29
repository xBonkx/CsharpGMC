using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimatePurchasePairBurstTests
{
    [Fact]
    public void AtomicPairAndUnrelatedNoteKeepSeparateReceiptsAndOwnInverse()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        SqlNoteWriteBaseline Original(long id, string name)
        {
            using var table = new DataTable();
            Type[] columns = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),
                typeof(long),typeof(string),typeof(string),typeof(string),typeof(string)];
            for (var i = 0; i < columns.Length; i++) table.Columns.Add($"c{i}", columns[i]);
            table.Rows.Add(epoch, 3L, 2L, name, "шт", DBNull.Value, "", "КП", "Раздел", "");
            using var reader = table.CreateDataReader();
            reader.Read();
            return new(reader, 5, id, schema32Fixture: true);
        }
        SqlScopedNumericCell Cell(long id, double? price) => new(Original(id, "Труба"),
            SqlPositionNumericField.PurchasePrice, SqlWriteValue.From(price), SqlWriteValue.From(null));
        SqlScopedNumericCell[] cells = [Cell(11, null), Cell(12, 12.5)];
        var key = EstimateGroups.Key("Труба", "шт");
        var group = SqlCostGroupOriginal.FromOwnedEstimate(cells, key);
        var pair = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, cells, Guid.NewGuid(), session,
            cells.ToDictionary(c => c.PositionId, _ => "15,25"), Guid.NewGuid(), group,
            requireInEstimate: true, formulaCreationFromEstimateEditor: true);
        var note = SqlSchema32NoteCommand.Create(nonce, Original(13, "Кран"), Guid.NewGuid(), session, "Проверено");
        static SqlWriteReceipt Apply(SqlWriteIntent intent) => new(intent,
            intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var purchased = Apply(pair.Intent);
        var annotated = Apply(note.Intent);
        var basis = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var end = new SqlWriteFeedCursor(epoch, 12, 1, 7);
        SqlWriteNotification Event(SqlWriteReceipt r, int version) => SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r, epoch), r.OperationId, session, epoch, r.RequestFingerprint, version);
        var page = new SqlWriteFeedPage(end, [Event(purchased, 11), Event(annotated, 12)]);
        Assert.True(page.ProvesCellWrites(basis, [purchased, annotated]));
        Assert.False(page.ProvesCellWrites(basis, [purchased]));
        var after = cells.ToDictionary(n => (n.PositionId, "purchase_price"), n => Cell(n.PositionId, 15.25));
        Assert.True(pair.MatchesOwnedReadback(purchased, after));
        after[(12, "purchase_price")] = Cell(12, 12.5);
        Assert.False(pair.MatchesOwnedReadback(purchased, after));
        var undo = pair.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, purchased), Guid.NewGuid());
        Assert.Contains(group.Evidence, undo.Intent.Expectations);
        Assert.All(undo.Intent.Changes, c => Assert.Equal(
            purchased.Changes.Single(old => old.Target == c.Target).Before, c.Desired));
        Assert.DoesNotContain(undo.Intent.Changes, c => c.Target.Id == 13);
        Assert.Throws<InvalidOperationException>(() => pair.CreateInverse(Guid.NewGuid(),
            new(SqlWriteExecutionState.ConfirmedApplied, purchased), Guid.NewGuid()));
        Assert.False(EstimateGroups.SameMembers([(11L,"Труба","шт",true,false),
            (12L,"Труба","шт",true,false),(14L,"Труба","шт",true,false)], key, [11L,12L]));
    }

    [Fact]
    public void EstimateEditorUsesTheSameFifoWithoutGrantingAGroupMemberAnotherEdit()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedCells.cs")))
            dir = dir.Parent ?? throw new DirectoryNotFoundException();
        var source = File.ReadAllText(Path.Combine(dir.FullName, "src", "GmcSmeta.App", "EstimateView.ScopedCells.cs"));
        Assert.Contains("return AcceptEstimatePurchasePair(row, field, input, ids, originals, nonce, ownerBeforeAdmission);", source);
        var accept=source.Split("private bool AcceptEstimatePurchasePair(")[1].Split("private static EstimatePurchasePair PreparedEstimatePricePair(")[0];
        Assert.Contains("var accepted=EnqueueScopedBurstInput(burst, ids[0], field, input", accept);
        Assert.Contains("return accepted;",accept);
        Assert.Contains("field == \"note\" && !Members.Contains(id)", source);
        Assert.Contains("!pair.AllowsNext(row.Id, field)", source);
        Assert.Contains("_cellRecovery.Begin(pair!.Members, field, input, name)", source);
        Assert.Contains("pair.AllowsNext(id, field)", source);
    }
}
