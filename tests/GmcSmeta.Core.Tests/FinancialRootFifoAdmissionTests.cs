namespace GmcSmeta.Core.Tests;

public sealed class FinancialRootFifoAdmissionTests
{
    [Fact]
    public void FinancialRootSharesPhysicalReservationsAndTheExistingOrderedSqlQueue()
    {
        // Integration fencing only. Physical Enter and SQL execution are
        // exercised on actual KP and Materials separately.
        var queue=AppResourceSource.ReadSource("EstimateView.CompanyQuantityQueue.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        Assert.Contains("ReferenceEquals(burst.FinancialRootBasis,financialRoot)",queue);
        Assert.Contains("!rows.Contains(id)",queue);
        Assert.Contains("burst.CompanyRows!.Add(id)",queue);
        Assert.Contains("burst.Preparation = Prepare(burst.Preparation)",queue);
        Assert.Contains("await previous.Completion",queue);
        Assert.Contains("basis!.FinancialRoots!.Prepare(original!,id,field,input",queue);
        Assert.Contains("!CanAppendFinancialRootInputs(burst,prepared,id,field)",queue);
        Assert.Contains("EnqueueScopedBurstInput(burst,id,field",queue);
        Assert.Contains("queue.EnqueueScoped(prepared, reservation)",burst);
        Assert.Contains("!identity.HasChildren(id)",roots);
        Assert.Contains("!_scopedWritePending && _scopedConfirmedReadback is null",roots);
        Assert.Contains("series.OwnsCommand(command,basis.Original,id,field)",roots);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,a.Command.Intent",roots);
        Assert.Contains("!a.Command.DomainScope.ConflictsWith(next.DomainScope)",roots);
    }

    [Fact]
    public void OnlyAnExactOwnedUnpublishedReadbackCanMakeRoomForAnotherRoot()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("lease.Count==ids.Count && InputVisitCurrent(lease)",roots);
        Assert.Contains("!ids.Contains(id)",roots);
        Assert.Contains("series.OwnsReceipt(graph,a.ConfirmedReceipt!,_scopedSession)",roots);
        Assert.Contains("FinancialRootOriginal:financialBasis.Original",burst);
        Assert.Contains("burst.FinancialRootBasis is not null ? ExactFinancialRootPrefix(burst)",burst);
        Assert.Contains("!CanBeginFinancialRootReadback(lease.Burst,financialId,mode)",burst);
        Assert.Contains("if (_scopedCellBurst?.FinancialRootBasis is not null) return false",burst);
    }
}
