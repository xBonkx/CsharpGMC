using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsSummaryQuantityNavigationTests
{
    [Fact]
    public void SummaryAloneRequestsQuantityCommitBeforeCheckingPendingEditor()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        var app=Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var host=File.ReadAllText(Path.Combine(app,"ContractActsWorkspace.xaml.cs"));
        var editor=File.ReadAllText(Path.Combine(app,"ActsEditorView.xaml.cs"));
        var method=editor[editor.IndexOf("internal bool TryCommitWorkspaceNavigation(",StringComparison.Ordinal)
            ..editor.IndexOf("private Task BindDocument(",StringComparison.Ordinal)];
        Assert.Contains("EmbeddedEditor.TryCommitWorkspaceNavigation(commitQuantity: true)",host);
        var pre=method.IndexOf("HasWorkspaceActivity(includeGridEdit: !commitQuantity)",StringComparison.Ordinal);
        var commit=method.IndexOf("GridEditInteraction.TryCommitEditor(ActGrid)",StringComparison.Ordinal);
        var post=method.IndexOf("return CanNavigateWorkspace;",StringComparison.Ordinal);
        Assert.True(pre>=0 && pre<commit && commit<post,"Do not block the explicit commit on its own editor, or leave before confirmation.");
        Assert.Contains("TryCommitWorkspaceNavigation(commitQuantity: false)",method);
        Assert.Contains("HasCacheActivity => HasWorkspaceActivity(includeGridEdit: true)",editor);
    }

    [Theory]
    [InlineData("1",true)]
    [InlineData("2,25",true)]
    [InlineData("123",false)]
    public async Task PlainQuantityQueuesOnlyAnInBalanceOperation(string input,bool admitted)
    {
        var epoch=Guid.NewGuid();
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(epoch,7,41,31,"0000000000000001","X","","1",date,date,date,"sum","main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        var header=(SqlActChargeOriginal)ctor.Invoke([scope,51L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
        var row=new SqlActQuantityCommand.Row(51,61,71,SqlWriteValue.From(null),SqlWriteValue.From(2.25d),SqlWriteValue.From(12d),SqlWriteValue.From(0d));
        var parsed=ActQuantityInput.Parse(input,new Dictionary<long,string>());
        var owner=Guid.NewGuid();
        SqlWritePreparedCommand Prepare()
        {
            var command=SqlActQuantityCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),
                new(header,[row],[]),Guid.NewGuid(),owner,new Dictionary<long,decimal>{[row.PositionId]=parsed.Quantity});
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        var sends=0;
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(owner,epoch,c =>
        {
            sends++;
            return Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))));
        }));
        if(!admitted) { Assert.Throws<ArgumentOutOfRangeException>(Prepare); Assert.Equal(0,sends); return; }
        var packet=Prepare();
        var receipt=await queue.EnqueueScoped(packet,new OrderedWriteGate().Reserve()).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(receipt.Saved);
        Assert.Equal(1,sends);
        var intent=packet.Intent;
        var change=Assert.Single(intent.Changes,c=>c.Target==row.Target);
        Assert.Equal((double)parsed.Quantity,change.Desired.Value);
        Assert.Equal(epoch,intent.ProtocolEpoch);
        Assert.Equal(owner,intent.ClientSessionId);
    }
}
