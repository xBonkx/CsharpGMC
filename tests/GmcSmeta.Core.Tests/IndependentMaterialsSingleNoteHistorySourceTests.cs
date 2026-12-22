using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentMaterialsSingleNoteHistorySourceTests
{
    [Fact]
    public void SingleNoteHistoryWaitsForMaterialsPublicationAndRechecksHandoff()
    {
        static string Read(string name)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir.FullName, "src", "GmcSmeta.App", name))) dir = dir.Parent!;
            return File.ReadAllText(Path.Combine(dir.FullName, "src", "GmcSmeta.App", name));
        }

        var router = Read("EstimateView.ScopedDiscount.cs");
        Assert.Contains("IsVisibleMaterialsSingleNoteHistory(steps[^1].Command) && !MaterialsSingleNoteHistoryPublished(steps[^1])", router);
        Assert.Contains("CaptureMaterialsSingleNoteHistoryOwner(undo, previous)", router);
        var feed = Read("EstimateView.ScopedMaterialsFeed.cs");
        Assert.Contains("note.MatchesSingleMaterialNoteReadback(receipt, cells.AdditionalText)", feed);
        Assert.Contains("MaterialHistoryPublicationCurrent(note.Kind, note.Nonce)", feed);
        Assert.Contains("MaterialsRowsPublished(data)", feed);
        Assert.Contains("ReferenceEquals(item, grid.CurrentCell.Item)", feed);
        Assert.Contains("CaptureMaterialsScalarHistoryOwner(undo, previous", feed);
        Assert.Contains("visit == _materialsFeedVisit && load == _materialsLoadVersion", feed);
    }
    [Fact]
    public void ParentEstimateCanReuseOnlyTheSingleOwnMaterialNoteInThisCompleteWindow()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var basis=new SqlWriteFeedCursor(epoch,10,1,7);var end=new SqlWriteFeedCursor(epoch,11,1,7);
        var target=new SqlWriteTarget(SqlWriteEntity.Position,42,"cost_note");
        SqlWriteReceipt Make(params SqlWriteTarget[] keys)
        {
            var intent=new SqlWriteIntent(Guid.NewGuid(),session,SqlSchema32NoteCommand.CommandKind,
                keys.Select(k=>new SqlWriteChange(k,SqlWriteValue.From(null),SqlWriteValue.From("пометка"))),protocolEpoch:epoch);
            return new(intent,intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        }
        var own=Make(target);
        SqlWriteNotification Event(SqlWriteReceipt r)=>new(r.OperationId,r.ClientSessionId,epoch,r.RequestFingerprint,
            11,r.Changes.Select(c=>c.Target).ToArray());
        var page=new SqlWriteFeedPage(end,[Event(own)]);
        Assert.True(page.ProvesCellWrites(basis,[own],singleMaterialNote:true));
        Assert.False(page.ProvesCellWrites(basis,[own])); // ordinary estimate writes do not acquire a new field
        Assert.False(page.ProvesCellWrites(basis,[Make(target)],singleMaterialNote:true)); // other operation
        Assert.False(new SqlWriteFeedPage(end,[Event(own),Event(Make(target))]).ProvesCellWrites(basis,[own],true));
        Assert.False(new SqlWriteFeedPage(end,[Event(own)],reason:"retention").ProvesCellWrites(basis,[own],true));
        Assert.False(new SqlWriteFeedPage(end,[Event(own)],more:true).ProvesCellWrites(basis,[own],true));
        var grouped=Make(target,new(SqlWriteEntity.Position,43,"cost_note"));
        Assert.False(new SqlWriteFeedPage(end,[Event(grouped)]).ProvesCellWrites(basis,[grouped],true));
    }

    [Theory]
    [InlineData(null, "записано")]
    [InlineData("", "записано")]
    [InlineData("  исходное  ", "")]
    public void ExactRereadUnlocksOnlyTheSessionsOwnSingleNote(string? before, string input)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        SqlNoteWriteBaseline Row(long id, string? value, long? parent = null, SqlSectionIdentity? owner = null)
        {
            var row = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string key, object? v) => typeof(SqlNoteWriteBaseline).GetField($"<{key}>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(row, v);
            Set(nameof(row.ProtocolEpoch), epoch); Set(nameof(row.Schema32Fixture), true); Set(nameof(row.ContractId), 2L);
            Set(nameof(row.ObjectId), 4L); Set(nameof(row.SystemId), 6L); Set(nameof(row.PositionId), id);
            Set(nameof(row.Field), "cost_note"); Set(nameof(row.OriginalNote), SqlWriteValue.From(value));
            Set(nameof(row.Name), SqlWriteValue.From("Клапан")); Set(nameof(row.Unit), SqlWriteValue.From("шт"));
            Set(nameof(row.CatalogId), SqlWriteValue.From(null)); Set(nameof(row.Form), SqlWriteValue.From(""));
            Set(nameof(row.ParentId), parent); Set(nameof(row.EstimateScalarOnly), owner is not null); Set(nameof(row.NoteOwner), owner);
            return row;
        }
        var original = SqlSchema32NoteCommand.Create(Guid.NewGuid().ToString("N"), Row(8, before),
            Guid.NewGuid(), session, input);
        static SqlWriteExecutionResult Confirm(SqlSchema32NoteCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
            new(cmd.Intent, cmd.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        var confirmed = Confirm(original);
        var cells = new Dictionary<(long,string), SqlNoteWriteBaseline> { [(9,"cost_note")] = Row(9,"коллега") };
        bool Matches() => original.MatchesSingleMaterialNoteReadback(confirmed.Receipt!, cells);
        Assert.False(Matches()); // failed or incomplete tab read, despite parent ACK
        cells[(8,"cost_note")] = Row(8,input, parent: 10);
        Assert.False(Matches());
        cells[(8,"cost_note")] = Row(8,input, owner: new(2,4,epoch,"","main",null,null,null,"",null,null,null,true,true));
        Assert.False(Matches());
        cells[(8,"cost_note")] = Row(8, input);
        Assert.True(Matches());
        var undo = original.CreateInverse(session, confirmed, Guid.NewGuid());
        var only = Assert.Single(undo.Intent.Changes);
        Assert.Equal(8L, only.Target.Id);
        Assert.Equal(before, only.Desired.Value);
        Assert.Throws<InvalidOperationException>(() => original.CreateInverse(Guid.NewGuid(), confirmed, Guid.NewGuid()));
        var undone = Confirm(undo);
        cells[(8,"cost_note")] = Row(8, before);
        Assert.True(undo.MatchesSingleMaterialNoteReadback(undone.Receipt!, cells));
        cells[(8,"cost_note")] = Row(8, before is null ? "" : null);
        Assert.False(undo.MatchesSingleMaterialNoteReadback(undone.Receipt!, cells));
    }
}
