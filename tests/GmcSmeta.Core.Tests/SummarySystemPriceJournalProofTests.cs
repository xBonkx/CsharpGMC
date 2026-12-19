using GmcSmeta.Core.Db;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySystemPriceJournalProofTests
{
    static SqlScopedNumericCell Row(long id, double? native, bool formula)
    {
        var b=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string name, object value)=>typeof(SqlNoteWriteBaseline)
            .GetField($"<{name}>k__BackingField", BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(b,value);
        Set(nameof(b.Schema32Fixture),true); Set(nameof(b.ProtocolEpoch),new Guid("11111111-2222-3333-4444-555555555555"));
        Set(nameof(b.ObjectId),13L); Set(nameof(b.ContractId),12L); Set(nameof(b.SystemId),14L);
        Set(nameof(b.PositionId),id); Set(nameof(b.Field),"note"); Set(nameof(b.Name),SqlWriteValue.From("Фланец"));
        Set(nameof(b.Unit),SqlWriteValue.From("шт")); Set(nameof(b.CatalogId),SqlWriteValue.From(null)); Set(nameof(b.Form),SqlWriteValue.From(""));
        return new(b,SqlPositionNumericField.SalePrice,SqlWriteValue.From(native),
            SqlFormulaKeyEvidence.Read(SqlWriteValue.From(formula?"{\"price\":\"=10+2\",\"qty\":\"=2+2\"}":"{\"qty\":\"=2+2\"}"),"price"));
    }
    static SqlCostGroupOriginal Group(SqlScopedNumericCell cell, SqlCostGroupMode mode,long hidden)=>
        mode == SqlCostGroupMode.System ? SqlCostGroupOriginal.FromOwnedSummary([cell],mode,systemId:14,fullGroupIds:[15,hidden]) :
        SqlCostGroupOriginal.FromOwnedSummary([cell],mode,name:"Фланец",unit:"шт",fullGroupIds:[15,hidden]);
    static SqlPurchasePriceKeyCommand Build(SqlScopedNumericCell cell,SqlCostGroupOriginal g)=>
        SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(Guid.NewGuid().ToString("N"),[cell],Guid.NewGuid(),Guid.NewGuid(),
            new Dictionary<long,string>{{15,"44.25"}},Guid.NewGuid(),g,requireInEstimate:true);
    static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand c)=>new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
    [Fact]
    public void FilteredSystemOwnsMembershipWithSameCountReplacementButOnlyWritesVisibleId()
    {
        var cell=Row(15,null,true); var ab=Group(cell,SqlCostGroupMode.System,16); var ac=Group(cell,SqlCostGroupMode.System,19);
        var c=Build(cell,ab);
        Assert.True(SummaryCommandPolicy.CanEdit("system","m_uprice",false,false,1,0,false));
        Assert.False(SummaryCommandPolicy.CanEdit("system","m_uprice",false,false,1,0,true));
        Assert.Equal("fixture32_position_numeric",c.Kind);
        Assert.Equal(new long[]{15},ab.PositionIds.ToArray()); Assert.Equal(ab.PositionIds,ac.PositionIds);
        Assert.NotEqual(ab.Evidence,ac.Evidence); Assert.Contains(ab.Evidence,c.Intent.Expectations);
        Assert.All(c.Intent.Changes,x=>Assert.Equal(15L,x.Target.Id));
        var undo=c.CreateInverse(c.Intent.ClientSessionId,Confirm(c),Guid.NewGuid());
        var redo=undo.CreateInverse(c.Intent.ClientSessionId,Confirm(undo),Guid.NewGuid());
        Assert.Contains(ab.Evidence,undo.Intent.Expectations); Assert.Contains(ab.Evidence,redo.Intent.Expectations);
        Assert.Equal(cell.Value,undo.Intent.Changes.Single(x=>x.Target.Field=="price").Desired);
        Assert.Equal(cell.FormulaEvidence,undo.Intent.Changes.Single(x=>x.Target.Field=="formula_price").Desired);
        Assert.Equal(c.Intent.Changes.ToArray(),redo.Intent.Changes.ToArray());
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PublishedReceiptWouldDetectOneUlpAtSameDisplayedKopeck(bool noop)
    {
        var cell=Row(15,noop?44.25d:null,!noop); var c=Build(cell,Group(cell,SqlCostGroupMode.System,16)); var receipt=Confirm(c).Receipt!;
        Assert.Equal(noop,c.Intent.Changes.All(x=>x.Expected.Equals(x.Desired)));
        var exact=Row(15,44.25d,false); var changed=Row(15,Math.BitIncrement(44.25d),false);
        Assert.Equal($"{(double)exact.Value.Value!:F2}",$"{(double)changed.Value.Value!:F2}");
        var map=new Dictionary<(long,string),SqlScopedNumericCell>{{(15,"price"),exact}};
        Assert.True(c.MatchesOwnedReadback(receipt,map)); map[(15,"price")]=changed; Assert.False(c.MatchesOwnedReadback(receipt,map));
    }
    [Fact]
    public void SystemRequiresABoundActiveSelectorAndExactFullMembership()
    {
        var cell = Row(15, 44.25d, false);
        Assert.Throws<ArgumentException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            [cell], SqlCostGroupMode.System, systemId: 0));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            [cell], SqlCostGroupMode.System, systemId: 17));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            [cell], SqlCostGroupMode.System, systemId: 14, fullGroupIds: [15, 16, 16]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummary(
            [cell], SqlCostGroupMode.System, systemId: 14, fullGroupIds: [16, 19]));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.SalePrice, true, true)]
    [InlineData(SqlPositionNumericField.WorkCost, true, true)]
    [InlineData(SqlPositionNumericField.WorkSell, true, true)]
    [InlineData(SqlPositionNumericField.PurchasePrice, true, false)]
    [InlineData(SqlPositionNumericField.SalePrice, false, false)]
    // Work fields have no stored formula, so their existing out_of_kp dependency
    // always binds them to the estimate even when the caller omits the flag.
    [InlineData(SqlPositionNumericField.WorkCost, false, true)]
    [InlineData(SqlPositionNumericField.WorkSell, false, true)]
    public void SystemProofAdmitsOnlyOwnedPriceFieldsInEstimate(SqlPositionNumericField field, bool inEstimate, bool expected)
    {
        var native = Row(15, 44.25d, false);
        var cell = new SqlScopedNumericCell(native.Identity, field, native.Value, SqlWriteValue.From(null));
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            Guid.NewGuid().ToString("N"), [cell], Guid.NewGuid(), Guid.NewGuid(), new Dictionary<long, string> { [15] = "44.25" },
            Guid.NewGuid(), Group(cell, SqlCostGroupMode.System, 16), requireInEstimate: inEstimate);
        Assert.Equal(expected, command.RequiresOwnedSummarySaleJournalProof);
        if (expected) Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.WorkCost)]
    [InlineData(SqlPositionNumericField.WorkSell)]
    public void DirectSummaryWorkPriceRequiresTerminalJournalProof(SqlPositionNumericField field)
    {
        var native = Row(15, 44.25d, false);
        var cell = new SqlScopedNumericCell(native.Identity, field, native.Value, SqlWriteValue.From(null));
        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"), cell,
            Guid.NewGuid(), Guid.NewGuid(), "55", requireInEstimate: true);
        Assert.False(command.RequiresOwnedSummarySaleJournalProof);
        Assert.True(command.RequiresOwnedSummaryWorkJournalProof);
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        var undo = command.CreateInverse(command.Intent.ClientSessionId, Confirm(command), Guid.NewGuid());
        Assert.True(undo.RequiresOwnedSummaryWorkJournalProof);
        Assert.Throws<InvalidOperationException>(() => undo.Apply(null!, null!, undo.Intent));
    }

    [Theory]
    [InlineData(SqlCostGroupMode.Same,"save")]
    [InlineData(SqlCostGroupMode.System,"save")]
    [InlineData(SqlCostGroupMode.System,"unchanged")]
    [InlineData(SqlCostGroupMode.System,"undo")]
    [InlineData(SqlCostGroupMode.System,"redo")]
    public void GenericApplyMustRejectThisPriceBeforeItRequestsADatabase(SqlCostGroupMode mode,string phase)
    {
        var noop=phase=="unchanged"; var cell=Row(15,noop?44.25d:null,!noop);
        var c=Build(cell,Group(cell,mode,16)); var session=c.Intent.ClientSessionId;
        if(phase is "undo" or "redo") c=c.CreateInverse(session,Confirm(c),Guid.NewGuid());
        if(phase=="redo") c=c.CreateInverse(session,Confirm(c),Guid.NewGuid());
        var err=Assert.Throws<InvalidOperationException>(()=>c.Apply(null!,null!,c.Intent));
        Assert.Contains("requires terminal journal proof",err.Message);
    }
}
