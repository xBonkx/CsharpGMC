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

    [Fact]
    public void CompanyQuantityPinsBothNativeFormulaAndFinancialOwnersInTheSameFifo()
    {
        // Source integration guard: actual WPF/SQL mixed burst, own inverse
        // and concurrent refusals require the real test database separately.
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var graph=AppResourceSource.ReadSource("EstimateView.FinancialGraph.cs");
        var formulas=AppResourceSource.ReadSource("EstimateView.Formulas.cs");
        var cells=AppResourceSource.ReadSource("EstimateView.Cells.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var queue=AppResourceSource.ReadSource("EstimateView.CompanyQuantityQueue.cs");
        Assert.Contains("field is not (\"price\" or \"purchase_price\" or \"qty\")",roots);
        Assert.Contains("!native.Quantity.Equals(quantity)",roots);
        Assert.Contains("!native.Formulas.Equals(map)",roots);
        Assert.Contains("Money.Amount(row.Source.Qty,row.Source.Price)",roots);
        Assert.Contains("basis.FinancialRoots.CanReserve(basis.Original,id,\"qty\")",roots);
        Assert.Contains("c.Target.Field is \"price\" or \"purchase_price\" or \"qty\"",roots);
        Assert.Contains("field==\"qty\" && ids.Count==1 && NeedsIdentityQuantity(ids[0])",graph);
        Assert.Contains("EstimateFormulaFinancialBasis(pinned.Ids,field)",formulas);
        Assert.Contains("SameFinancialRootQuantityLiteral(edit)",formulas);
        Assert.Contains("SqlFormulaKeyEvidence.Read(row.Formulas,\"qty\").Value is null",formulas);
        Assert.Contains("financialEditorCurrent:() => TextCommitCurrent() && FormulaCommitCurrent()",cells);
        Assert.Contains("financialEditorCurrent?.Invoke()!=false,out var rootAccepted",burst);
        Assert.Contains("!Owner() || !FinancialRootAvailable(id,mode,basis!,field) || financialEditorCurrent?.Invoke()==false",queue);
    }
}
