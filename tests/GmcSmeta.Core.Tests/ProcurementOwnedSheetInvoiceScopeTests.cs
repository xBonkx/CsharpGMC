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
    public void ReplacementOnlyFillUsesTheOldMatcherAndLeavesManualReplacementUntouched()
    {
        var plan=Plan();
        var rows=new[]{
            plan.Rows[0] with { PositionId=null, InvoiceRef="", Replacement="  Поставка по аналогу  " },
            plan.Rows[0] with { PositionId=12, Name="Peer", InvoiceRef="", Replacement="РУЧНОЙ АНАЛОГ" }
        };
        var targets=new[]{plan.Targets[0] with { Replacement=" \t" },
            plan.Targets[0] with { Id=12, Name="Peer", Replacement="  Ручной аналог  " }};
        var reviewed=plan with { Rows=rows, Targets=targets, Decisions=PlanSheet(rows,targets,false) };
        Assert.Equal(new[]{"READY","UNCHANGED"},reviewed.Decisions.Select(d=>d.State));
        Assert.Equal(SqlProcurementField.Replacement,ClassifyOwnedSheetFill(reviewed));
        var input=Assert.Single(RequireOwnedSheetFillInputs(reviewed,SqlProcurementField.Replacement));
        Assert.Equal(11L,input.Key);
        Assert.Equal("Поставка по аналогу",input.Value);
        Assert.Equal("  Ручной аналог  ",reviewed.Targets[1].Replacement);
    }

    [Theory]
    [InlineData(32,true)]
    [InlineData(33,false)]
    public void ReplacementOnlyFillUsesTheExistingCohortBoundWithoutSplitting(int count,bool admitted)
    {
        var plan=Plan();
        var rows=Enumerable.Range(1,count).Select(id=>plan.Rows[0] with
            { PositionId=id, Name="Part "+id, InvoiceRef="", Replacement="Аналог" }).ToArray();
        var targets=Enumerable.Range(1,count).Select(id=>plan.Targets[0] with { Id=id, Name="Part "+id }).ToArray();
        var reviewed=plan with { Rows=rows, Targets=targets, Decisions=PlanSheet(rows,targets,false) };
        if(admitted) Assert.Equal(count,RequireOwnedSheetFillInputs(reviewed,SqlProcurementField.Replacement).Count);
        else Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedSheetFillInputs(reviewed,SqlProcurementField.Replacement));
    }

    [Fact]
    public void SheetRecognizesARealMissingNoteRatherThanAnInvoice()
    {
        var plan=Plan();
        var rows=new[]{plan.Rows[0] with { InvoiceRef="", Note="  Паспорт получен  " },
            plan.Rows[0] with { PositionId=12, Name="Peer", InvoiceRef="", Note="ГОТОВО" }};
        var targets=new[]{plan.Targets[0] with { Note=" \t" },
            plan.Targets[0] with { Id=12, Name="Peer", Note="  Готово  " }};
        var reviewed=plan with { Rows=rows, Targets=targets, Decisions=PlanSheet(rows,targets,false) };
        Assert.Equal(new[]{"READY","UNCHANGED"},reviewed.Decisions.Select(d=>d.State));
        Assert.Equal(SqlProcurementField.Note,ClassifyOwnedSheetFill(reviewed));
        var write=Assert.Single(RequireOwnedSheetFillInputs(reviewed,SqlProcurementField.Note));
        Assert.Equal(11,write.Key);
        Assert.Equal("Паспорт получен",write.Value);
        Assert.Equal("  Готово  ",reviewed.Targets[1].Note);
    }

    [Theory]
    [InlineData(SqlProcurementField.Note)]
    [InlineData(SqlProcurementField.Replacement)]
    public void TextFillReceiptAndOwnInverseKeepExactBlankWhitespaceAndExcludeManualPeer(SqlProcurementField field)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        const string blank="  \t\u00a0";
        const string desired="Явное примечание\r\n(без потери текста)";
        var session=Guid.NewGuid();
        var plan=Plan();
        SheetRow Incoming(SheetRow row,string value)=>field==SqlProcurementField.Note
            ? row with { Note=value } : row with { Replacement=value };
        SheetCandidate Existing(SheetCandidate row,string value)=>field==SqlProcurementField.Note
            ? row with { Note=value } : row with { Replacement=value };
        var rows=new[]{Incoming(plan.Rows[0] with { InvoiceRef="" },"  "+desired+"  "),
            Incoming(plan.Rows[0] with { PositionId=12, Name="Peer", InvoiceRef="" },"Всегда сохранить")};
        var targets=new[]{Existing(plan.Targets[0],blank),
            Existing(plan.Targets[0] with { Id=12, Name="Peer" },"  Всегда сохранить  ")};
        var reviewed=plan with { Rows=rows, Targets=targets, Decisions=PlanSheet(rows,targets,false) };
        var identity=(SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property,object value)=>typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(identity,value);
        Set(nameof(identity.Schema32Fixture),true);
        Set(nameof(identity.ProtocolEpoch),Guid.NewGuid());
        Set(nameof(identity.ContractId),1L);
        Set(nameof(identity.ObjectId),2L);
        Set(nameof(identity.SystemId),3L);
        Set(nameof(identity.PositionId),11L);
        foreach(var property in new[]{nameof(identity.Name),nameof(identity.Unit),nameof(identity.Form),nameof(identity.CatalogId)})
            Set(property,SqlWriteValue.From(null));
        var original=new SqlProcurementFieldOriginal(identity,91,field,SqlWriteValue.From(blank),null);
        var inputs=RequireOwnedSheetFillInputs(reviewed,field);
        var writer=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,[original],Guid.NewGuid(),session,inputs,default,Guid.NewGuid());
        var sheet=new OwnedSheetInvoiceWrite(nonce,reviewed,writer,inputs);
        Assert.Equal(11L,Assert.Single(sheet.PositionIds));
        var change=Assert.Single(sheet.Intent.Changes);
        Assert.Equal(field==SqlProcurementField.Note ? "note" : "replacement",change.Target.Field);
        Assert.Equal(blank,change.Expected.Value);
        Assert.Equal(desired,change.Desired.Value);
        var receipt=new SqlWriteReceipt(sheet.Intent,[new(change.Target,change.Expected,change.Desired)]);
        var acknowledged=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        Assert.Equal(desired,Assert.Single(sheet.AdvanceConfirmed(session,acknowledged)).Value.Value);
        var inverse=sheet.CreateInverse(session,acknowledged,Guid.NewGuid());
        Assert.Equal(11L,Assert.Single(inverse.PositionIds));
        var revert=Assert.Single(inverse.Intent.Changes);
        Assert.Equal(change.Target,revert.Target);
        Assert.Equal(desired,revert.Expected.Value);
        Assert.Equal(blank,revert.Desired.Value);
        var undoReceipt=new SqlWriteReceipt(inverse.Intent,[new(revert.Target,revert.Expected,revert.Desired)]);
        var redo=inverse.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,undoReceipt),Guid.NewGuid());
        var redoChange=Assert.Single(redo.Intent.Changes);
        Assert.Equal(change.Target,redoChange.Target);
        Assert.Equal(blank,redoChange.Expected.Value);
        Assert.Equal(desired,redoChange.Desired.Value);
    }

    [Theory]
    [InlineData("invoice")]
    [InlineData("note-on-peer")]
    [InlineData("manual-replacement")]
    [InlineData("padding-collateral")]
    [InlineData("shop-collateral")]
    [InlineData("linked-peer")]
    [InlineData("duplicate")]
    [InlineData("overlong")]
    public void ReplacementOnlyFillDoesNotIgnoreMixedRowsOrNativeCollateral(string fault)
    {
        var plan=Plan();
        var row=plan.Rows[0] with { InvoiceRef="", Replacement="Аналог" };
        var peer=row with { PositionId=12, Name="Peer", Replacement="" };
        var target=plan.Targets[0];
        var peerTarget=target with { Id=12, Name="Peer" };
        switch(fault)
        {
            case "invoice": row=row with { InvoiceRef="Счёт" }; break;
            case "note-on-peer": peer=peer with { Note="Новое примечание" }; break;
            case "manual-replacement": target=target with { Replacement="Другой товар" }; break;
            case "padding-collateral": target=target with { Note="  \t" }; break;
            case "shop-collateral": target=target with { Stage="shop_work", NativeSource="buy" }; break;
            case "linked-peer": peerTarget=peerTarget with { Linked=true }; break;
            case "duplicate": peer=row; break;
            case "overlong": row=row with { Replacement=new string('x',1001) }; break;
        }
        var rows=new[]{row,peer};
        var targets=new[]{target,peerTarget};
        var reviewed=plan with { Rows=rows, Targets=targets, Decisions=PlanSheet(rows,targets,false) };
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedSheetFillInputs(reviewed,SqlProcurementField.Replacement));
    }

    [Theory]
    [InlineData("invoice")]
    [InlineData("date-on-peer")]
    [InlineData("replacement")]
    [InlineData("shop")]
    [InlineData("spaces")]
    [InlineData("manual-note")]
    [InlineData("link")]
    [InlineData("wrong-explicit-id")]
    [InlineData("duplicate")]
    [InlineData("too-long")]
    public void NoteOnlyImportRejectsWholeSheetForMixedOrUnprovenLegacyChanges(string fault)
    {
        var plan=Plan();
        var row=plan.Rows[0] with { InvoiceRef="", Note="Нужен паспорт" };
        var other=row with { PositionId=12, Name="Peer", Note="" };
        var target=plan.Targets[0];
        var peer=target with { Id=12, Name="Peer" };
        switch(fault)
        {
            case "invoice": row=row with { InvoiceRef="also invoice" }; break;
            case "date-on-peer": other=other with { DueDate=new DateTime(2026,12,22) }; break;
            case "replacement": other=other with { Replacement="also replacement" }; break;
            case "shop": target=target with { Stage="shop_work", NativeSource="buy" }; break;
            case "spaces": target=target with { InvoiceRef="  " }; break;
            case "manual-note": target=target with { Note="ручное примечание" }; break;
            case "link": peer=peer with { Linked=true }; break;
            case "wrong-explicit-id": row=row with { PositionId=13 }; break;
            case "duplicate": other=row; break;
            case "too-long": row=row with { Note=new string('x',4001) }; break;
        }
        var rows=new[]{row,other};
        var targets=new[]{target,peer};
        var reviewed=plan with { Rows=rows, Targets=targets, Decisions=PlanSheet(rows,targets,false) };
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedSheetFillInputs(reviewed,SqlProcurementField.Note));
    }

    [Fact]
    public void DueDateCohortFillsOnlyBlankDatesAndKeepsUnchangedRowsOutOfHistory()
    {
        var date = new DateTime(2026, 12, 21, 14, 30, 0);
        var plan = Plan();
        var rows = new[] { plan.Rows[0] with { InvoiceRef="", DueDate=date },
            plan.Rows[0] with { PositionId=12, Name="Peer", InvoiceRef="same", DueDate=date } };
        var targets = new[] { plan.Targets[0], plan.Targets[0] with { Id=12, Name="Peer", DueDate=date.Date, InvoiceRef="same" } };
        var reviewed = plan with { Rows=rows, Targets=targets, Decisions=PlanSheet(rows,targets,false) };
        var inputs=RequireOwnedSheetDueDateInputs(reviewed);
        Assert.Equal("21.12.2026",Assert.Single(inputs).Value);
        Assert.Equal(11,Assert.Single(inputs).Key);
        Assert.Equal(SqlProcurementField.DueDate,ClassifyOwnedSheetFill(reviewed));
        var mixed=rows.ToArray();
        mixed[0]=mixed[0] with { InvoiceRef="new invoice" };
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedSheetDueDateInputs(
            reviewed with { Rows=mixed, Decisions=PlanSheet(mixed,targets,false) }));
    }

    [Theory]
    [InlineData("stage")]
    [InlineData("cost")]
    [InlineData("shop")]
    [InlineData("spaces")]
    [InlineData("changed-date")]
    public void DueDateCohortRefusesHiddenLegacyCollateralAndConflicts(string fault)
    {
        var plan=Plan();
        var proposed=plan.Rows[0] with { InvoiceRef="", DueDate=new DateTime(2026,12,21) };
        var target=plan.Targets[0];
        switch (fault)
        {
            case "stage": proposed=proposed with { Stage="ordered" }; break;
            case "cost": proposed=proposed with { CostPrice=12m }; break;
            case "shop": target=target with { Stage="shop_work", NativeSource="buy" }; break;
            case "spaces": target=target with { InvoiceRef="   " }; break;
            case "changed-date": target=target with { DueDate=new DateTime(2026,12,22) }; break;
        }
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedSheetDueDateInputs(
            plan with { Rows=[proposed], Targets=[target], Decisions=PlanSheet([proposed],[target],false) }));
    }

    [Fact]
    public void WholeSheetMustOnlyFillEmptyInvoicesForReviewedExistingPositions()
    {
        var plan=Plan();
        Assert.Equal("IN-11",RequireOwnedInvoiceInputs(plan)[11]);
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Rows=[plan.Rows[0] with { CostPrice=1m }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Rows=[plan.Rows[0] with { PositionId=12 }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Targets=[plan.Targets[0] with { InvoiceRef="peer" }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Decisions=[plan.Decisions[0] with { State="UNCHANGED" }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Targets=[plan.Targets[0] with { Linked=true }] }));
    }
    [Fact]
    public void CompositeAndExplicitInvoiceRowsKeepTheResolvedPhysicalIds()
    {
        var plan=Plan();
        var rows=new[]{plan.Rows[0] with { PositionId=null },
            plan.Rows[0] with { PositionId=12,Name="Other",InvoiceRef="IN-12" }};
        var targets=new[]{plan.Targets[0],plan.Targets[0] with { Id=12,Name="Other" }};
        var decisions=PlanSheet(rows,targets,false);
        Assert.All(decisions,d=>Assert.Equal("READY",d.State));
        var mixed=plan with { Rows=rows,Targets=targets,Decisions=decisions };
        var inputs=RequireOwnedInvoiceInputs(mixed);
        Assert.Equal("IN-11",inputs[11]);
        Assert.Equal("IN-12",inputs[12]);
        Assert.Equal(2,inputs.Count);
        Assert.Null(ExplicitSheetPreviewIds(rows));

        var ambiguous=PlanSheet(rows,[..targets,targets[0] with { Id=13 }],false);
        Assert.Equal("BLOCKED",ambiguous[0].State);
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(mixed with { Decisions=ambiguous }));
        var retargeted=PlanSheet(rows,[targets[0] with { Id=13 },targets[1]],false);
        Assert.Equal(13L,retargeted[0].PositionId);
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(mixed with { Decisions=retargeted }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            mixed with { Rows=[rows[0] with { Quantity=2 },rows[1]] }));
    }

    [Theory]
    [InlineData("  In-12  ","IN-12")]
    [InlineData("Peer invoice","")]
    [InlineData("","")]
    [InlineData("  ","")]
    public void UnchangedRowsStayInThePlanButDoNotEnterTheWriteOrUndo(string existing,string proposed)
    {
        var plan=Plan();
        var rows=new[]{plan.Rows[0],plan.Rows[0] with { PositionId=12,Name="Other",InvoiceRef=proposed }};
        var targets=new[]{plan.Targets[0],plan.Targets[0] with { Id=12,Name="Other",InvoiceRef=existing }};
        var decisions=PlanSheet(rows,targets,false);
        Assert.Equal("READY",decisions[0].State);
        Assert.Equal("UNCHANGED",decisions[1].State);
        var reviewed=plan with { Rows=rows,Targets=targets,Decisions=decisions };
        var inputs=RequireOwnedInvoiceInputs(reviewed);
        Assert.Equal("IN-11",Assert.Single(inputs).Value);
        Assert.False(inputs.ContainsKey(12));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            reviewed with { Rows=[rows[0],rows[1] with { Note="Other field" }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            reviewed with { Decisions=[decisions[0],decisions[1] with { State="READY" }] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            reviewed with { Rows=[rows[1]],Targets=[targets[1]],Decisions=[decisions[1] with { RowNumber=2 }] }));
        var conflicts=targets.ToArray();
        conflicts[1]=conflicts[1] with { InvoiceRef="Different invoice" };
        if(proposed.Length!=0)
            Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
                reviewed with { Targets=conflicts }));
    }

    [Fact]
    public void UnchangedRowCanContainMatchingAncillaryFieldsButNeverWriteThem()
    {
        var plan=Plan();
        var due=new DateTime(2026,12,16);
        var retained=plan.Targets[0] with { Id=12,Name="Other",SupplierId=7,
            Supplier="  Поставщик  ",Stage="shop_work",OrderRef="ORDER-12",InvoiceRef="IN-12",
            CostPrice=12.34m,DueDate=due,Replacement="Valve",Note=" Existing note " };
        var row=plan.Rows[0] with { PositionId=12,Name="Other",Supplier="поставщик",
            Stage="shop_work",OrderRef="order-12",InvoiceRef="in-12",
            CostPrice=12.34m,DueDate=due,Replacement="valve",Note="existing NOTE" };
        var rows=new[]{plan.Rows[0],row};
        var targets=new[]{plan.Targets[0],retained};
        var decisions=PlanSheet(rows,targets,false);
        Assert.Equal("READY",decisions[0].State);
        Assert.Equal("UNCHANGED",decisions[1].State);
        var mixed=plan with { Rows=rows,Targets=targets,Decisions=decisions };
        Assert.Equal("IN-11",Assert.Single(RequireOwnedInvoiceInputs(mixed)).Value);
        // Even a forged UNCHANGED decision must not admit a conflict or a new value.
        foreach(var invalid in new[]{row with { Note="different" },row with { CostPrice=15m },
            row with { Supplier="other" },row with { Stage="invalid-stage" },row with { DueDate=due.AddDays(1) }})
            Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(mixed with { Rows=[rows[0],invalid] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            mixed with { Targets=[targets[0],retained with { Replacement="" }] }));
        // Other fields may match even on a READY row; only its invoice enters DML.
        Assert.Equal("IN-11",Assert.Single(RequireOwnedInvoiceInputs(mixed with
        {
            Rows=[rows[0] with { Note="same" },row],
            Targets=[targets[0] with { Note="same" },retained]
        })).Value);
    }

    [Theory]
    [InlineData("ordered","Поставщик","buy",true)]
    [InlineData("shop_work","Поставщик","shop",true)]
    [InlineData("shop_work","Поставщик","buy",false)]
    [InlineData("ordered","Цех №1","shop",true)]
    [InlineData("ordered","Цех №1","buy",false)]
    [InlineData("ordered","Цех №1","SHOP",false)]
    [InlineData("ordered","Цех №1",null,false)]
    public void ReadyFullRowFillsOnlyInvoiceWhenOtherFieldsAndDerivedSourceAlreadyMatch(
        string stage,string supplier,string? source,bool allowed)
    {
        var plan=Plan();
        var due=new DateTime(2026,12,16);
        var target=plan.Targets[0] with { SupplierId=7,Supplier=supplier,Stage=stage,
            OrderRef="ORDER-11",CostPrice=12.34m,DueDate=due,Replacement="Valve",
            Note=" Existing note ",NativeSource=source };
        var row=plan.Rows[0] with { PositionId=null,Supplier=supplier.ToLowerInvariant(),
            Stage=stage,OrderRef="order-11",CostPrice=12.34m,DueDate=due,
            Replacement="valve",Note="existing NOTE" };
        var decisions=PlanSheet([row],[target],false);
        Assert.Equal("READY",Assert.Single(decisions).State);
        var reviewed=plan with { Rows=[row],Targets=[target],Decisions=decisions };
        if(!allowed)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(reviewed));
            return;
        }
        Assert.Equal("IN-11",Assert.Single(RequireOwnedInvoiceInputs(reviewed)).Value);
        // A READY decision alone cannot prove that the invoice is its only edit.
        foreach(var changed in new[]{row with { Note="new" },row with { CostPrice=15m },
            row with { DueDate=due.AddDays(1) },row with { Supplier="other" },
            row with { Stage="paid" },row with { OrderRef="new" }})
            Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(reviewed with { Rows=[changed] }));
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            reviewed with { Targets=[target with { Note="" }] }));
    }

    [Fact]
    public void ReadyInvoiceCannotHideAStageFillThatLegacyPlannerDoesNotCount()
    {
        var plan=Plan();
        var row=plan.Rows[0] with { Stage="ordered" };
        var target=plan.Targets[0] with { Stage="  ",NativeSource="buy" };
        var decisions=PlanSheet([row],[target],false);
        Assert.Equal("READY",Assert.Single(decisions).State);
        Assert.Equal("UNCHANGED",Assert.Single(PlanSheet([row with { InvoiceRef="" }],[target],false)).State);
        // ApplySheet would fill the whitespace-only stage while updating invoice.
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(
            plan with { Rows=[row],Targets=[target],Decisions=decisions }));
    }

    [Fact]
    public void ReviewedSheetDmlCoreDoesNotOwnRevisionOrTransaction()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db",
            "SqlServerProcurement.SheetImport.cs"));
        var apply=source.IndexOf("public static SqlServerDatabase.SaveResult ApplySheet(",StringComparison.Ordinal);
        var core=source.IndexOf("private static int ApplyReviewedSheetCore(",StringComparison.Ordinal);
        Assert.True(apply>=0 && core>apply);
        var legacy=source[apply..core];
        var dml=source[core..];
        var tx=legacy.IndexOf("BeginTransaction(IsolationLevel.Serializable)",StringComparison.Ordinal);
        var revision=legacy.IndexOf("LockRevision(conn, tx)",StringComparison.Ordinal);
        var snapshot=legacy.IndexOf("SheetSnapshot(conn, tx, contractId)",StringComparison.Ordinal);
        var plan=legacy.IndexOf("PlanSheet(rows, snapshot.Candidates, snapshot.Locked)",StringComparison.Ordinal);
        var blocked=legacy.IndexOf("if (blocked.Length > 0)",StringComparison.Ordinal);
        var write=legacy.IndexOf("ApplyReviewedSheetCore(conn, tx, contractId, rows, snapshot.Candidates, decisions)",StringComparison.Ordinal);
        var bump=legacy.IndexOf("BumpPositionRevision(conn, tx)",StringComparison.Ordinal);
        var commit=legacy.IndexOf("tx.Commit()",StringComparison.Ordinal);
        Assert.True(tx>=0 && revision>tx && snapshot>revision && plan>snapshot && blocked>plan &&
            write>blocked && bump>write && commit>bump);
        Assert.Contains("SqlDmlCount.ExecuteBatch(conn, tx, pending)",dml);
        Assert.Contains("count => count != 1",dml);
        Assert.Contains("decisions.Where(x => x.State == \"READY\")",dml);
        Assert.Contains("SheetStage(current.Stage, row.Stage)",dml);
        Assert.Contains("SheetSource(stage, row.Supplier)",dml);
        Assert.Contains("COALESCE(cost_price,(SELECT purchase_price FROM dbo.positions WHERE id=@id),@cost)",dml);
        Assert.Contains("INSERT dbo.change_log",dml);
        Assert.Contains("if (pending.Count >= 128) FlushWrites()",dml);
        Assert.DoesNotContain("BeginTransaction(",dml);
        Assert.DoesNotContain("LockRevision(",dml);
        Assert.DoesNotContain("BumpPositionRevision(",dml);
        Assert.DoesNotContain("tx.Commit(",dml);
        Assert.DoesNotContain("tx.Rollback(",dml);
    }

    [Fact]
    public void CompositeRevalidationReplansAllCandidatesBeforeAcceptingFrozenIds()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var db=Path.Combine(root.FullName,"src","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlServerProcurement.SheetImport.cs"));
        var capture=source[source.IndexOf("private static OwnedSheetPlan CaptureOwnedSheetPlan(",StringComparison.Ordinal)..
            source.IndexOf("private static string ReadOwnedSheetNativeProof(",StringComparison.Ordinal)];
        var choose=capture.IndexOf("var targetsForRead=ExplicitSheetPreviewIds(rows)",StringComparison.Ordinal);
        var exact=capture.IndexOf("if(expectedInvoiceTargets is not null && targetsForRead is not null)",StringComparison.Ordinal);
        var full=capture.IndexOf("targetsForRead is null ? MaxOwnedSheetCandidates + 1",StringComparison.Ordinal);
        var match=capture.IndexOf("var decisions = PlanSheet(rows, snapshot.Candidates, snapshot.Locked)",StringComparison.Ordinal);
        var check=capture.IndexOf("!expectedInvoiceTargets.SetEquals(ids) || decisions.Any(d=>d.State is not (\"READY\" or \"UNCHANGED\"))",StringComparison.Ordinal);
        var witness=capture.IndexOf("ReadOwnedSheetNativeProof(conn, tx, contractId, ids, token, requiredLegacyFillParity:requiredLegacyFillParity)",StringComparison.Ordinal);
        Assert.True(choose>=0 && exact>choose && full>exact && match>full && check>match && witness>check);
        var writer=File.ReadAllText(Path.Combine(db,"SqlServerProcurement.SheetInvoiceWrite.cs"));
        Assert.Contains("SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive",writer);
        Assert.Contains("expectedInvoiceTargets:reviewedIds",writer);
        Assert.Contains("RequireSameInvoiceSheet(preview,latest)",writer);
        Assert.Contains("expectedInvoiceTargets:displayed.Targets.Select(row=>row.Id).ToHashSet()",writer);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("  \t", true)]
    [InlineData("\u00a0", true)]
    [InlineData(" IN-11 ", false)]
    [InlineData("\u200b", false)]
    public void InvoiceInputFillsOnlyNativeBlankTextAsInLegacy(string original, bool allowed)
    {
        var plan=Plan();
        var targets=new[]{plan.Targets[0] with { InvoiceRef=original }};
        var decisions=PlanSheet(plan.Rows,targets,false);
        var candidate=plan with { Targets=targets, Decisions=decisions };
        if(!allowed)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(candidate));
            return;
        }

        Assert.Equal("READY",Assert.Single(decisions).State);
        Assert.Equal(FillSheetText(original,plan.Rows[0].InvoiceRef),RequireOwnedInvoiceInputs(candidate)[11]);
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
        var large=Enumerable.Range(1,MaxOwnedSheetRows).Select(id=>rows[0] with { PositionId=id }).ToArray();
        var allIds=large.Select(r=>r.PositionId!.Value).ToHashSet();
        Assert.Equal(allIds.OrderBy(id=>id),RequireInvoiceCandidateIds(large,allIds));
        var overflow=large.Append(rows[0] with { PositionId=MaxOwnedSheetRows+1 }).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>RequireInvoiceCandidateIds(overflow,
            overflow.Select(r=>r.PositionId!.Value).ToHashSet()));
        var unrelated=targets[0] with { Id=12 };
        Assert.Equal(PlanSheet(rows,targets,false).Single(),
            PlanSheet(rows,[targets[0],unrelated],false).Single());
        Assert.Equal("BLOCKED",PlanSheet(rows,[],false).Single().State);
        Assert.Equal("BLOCKED",PlanSheet(rows,[targets[0] with { Linked=true }],false).Single().State);
        Assert.Equal("BLOCKED",PlanSheet(rows,targets,true).Single().State);
    }

    [Fact]
    public void ExplicitPreviewReadsOnlyDistinctPositiveIdsWithoutChangingPlannerDecisions()
    {
        var plan=Plan();
        var row=plan.Rows[0];
        var target=plan.Targets[0];
        var unrelated=target with { Id=12 };
        var missing=row with { PositionId=13 };
        var input=new[]{missing,row,row};
        Assert.Equal(new[]{11L,13L},ExplicitSheetPreviewIds(input));
        Assert.Null(ExplicitSheetPreviewIds([row,row with { PositionId=null }]));
        Assert.Null(ExplicitSheetPreviewIds([row with { PositionId=0 }]));
        Assert.Null(ExplicitSheetPreviewIds([]));
        var full=PlanSheet(input,[target,unrelated],false);
        var targeted=PlanSheet(input,[target],false);
        Assert.Equal(full,targeted);
        Assert.All(targeted,d=>Assert.Equal("BLOCKED",d.State));
        Assert.Equal(PlanSheet([row],[target,unrelated],false),PlanSheet([row],[target],false));
        // Composite matching still sees the unrelated duplicate candidate.
        Assert.Equal("BLOCKED",PlanSheet([row with { PositionId=null }],[target,unrelated],false).Single().State);
    }

    [Theory]
    [InlineData(SqlProcurementFieldBatch.BulkThreshold - 1)]
    [InlineData(SqlProcurementFieldBatch.BulkThreshold)]
    [InlineData(SqlNoteWriteBaseline.MaxRefreshPositions)]
    [InlineData(SqlNoteWriteBaseline.MaxRefreshPositions + 1)]
    [InlineData(MaxOwnedSheetRows)]
    [InlineData(MaxOwnedSheetRows + 1)]
    public void InvoiceInputPlanningUsesSharedRowBoundButNeverDropsAnInvalidRow(int count)
    {
        var plan=Plan();
        var rows=Enumerable.Range(1,count).Select(id=>plan.Rows[0] with { PositionId=id,InvoiceRef=$"IN-{id}" }).ToArray();
        var targets=Enumerable.Range(1,count).Select(id=>plan.Targets[0] with { Id=id }).ToArray();
        var decisions=PlanSheet(rows,targets,false);
        Assert.All(decisions,d=>Assert.Equal("READY",d.State));
        var large=plan with { Rows=rows,Targets=targets,Decisions=decisions };
        if (count > MaxOwnedSheetRows)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(large));
            return;
        }

        // These are logical intake limits only; the transaction has a separate scope budget.
        var inputs=RequireOwnedInvoiceInputs(large);
        Assert.Equal(count,inputs.Count);
        Assert.All(rows,row=>Assert.Equal(row.InvoiceRef,inputs[row.PositionId!.Value]));
        var invalid=rows.ToArray();
        invalid[^1]=invalid[^1] with { CostPrice=1m };
        Assert.Throws<SqlWriteDependencyException>(()=>RequireOwnedInvoiceInputs(large with { Rows=invalid }));
    }

    [Fact]
    public void InvoiceWritePreflightChecksActualScopeBeforeRepeatingFullSheetProof()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db",
            "SqlServerProcurement.SheetInvoiceWrite.cs"));
        var actualScope=source.IndexOf("SqlWriteScopeLocks.RequireDomainBudget(Scope)",StringComparison.Ordinal);
        Assert.True(actualScope>=0);
        var prepare=source[source.IndexOf("internal static Task<OwnedSheetInvoiceWrite> PrepareOwnedSheetInvoicesAsync(",
            StringComparison.Ordinal)..source.IndexOf("private static void RequireInvoiceImportAdmitted(",StringComparison.Ordinal)];
        var admission=prepare.IndexOf("RequireInvoiceImportAdmitted(conn,tx,ct);",StringComparison.Ordinal);
        var originals=prepare.IndexOf("var originals=ReadSheetWriteOriginals(",StringComparison.Ordinal);
        var writer=prepare.IndexOf("SqlProcurementFieldCommand.CreateOwnedSchema32Group(",StringComparison.Ordinal);
        var scope=prepare.IndexOf("var prepared=new OwnedSheetInvoiceWrite(",StringComparison.Ordinal);
        var proof=prepare.IndexOf("var latest=CaptureOwnedSheetPlan(",StringComparison.Ordinal);
        var compare=prepare.IndexOf("RequireSameInvoiceSheet(displayed,latest);",StringComparison.Ordinal);
        var publish=prepare.IndexOf("return prepared;",StringComparison.Ordinal);
        Assert.True(admission>=0 && originals>admission && writer>originals && scope>writer &&
            proof>scope && compare>proof && publish>compare);
    }

    [Fact]
    public void InvoiceExecutorRecordsOuterReceiptBeforeExistingNativeProof()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var db=Path.Combine(root.FullName,"src","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlServerProcurement.SheetInvoiceWrite.cs"));
        Assert.Contains("ApplyCore(conn,tx,intent,recordReceipt:true)",source);
        var apply=source[source.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..
            source.IndexOf("private SqlWriteExecutionResult ConfirmInner(",StringComparison.Ordinal)];
        var before=apply.IndexOf("var protectedBefore=ReadOwnedSheetNativeProof(",StringComparison.Ordinal);
        var write=apply.IndexOf("writer.Apply(conn,tx,writer.Intent)",StringComparison.Ordinal);
        var record=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,Intent,receipt)",StringComparison.Ordinal);
        var values=apply.IndexOf("var values=ReadSheetWriteOriginals(",StringComparison.Ordinal);
        var proof=apply.IndexOf("MatchesInvoiceAfterImage(writer.Intent",StringComparison.Ordinal);
        var other=apply.IndexOf("!string.Equals(protectedBefore,ReadOwnedSheetNativeProof(",StringComparison.Ordinal);
        Assert.True(before>=0 && write>before && record>write && values>record && proof>values && other>proof);
        var executor=File.ReadAllText(Path.Combine(db,"SqlWriteExecutor.cs"));
        var route=executor.IndexOf("if (adapter is SqlServerProcurement.OwnedSheetInvoiceWrite invoice)",StringComparison.Ordinal);
        var dispatch=executor.IndexOf("invoice.ApplyAndRecord(conn, tx, intent)",StringComparison.Ordinal);
        var generic=executor.IndexOf("var receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(route>=0 && dispatch>route && generic>dispatch);
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("unselected-peer", true)]
    [InlineData("inverse", true)]
    [InlineData("inverse-collapsed-spaces", false)]
    [InlineData("missing-row", false)]
    [InlineData("wrong-invoice", false)]
    [InlineData("new-company", false)]
    [InlineData("case-drift", false)]
    [InlineData("parallel-owner-disagrees", false)]
    [InlineData("foreign-proof", false)]
    public void NativeInvoiceAfterImageRequiresAllAndOnlyItsStableDependencies(string drift, bool expected)
    {
        var invoiceA=new SqlWriteTarget(SqlWriteEntity.Procurement,1,"invoice_ref");
        var invoiceB=new SqlWriteTarget(SqlWriteEntity.Procurement,2,"invoice_ref");
        var company=new SqlWriteTarget(SqlWriteEntity.Contract,20,"company_id");
        var noteOwner=new SqlWriteTarget(SqlWriteEntity.Position,21,"name");
        var peer=new SqlWriteTarget(SqlWriteEntity.Position,22,"note");
        var blank=SqlWriteValue.From("  \t");
        var codeA=SqlWriteValue.From("IN-A");
        var codeB=SqlWriteValue.From("IN-B");
        var originalCompany=SqlWriteValue.From(null);
        var originalName=SqlWriteValue.From("Valve ");
        var owner=Guid.NewGuid();
        var intent=new SqlWriteIntent(Guid.NewGuid(),owner,SqlProcurementFieldCommand.FixtureKind,
            [new(invoiceA,blank,codeA),new(invoiceB,blank,codeB)],
            [new(company,originalCompany),new(noteOwner,originalName)],Guid.NewGuid(),Guid.NewGuid());
        if(drift.StartsWith("inverse",StringComparison.Ordinal))
        {
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            intent=SqlWriteUndoStep.FromConfirmed(owner,intent,new(SqlWriteExecutionState.ConfirmedApplied,receipt))
                .CreateInverse(Guid.NewGuid(),SqlProcurementFieldCommand.FixtureKind);
        }
        // Physical reread is scoped to the selected IDs. An unrelated peer
        // change outside that scope neither adds to nor replaces its evidence.
        var current=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [invoiceA]=drift=="wrong-invoice"?blank:drift=="inverse-collapsed-spaces"?
                SqlWriteValue.From(""):intent.Changes[0].Desired,
            [invoiceB]=intent.Changes[1].Desired,
            [company]=drift=="new-company"?SqlWriteValue.From(9L):originalCompany,
            [noteOwner]=drift=="case-drift"?SqlWriteValue.From("valve "):originalName,
            [peer]=SqlWriteValue.From(drift=="unselected-peer"?"peer updated":"before")
        };
        var native=current.Where(w=>w.Key!=peer || drift=="foreign-proof")
            .Where(w=>w.Key!=invoiceB || drift!="missing-row")
            .Reverse().Select(w=>new SqlWriteExpectation(w.Key,w.Value))
            .Append(new(company,drift=="parallel-owner-disagrees"?SqlWriteValue.From(9L):current[company]));
        Assert.Equal(expected,MatchesInvoiceAfterImage(intent,native));
    }

    [Fact]
    public void OwnedSheetTextBudgetCountsAllInputFieldsAndRemainsSharedForReadback()
    {
        var row=Plan().Rows[0] with { System="S",Name="N",Unit="U",Supplier="P",Stage="T",
            OrderRef="O",InvoiceRef="I",Replacement="R",Note="Я" };
        var budget=CreateOwnedSheetTextBudget([row,row]);
        Assert.Equal(36L,budget.Bytes);
        var longText=new string('x',SqlWriteBinaryCodec.MaxTextLength);
        var wide=row with { Note=longText };
        var rows=Enumerable.Repeat(wide,8).ToArray();
        var full=CreateOwnedSheetTextBudget(rows);
        var remainder=(SqlWriteBinaryCodec.MaxPayloadBytes-full.Bytes)/2;
        full.Charge(remainder);
        Assert.Equal((long)SqlWriteBinaryCodec.MaxPayloadBytes,full.Bytes);
        Assert.Throws<SqlWriteDependencyException>(()=>full.Charge(1));
        Assert.Throws<SqlWriteDependencyException>(()=>CreateOwnedSheetTextBudget(rows.Append(wide).ToArray()));
        Assert.Throws<SqlWriteDependencyException>(()=>CreateOwnedSheetTextBudget([row with { Note=longText+"x" }]));
        using var canceled=new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(()=>CreateOwnedSheetTextBudget([row],canceled.Token));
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
