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
        Assert.Contains("commandBasis!.FinancialRoots!.Prepare(original!,financialReservation!",queue);
        Assert.Contains("!CanAppendFinancialRootInputs(burst,prepared,id,field)",queue);
        Assert.Contains("EnqueueScopedBurstInput(burst,id,field",queue);
        Assert.Contains("queue.EnqueueScoped(prepared, reservation)",burst);
        Assert.Contains("!identity.HasChildren(id)",roots);
        Assert.Contains("!_scopedWritePending && _scopedConfirmedReadback is null",roots);
        Assert.Contains("series.OwnsCommand(command,basis.Original,id,field,reservations[burst.Accepted.Count])",roots);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,a.Command.Intent",roots);
        Assert.Contains("a.Id!=id && a.Command.DomainScope.ConflictsWith(next.DomainScope)",roots);
    }

    [Fact]
    public void OnlyAnExactOwnedUnpublishedReadbackCanMakeRoomForAnotherRoot()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("lease.Count==burst.FinancialReservations!.Count && InputVisitCurrent(lease)",roots);
        Assert.Contains("FinancialRootReservationSlot(burst,id)",roots);
        Assert.Contains("series.OwnsReceipt(graph,own!,_scopedSession)",roots);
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
        Assert.Contains("FinancialRootReservationCurrent(basis!,id,field,input,financialReservation!) || financialEditorCurrent?.Invoke()==false",queue);
    }

    [Fact]
    public void SameRootReservationChainsNativeProjectedInputsAndOnlyPositiveOwnReceipts()
    {
        // Integration fencing only. The real same-root WPF/SQL scenario is
        // separately exercised with qty -> price -> purchase -> repeated qty.
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var queue=AppResourceSource.ReadSource("EstimateView.CompanyQuantityQueue.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var formulas=AppResourceSource.ReadSource("EstimateView.Formulas.cs");
        var cells=AppResourceSource.ReadSource("EstimateView.Cells.cs");
        Assert.Contains("burst.FinancialReservations!.Add(financialReservation!)",queue);
        Assert.Contains("burst.LastFinancialReservation![id]=financialReservation!",queue);
        Assert.Contains("burst.Pending.Add((id,field))",queue);
        Assert.Contains("burst.FinancialReservations!.Count!=reservedBefore",queue);
        Assert.Contains("OwnsReservation(source.Original,reservation,prior)",roots);
        Assert.Contains("TryProject(source.Original,id,field,input,prior,out reservation)",roots);
        Assert.Contains("FollowsConfirmedPrefix(command,prior,_scopedSession)",roots);
        Assert.Contains("a.Id!=id && a.Command.DomainScope.ConflictsWith(next.DomainScope)",roots);
        Assert.Contains("terminal[own!.Changes[0].Target]=(graph,own)",roots);
        Assert.Contains("terminal.Count==_scopedCellReadbacks.Count",roots);
        Assert.Contains("!reservations.Skip(burst.Next).Any(a=>a.Position==item.Id && a.Field==item.Field)",burst);
        Assert.Contains("TryFinancialRootProjection(financial,id,field,out var value,out var map,out var latest)",formulas);
        Assert.Contains("ReferenceEquals(pinned,latest)",formulas);
        Assert.Contains("reservedBinding.UpdateTarget()",cells);
        Assert.Contains("LastFinancialReservation?.ContainsKey(cancelled.Id)!=true",cells);
    }
}
