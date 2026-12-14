using GmcSmeta.Core.Db;
using static GmcSmeta.Core.Db.SqlServerProcurement;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementOwnedSheetInvoiceScopeTests
{
    private static OwnedSheetPlan Plan()
    {
        var row=new SheetRow(11,"System","Part","ea",1m,"","","","IN-11",null,null,"","");
        var target=new SheetCandidate(11,"System","Part","ea",1m,false,null,"","","","",
            null,null,"","");
        return new(1,null!,[row],[new SheetDecision(2,11,"READY","")],[target],[],new string('A',64));
    }

    [Fact]
    public void WholeSheetMustOnlyFillEmptyInvoicesForExplicitExistingPositions()
    {
        var plan=Plan();
        Assert.Equal("IN-11",RequireOwnedInvoiceInputs(plan)[11]);
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Rows=[plan.Rows[0] with { CostPrice=1m }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Rows=[plan.Rows[0] with { PositionId=null }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Targets=[plan.Targets[0] with { InvoiceRef="peer" }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Decisions=[plan.Decisions[0] with { State="UNCHANGED" }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Targets=[plan.Targets[0] with { Linked=true }] }));
    }
    [Fact]
    public void ExplicitCandidateSelectionIsBoundedAndKeepsLinkedAndMissingGuards()
    {
        var plan=Plan();
        var rows=plan.Rows;
        var targets=plan.Targets;
        Assert.Equal(new[]{11L},RequireInvoiceCandidateIds(rows,new HashSet<long>{11}));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireInvoiceCandidateIds(
            [rows[0] with { PositionId=null }],new HashSet<long>{11}));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireInvoiceCandidateIds(rows,new HashSet<long>{12}));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireInvoiceCandidateIds(
            [rows[0],rows[0]],new HashSet<long>{11,12}));
        var large=Enumerable.Range(1,33).Select(id=>rows[0] with { PositionId=id }).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>RequireInvoiceCandidateIds(large,
            large.Select(r=>r.PositionId!.Value).ToHashSet()));
        var unrelated=targets[0] with { Id=12 };
        Assert.Equal(PlanSheet(rows,targets,false).Single(),
            PlanSheet(rows,[targets[0],unrelated],false).Single());
        Assert.Equal("BLOCKED",PlanSheet(rows,[],false).Single().State);
        Assert.Equal("BLOCKED",PlanSheet(rows,[targets[0] with { Linked=true }],false).Single().State);
        Assert.Equal("BLOCKED",PlanSheet(rows,targets,true).Single().State);
    }

    [Fact]
    public void WorkbookRowsAreOnlyForMessagesNotAtomicTargetOffsets()
    {
        var plan=Plan();
        var annotated=plan with { Rows=[plan.Rows[0] with { SourceRow=12 }] };
        Assert.Equal(12,annotated.Decisions[0].WorkbookRow(annotated.Rows));
        Assert.Equal(2,plan.Decisions[0].WorkbookRow(plan.Rows));
        Assert.Equal("IN-11",RequireOwnedInvoiceInputs(annotated)[11]);
    }

}
