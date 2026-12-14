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
}
