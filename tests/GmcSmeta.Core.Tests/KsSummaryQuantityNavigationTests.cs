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

    [Fact]
    public void RejectedDraftEndsEditingBeforeShowingCopyableRecovery()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        var app=Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var source=File.ReadAllText(Path.Combine(app,"ActsEditorView.ScopedWrites.cs"));
        var method=source[source.IndexOf("private void CommitScopedQuantity(",StringComparison.Ordinal)
            ..source.IndexOf("private async Task ShowScopedQuantityInputAsync",StringComparison.Ordinal)];
        var rejected=method[method.IndexOf("catch(Exception ex)",StringComparison.Ordinal)..];
        Assert.Contains("box.Text=row.Now;",rejected);
        Assert.Contains("DetachQuantityEditor();",rejected);
        Assert.DoesNotContain("e.Cancel=true",rejected);
        var later=rejected.IndexOf("Dispatcher.BeginInvoke",StringComparison.Ordinal);
        Assert.True(later>rejected.IndexOf("box.Text=row.Now;",StringComparison.Ordinal));
        Assert.Contains("ShowActRecoveryText",rejected[later..]);
        Assert.Contains("raw",rejected);
        Assert.Contains("LastRejectedQuantity.Tag=recovery;",rejected[..later]);
        Assert.Contains("ReferenceEquals(window,Window.GetWindow(this)) && _actId==actId",rejected[later..]);
        Assert.Contains("KsReadRevisionPolicy.IsSameGeneration(generation,attachment,",rejected[later..]);
        Assert.True(rejected.IndexOf("_scopedQuantityRecoveryPending=true;",StringComparison.Ordinal)<later);
        Assert.Contains("finally { _scopedQuantityRecoveryPending=false; }",rejected[later..]);
        Assert.Contains("ScopedCommandReady => !_scopedQuantityRecoveryPending",source);
        var host=File.ReadAllText(Path.Combine(app,"ActsEditorView.xaml.cs"));
        var gate=host[host.IndexOf("private bool HasWorkspaceActivity(",StringComparison.Ordinal)
            ..host.IndexOf("internal bool CanNavigateWorkspace",StringComparison.Ordinal)];
        Assert.Contains("_scopedQuantityRecoveryPending",gate);
        Assert.Contains("CommitScopedQuantity(e);",host);
        Assert.Contains("CellEditEnding=\"ActGrid_CellEditEnding\"",File.ReadAllText(Path.Combine(app,"ActsEditorView.xaml")));
    }

    [Theory]
    [InlineData("1",2.25,true,false)]
    [InlineData("2,25",2.25,true,false)]
    [InlineData("123",2.25,false,false)]
    [InlineData("12",2.5,false,false)]
    [InlineData("0,5",2.5,true,true)]
    [InlineData("12",2.5,false,true)]
    public async Task QuantityQueuesOnlyAnInBalanceOperation(string input,double available,bool admitted,bool fullGraph)
    {
        var epoch=Guid.NewGuid();
        var date=new DateTime(2026,1,1);
        var scope=new SqlActChargeOriginal.Scope(epoch,7,41,31,"0000000000000001","X","","1",date,date,date,"sum","main",null,"7",null,false);
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        var header=(SqlActChargeOriginal)ctor.Invoke([scope,51L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),false,Array.Empty<SqlWriteValue>(),null,null]);
        var row=new SqlActQuantityCommand.Row(51,61,71,SqlWriteValue.From(null),SqlWriteValue.From(available),SqlWriteValue.From(12d),SqlWriteValue.From(0d));
        var parsed=ActQuantityInput.Parse(input,new Dictionary<long,string>());
        var owner=Guid.NewGuid();
        SqlWritePreparedCommand Prepare()
        {
            var nonce=Guid.NewGuid().ToString("N");
            var operation=Guid.NewGuid();
            var basis=new SqlActQuantityCommand.Original(header,[row],[],fullGraph);
            var command=fullGraph
                ? SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,basis,operation,owner,
                    [new(row.PositionId,parsed.Quantity,parsed.Formula,false)],Guid.NewGuid())
                : SqlActQuantityCommand.CreateOwnedSchema32(nonce,basis,operation,owner,
                    new Dictionary<long,decimal>{[row.PositionId]=parsed.Quantity});
            return SqlWriteExecutor.Prepare(command.Intent,command);
        }
        var sends=0;
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(owner,epoch,c =>
        {
            sends++;
            return Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))));
        }));
        if(!admitted)
        {
            var rejection=Assert.Throws<ArgumentOutOfRangeException>(Prepare);
            Assert.Contains(KsQuantityDisplay.Display((decimal)available),rejection.Message);
            Assert.Contains(input,rejection.Message);
            Assert.Equal(0,sends);
            return;
        }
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
