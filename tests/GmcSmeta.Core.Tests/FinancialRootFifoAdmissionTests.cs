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
        Assert.Contains("burst.Preparation = PostCompanyBurstWork(()=>Prepare(precedingPreparation),out var kickoff)",queue);
        Assert.Contains("await previous.Completion",queue);
        // The normal native reservation is unchanged; only the sealed pending
        // label projection may be rebound after the actual first SQL receipt.
        Assert.Contains("var series=commandBasis!.FinancialRoots!;",queue);
        Assert.Contains("var nativeReservation=financialReservation!;",queue);
        Assert.Contains("if(nativeReservation.PendingLabel is not null)",queue);
        Assert.Contains("nativeReservation=bound;",queue);
        Assert.Contains("series.Prepare(original!,nativeReservation,Guid.NewGuid(),session,predecessor,confirmation)",queue);
        var ack=queue.IndexOf("SqlWriteReceipt.IsConfirmed(session,previous.Command.Intent,result)",StringComparison.Ordinal);
        var bind=queue.IndexOf("!series.TryBindPendingLabelWork(original!,identity,nativeReservation,workLabelFirst,workLabelResult,session,out var bound)",StringComparison.Ordinal);
        var prepare=queue.IndexOf("series.Prepare(original!,nativeReservation,Guid.NewGuid(),session,predecessor,confirmation)",StringComparison.Ordinal);
        Assert.True(ack>=0 && bind>ack && prepare>bind);
        Assert.Contains("workLabelFirst=previous.Command;",queue);
        Assert.Contains("workLabelResult=result;",queue);
        Assert.Contains("!CanAppendFinancialRootInputs(burst,prepared,id,field)",queue);
        Assert.Contains("EnqueueScopedBurstInput(burst,id,field",queue);
        Assert.Contains("queue.EnqueueScoped(prepared, reservation)",burst);
        Assert.Contains("!identity.HasChildren(id)",roots);
        Assert.Contains("!_scopedWritePending && _scopedConfirmedReadback is null",roots);
        Assert.Contains("if(!textNext && (ordinal>=reservations.Count || next.Adapter is not SqlFinancialGraphCommand command ||",roots);
        Assert.Contains("!series.OwnsCommand(command,basis.Original,id,field,reservations[ordinal])",roots);
        Assert.Contains("!series.OwnsCommand(previous,basis.Original,a.Id,a.Field,reservations[ordinal++])",roots);
        Assert.Contains("!series.OwnsReceipt(previous,receipt!,_scopedSession))return false",roots);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession,a.Command.Intent",roots);
        Assert.Contains("a.Id!=id && !IndependentFinancialRootScopes(basis,a.Command,next))return false",roots);
        Assert.Contains("SqlEstimateIdentityCommand.IndependentTextScopes(basis.Original.Identity,a.DomainScope,b.DomainScope)",roots);
        Assert.Contains("!a.DomainScope.ConflictsWith(b.DomainScope)",roots);
    }

    [Fact]
    public void CompanyBurstKeepsReservationAndCloseFencesWhileDeferringColdKickoffBehindInput()
    {
        // Source ordering only. The mounted two-root SQL/WPF proof separately
        // checks physical Enter, pending prefix before ACK, and native history.
        var queue=AppResourceSource.ReadSource("EstimateView.CompanyQuantityQueue.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        void Ordered(string text,params string[] steps)
        {
            foreach(var step in steps)
            {
                var i=text.IndexOf(step,StringComparison.Ordinal);
                Assert.True(i>=0,"Missing company reservation fence: "+step);
                text=text[(i+step.Length)..];
            }
        }
        Ordered(queue,
            "BeginScopedPricePreview(kp,field,input",
            "var recovery = deferredSale?.Recovery ?? deferredNote?.Tail.Recovery ?? _cellRecovery.Begin([id],field,input,name);",
            "_scopedCellBurst = burst;",
            "burst.CompanyRows!.Add(id);",
            "var precedingPreparation=burst.Preparation;",
            "burst.Preparation = PostCompanyBurstWork(()=>Prepare(precedingPreparation),out var kickoff);",
            "burst.FinancialRootKickoff=new(ticket,burst.Preparation,kickoff);" ,
            "StartCellBurst(burst,queue);",
            "async Task Prepare(Task prior)",
            "await prior;",
            "await previous.Completion",
            "SqlWriteReceipt.IsConfirmed(session,previous.Command.Intent,result)",
            "var prepared = await Task.Run(",
            "ScopedQueueIntentCurrent(prepared,burst.Connection,nonce,cursor.ProtocolEpoch)",
            "EnqueueScopedBurstInput(burst,id,field");
        Assert.Contains("kickoff=Dispatcher.InvokeAsync(work,DispatcherPriority.Background);",burst);
        Assert.Contains("return kickoff.Task.Unwrap();",burst);
        Assert.Contains("PostCompanyBurstWork(work,out _);",burst);
        Assert.DoesNotContain("await Task.Yield();",queue);
        Assert.Contains("if(!afterInput)await Task.Yield();",burst);
        var start=burst[burst.IndexOf("private void StartCellBurst(",StringComparison.Ordinal)..];
        Ordered(start,
            "AttachSaveCloseGuard();",
            "burst.Running = true;",
            "_scopedWritePending = true;",
            "Interlocked.Increment(ref _pendingWrites);",
            "InvalidateSparseReadback();",
            "if (burst.CompanyRows is not null)",
            "PostCompanyBurstWork(()=>CollectScopedCellReceiptsAsync(burst,queue,afterInput:true))",
            "await burst.Preparation;",
            "await queue.WhenIdleAsync();",
            "burst.Running = false;",
            "Interlocked.Decrement(ref _pendingWrites);");
    }

    [Fact]
    public void OnlyAnExactOwnedUnpublishedReadbackCanMakeRoomForAnotherRoot()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var burst=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("!FinancialRootReservationSlot(burst,id,field) || _inputReadback is not {} lease || lease.Mode!=mode",roots);
        Assert.Contains("!ReferenceEquals(lease.Burst,burst) || lease.Count!=FinancialRootSlotCount(burst) || !InputVisitCurrent(lease)",roots);
        Assert.Contains("return role && (ReferenceEquals(checkedLease,lease) || CanContinueInputReadback(lease.Request,lease.Read,burst))",roots);
        Assert.Contains("!CanContinueInputReadback(lease.Request,lease.Read,lease.Burst))return false",burst);
        Assert.Contains("(burst.FinancialReservations?.Count??0)+(burst.FinancialTextReservations?.Count??0)",roots);
        Assert.Contains("FinancialRootReservationSlot(burst,id,field)",roots);
        Assert.Contains("series.OwnsReceipt(graph,own!,_scopedSession)",roots);
        Assert.Contains("FinancialRootOriginal:financialBasis.Original",burst);
        Assert.Contains("burst.FinancialRootBasis is not null ? ExactFinancialRootPrefix(burst)",burst);
        Assert.Contains("!CanBeginFinancialRootReadback(lease.Burst,financialId,mode,financialField,checkedLease:lease)",burst);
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
        Assert.Contains("FinancialRootScalarNativeReady(id,basis,field) &&",roots);
        Assert.Contains("basis.FinancialRoots?.CanReserve(basis.Original,id,field)==true",roots);
        Assert.Contains("!identity.HasChildren(id) && !SqlEstimateIdentityOriginal.Summary(native)",roots);
        Assert.Contains("c.Target.Field is \"price\" or \"purchase_price\" or \"qty\"",roots);
        Assert.Contains("field==\"qty\" && ids.Count==1 && NeedsIdentityQuantity(ids[0])",graph);
        Assert.Contains("EstimateFormulaFinancialBasis(pinned.Ids,field)",formulas);
        Assert.Contains("SameFinancialRootQuantityLiteral(edit)",formulas);
        Assert.Contains("SqlFormulaKeyEvidence.Read(row.Formulas,\"qty\").Value is null",formulas);
        Assert.Contains("financialEditorCurrent:() => TextCommitCurrent() && FormulaCommitCurrent()",cells);
        Assert.Contains("financialEditorCurrent?.Invoke()!=false,out var rootAccepted",burst);
        Assert.Contains("!FinancialRootAvailable(id,mode,basis!,field) || !FinancialRootReservationCurrent(basis!,id,field,input,financialReservation!)) || financialEditorCurrent?.Invoke()==false",queue);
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
        Assert.Contains("int reservedBefore=FinancialRootSlotCount(burst)",queue);
        Assert.Contains("!ReferenceEquals(heldBurst,_scopedCellBurst) || FinancialRootSlotCount(burst)!=reservedBefore",queue);
        Assert.Contains("(burst.FinancialReservations?.Count??0)+(burst.FinancialTextReservations?.Count??0)",roots);
        Assert.Contains("OwnsReservation(source.Original,reservation,prior)",roots);
        Assert.Contains("TryProject(source.Original,id,field,input,prior,out reservation)",roots);
        Assert.Contains("FollowsConfirmedPrefix(command,prior,_scopedSession)",roots);
        Assert.Contains("a.Id!=id && !IndependentFinancialRootScopes(basis,a.Command,next))return false",roots);
        Assert.Contains("SqlEstimateIdentityCommand.IndependentTextScopes(basis.Original.Identity,a.DomainScope,b.DomainScope)",roots);
        Assert.Contains("!a.DomainScope.ConflictsWith(b.DomainScope)",roots);
        Assert.Contains("else if(!OwnFinancialRootText(burst,a,own!))return false",roots);
        Assert.Contains("terminal[own!.Changes[0].Target]=(a.Command.Adapter,own)",roots);
        Assert.Contains("ordinal!=reservations.Count",roots);
        Assert.Contains("terminal.Count==_scopedCellReadbacks.Count",roots);
        Assert.Contains("if(!reservations.Skip(burst.Accepted.Take(burst.Next).Count(a=>a.Command.Adapter is SqlFinancialGraphCommand)).Any(a=>a.Position==item.Id && a.Field==item.Field))",burst);
        Assert.Contains("TryFinancialRootProjection(financial,id,field,out var value,out var map,out var latest)",formulas);
        Assert.Contains("ReferenceEquals(pinned,latest)",formulas);
        Assert.Contains("reservedBinding.UpdateTarget()",cells);
        Assert.Contains("LastFinancialReservation?.ContainsKey(cancelled.Id)!=true",cells);
    }
}
