using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlPositionToSectionTests
{
    [Fact]
    public void OnePositionPromotesWithLegacyRanksAndAnOwnTypedSystemIdForUndo()
    {
        var owner=new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        SqlServerDatabase.SectionEntry[] entries=[new(11,null,0,"Первый"),new(12,null,1,"Следующий"),new(13,null,2,"Третий")];
        var sections=new SqlSectionCreateCommand.Original(owner,new("kp","1","2026-12-21","КП"),entries);
        Assert.Equal(12L,SqlPositionToSectionCommand.LegacySectionAnchor(entries,11));
        Assert.Equal(13L,SqlPositionToSectionCommand.LegacySectionAnchor(entries,13));
        Assert.Null(SqlPositionToSectionCommand.LegacySectionAnchor([entries[0],entries[1] with {ParentId=11}],11));
        var root=new SqlPositionTransferOriginal.Row(43,11,null,4,null,false);
        var nonce=Guid.NewGuid().ToString("N"); var session=Guid.NewGuid();
        var forward=new SqlPositionToSectionCommand(nonce,sections,[root],
            [new(root,[SqlWriteValue.From("Обычная позиция"),SqlWriteValue.From(Math.BitIncrement(8d))])],Guid.NewGuid(),session);
        Assert.Equal(SqlPositionToSectionCommand.FixtureKind,forward.Intent.Kind);
        Assert.NotEqual(SqlSectionCreateCommand.FixtureKind,forward.Intent.Kind);
        Assert.Contains(forward.Intent.Kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(forward.Intent.Kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(SqlSectionCreateCommand.FixtureKind,forward));
        Assert.NotEmpty(SqlWriteExecutor.Prepare(forward.Intent,forward).DomainScope.Requests);
        var move=Assert.Single(forward.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.System);
        Assert.Equal(13L,move.Target.Id); Assert.True(move.Expected.MatchesNative(2)); Assert.True(move.Desired.MatchesNative(3));
        Assert.Contains(forward.Intent.Expectations,e=>e.Target.Field=="promotion_value_1" && e.Expected.MatchesNative(Math.BitIncrement(8d)));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlPositionToSectionCommand(nonce,sections,
            [root,new(44,11,43,5,null,false)],[new(root,[SqlWriteValue.From("Обычная")])],Guid.NewGuid(),session));

        SqlWriteExecutionResult Confirm(SqlPositionToSectionCommand c,long id)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                { GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,nonce,[id]) });
        var receipt=Confirm(forward,55);
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateInverse(session,receipt,Guid.NewGuid(),[54]));
        var undo=forward.CreateInverse(session,receipt,Guid.NewGuid(),[55]);
        Assert.True(undo.IsUndo);
        Assert.Equal(move.Expected,Assert.Single(undo.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.System).Desired);
        Assert.False(undo.CreateInverse(session,Confirm(undo,55),Guid.NewGuid(),[55]).IsUndo);
    }

    [Fact]
    public void MenuDoesNotRestrictPromotionToOnePosition()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ScopedPositionToSection.cs");
        Assert.DoesNotContain("selection.Count!=1",app);
        Assert.Contains("selected,owner,Guid.NewGuid()",app);
    }

    [Fact]
    public void BatchPromotesInLegacySelectionOrderAndUndoRequiresEveryOwnId()
    {
        var owner=new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        SqlServerDatabase.SectionEntry[] entries=[new(11,null,0,"Первый"),new(12,null,1,"Следующий"),new(13,null,2,"Третий")];
        var sections=new SqlSectionCreateCommand.Original(owner,new("kp","1","2026-12-21","КП"),entries);
        var first=new SqlPositionTransferOriginal.Row(43,11,null,4,null,false);
        var second=new SqlPositionTransferOriginal.Row(44,11,null,5,null,false);
        SqlPositionToSectionCommand.Pick p=new(first,[SqlWriteValue.From("А")]), q=new(second,[SqlWriteValue.From("Б")]);
        var nonce=Guid.NewGuid().ToString("N"); var session=Guid.NewGuid();var operation=Guid.NewGuid();
        SqlPositionToSectionCommand Create(params SqlPositionToSectionCommand.Pick[] selected)=>
            new(nonce,sections,[first,second],selected,operation,session);
        var forward=Create(q,p);
        Assert.NotEqual(Create(p,q).Intent.RequestFingerprint,forward.Intent.RequestFingerprint);
        Assert.Equal(new long[]{11,12,55,58,13},forward.ExpectedSections([55,58]).Select(e=>e.Id));
        Assert.Equal(new[]{"Б","А"},forward.ExpectedSections([55,58]).Where(e=>e.Id>13).Select(e=>e.Name));
        Assert.Equal(new[]{0,1,2,3,4},forward.ExpectedSections([55,58]).Select(e=>e.Order));
        Assert.Equal(2,forward.Intent.Changes.Count(x=>x.Target.Entity==SqlWriteEntity.Position));
        Assert.True(Assert.Single(forward.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.System).Desired.MatchesNative(4));

        SqlWriteExecutionResult Confirm(SqlPositionToSectionCommand c,long[] ids)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                { GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,nonce,ids) });
        var result=Confirm(forward,[55,58]);
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateInverse(session,result,Guid.NewGuid(),[55]));
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateInverse(session,result,Guid.NewGuid(),[58,55]));
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateInverse(session,result,Guid.NewGuid(),[55,59]));
        var undo=forward.CreateInverse(session,result,Guid.NewGuid(),[55,58]);
        Assert.True(undo.IsUndo);
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Id==44 && e.Target.Field=="promotion_created_id" && e.Expected.MatchesNative(55L));
        Assert.Contains(undo.Intent.Expectations,e=>e.Target.Id==43 && e.Target.Field=="promotion_created_id" && e.Expected.MatchesNative(58L));
        Assert.Equal(entries,undo.ExpectedSections(null));
        var redo=undo.CreateInverse(session,Confirm(undo,[55,58]),Guid.NewGuid(),[55,58]);
        Assert.False(redo.IsUndo);
        Assert.Equal(new long[]{11,12,61,62,13},redo.ExpectedSections([61,62]).Select(e=>e.Id));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(p,p));
        var foreign=second with {SystemId=12};
        var mixed=new SqlPositionToSectionCommand(nonce,sections,[first,foreign],
            [p,q with {Position=foreign}],operation,session);
        Assert.Equal(new long[]{11,12,55,13,58},mixed.ExpectedSections([55,58]).Select(e=>e.Id));
        Assert.Equal(new[]{0,1,2,3,4},mixed.ExpectedSections([55,58]).Select(e=>e.Order));
        Assert.Equal(new[]{first with {SystemId=55},foreign with {SystemId=58}},mixed.ExpectedRows([55,58]));
        Assert.Equal(entries,mixed.ExpectedSections(null));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlPositionToSectionCommand(nonce,sections,
            [first,second,new(45,11,44,6,null,false)],[p,q],operation,session));
    }

    [Fact]
    public void MixedSectionsMoveEachRootWithDirectComponentsAndUndoRestoresLinks()
    {
        var owner=new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        SqlServerDatabase.SectionEntry[] entries=[new(11,null,0,"Первый"),new(12,null,1,"Второй"),new(13,null,2,"Третий")];
        var sections=new SqlSectionCreateCommand.Original(owner,new("kp","1","2026-12-21","КП"),entries);
        var first=new SqlPositionTransferOriginal.Row(43,11,null,4,null,false);
        var firstChild=new SqlPositionTransferOriginal.Row(44,11,43,5,null,false);
        var second=new SqlPositionTransferOriginal.Row(45,12,null,6,null,false);
        var secondChild=new SqlPositionTransferOriginal.Row(46,12,45,7,null,false);
        var unrelated=new SqlPositionTransferOriginal.Row(47,12,null,8,null,false);
        SqlPositionToSectionCommand.Pick p=new(first,[SqlWriteValue.From("А")]);
        SqlPositionToSectionCommand.Pick q=new(second,[SqlWriteValue.From("Б")]);
        var images=new Dictionary<long,SqlWriteValue[]>{{44,[SqlWriteValue.From("Комп1")]},{46,[SqlWriteValue.From("Комп2")]}};
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();var operation=Guid.NewGuid();
        var command=new SqlPositionToSectionCommand(nonce,sections,[first,firstChild,second,secondChild,unrelated],
            [q,p],operation,session,componentImages:images);
        Assert.Equal(new long[]{11,12,57,13,56},command.ExpectedSections([56,57]).Select(e=>e.Id));
        Assert.Equal(new[]{"Первый","Второй","А","Третий","Б"},command.ExpectedSections([56,57]).Select(e=>e.Name));
        Assert.Equal(new[]{0,1,2,3,4},command.ExpectedSections([56,57]).Select(e=>e.Order));
        Assert.Equal(new[]{first with {SystemId=57},firstChild with {SystemId=57,ParentId=null},
            second with {SystemId=56},secondChild with {SystemId=56,ParentId=null},unrelated},command.ExpectedRows([56,57]));
        SqlWriteExecutionResult result=new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,nonce,[56,57])});
        var undo=command.CreateInverse(session,result,Guid.NewGuid(),[56,57]);
        Assert.Equal(entries,undo.ExpectedSections(null));
        Assert.Equal(new[]{first,firstChild,second,secondChild,unrelated},undo.ExpectedRows(null));
        var redo=undo.CreateInverse(session,new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(undo.Intent,undo.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(undo.Intent,nonce,[56,57])}),Guid.NewGuid(),[56,57]);
        Assert.False(redo.IsUndo);
        Assert.Equal(new long[]{11,12,62,13,61},redo.ExpectedSections([61,62]).Select(e=>e.Id));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlPositionToSectionCommand(nonce,sections,
            [first,firstChild,second,secondChild,new(48,12,46,9,null,false)], [p,q], operation, session, componentImages:images));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlPositionToSectionCommand(nonce,sections,
            [first,firstChild,second,secondChild with {SystemId=11}], [p,q], operation, session, componentImages:images));
    }

    [Fact]
    public void PromotionFlattensOnlyItsDirectComponentsAndUndoRestoresTheExactParent()
    {
        var owner=new SqlSectionIdentity(1,2,Guid.NewGuid(),"","kp",8,null,null,"",null,null,null,false,true);
        var sections=new SqlSectionCreateCommand.Original(owner,new("kp","1","2026-12-21","КП"),[new(11,null,0,"Первый")]);
        var root=new SqlPositionTransferOriginal.Row(43,11,null,4,null,false);
        var child=new SqlPositionTransferOriginal.Row(44,11,43,9,null,false);
        var unrelated=new SqlPositionTransferOriginal.Row(45,11,null,10,null,false);
        SqlPositionToSectionCommand.Pick pick=new(root,[SqlWriteValue.From("Родитель")]);
        var images=new Dictionary<long,SqlWriteValue[]>{{44,[SqlWriteValue.From("Комплектующее")]}};
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();var operation=Guid.NewGuid();
        SqlPositionToSectionCommand Create(params SqlPositionTransferOriginal.Row[] rows)=>
            new(nonce,sections,rows,[pick],operation,session,componentImages:images);
        var command=Create(root,child,unrelated);
        Assert.Equal(new[]{root with {SystemId=55},child with {SystemId=55,ParentId=null},unrelated},command.ExpectedRows([55]));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Id==44 && e.Target.Field=="promotion_value_0" && e.Expected.MatchesNative("Комплектующее"));
        SqlWriteExecutionResult result=new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,nonce,[55])});
        var undo=command.CreateInverse(session,result,Guid.NewGuid(),[55]);
        Assert.Equal(new[]{root,child,unrelated},undo.ExpectedRows(null));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(root,child with {SystemId=12},unrelated));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(root,child,unrelated with {ParentId=44}));
        Assert.Throws<SqlWriteDependencyException>(()=>Create(root,child,unrelated with {StageSource=44}));
    }

    [Fact]
    public void PromotionRechecksItsExactOwnerAndSelectionAfterItsOwnReservationWithoutRequiringIdle()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ScopedPositionToSection.cs");
        var menuGuard=app.Split("private bool CanStartScopedPositionToSection")[1].Split("private bool PositionToSectionSelectionCurrent")[0];
        Assert.Contains("ScopedStructureContextReady(current)",menuGuard);
        Assert.Contains("PositionToSectionSelectionCurrent(current,original,selection)",menuGuard);
        var shared=app.Split("private bool PositionToSectionSelectionCurrent")[1].Split("private async Task PromoteScopedPositionAsync")[0];
        Assert.Contains("CommandSelectionCurrent(selection)",shared);
        Assert.Contains("original.Identity!=_scopedStructureIdentity",shared);
        Assert.Contains("SqlPositionToSectionCommand.FitsMemberScope",shared);
        Assert.Contains("current.NativePositionOrders",shared);
        Assert.Contains("p.Value.StageSource is not null",shared);
        Assert.Contains("!orders.Any",shared);
        var route=app.Split("private async Task PromoteScopedPositionAsync")[1].Split("private async Task<bool> TryRunScopedPositionToSectionHistoryAsync")[0];
        var owner=route.Split("bool OwnerCurrent()")[1].Split("bool Ready()")[0];
        Assert.Contains("ReferenceEquals(window,Window.GetWindow(this))",owner);
        Assert.Contains("current.IsCompletedContinuationOf(shown)",owner);
        Assert.Contains("owner==_scopedSession",owner);
        Assert.Contains("!HasActiveEstimateEdit()",owner);
        Assert.Contains("!ReferenceEquals(row.Source,sources[i])",owner);
        Assert.Contains("PositionToSectionSelectionCurrent(document,original,selection)",owner);
        Assert.Contains("bool Ready() => OwnerCurrent() && ScopedEstimateReady(document)",route);
        Assert.Contains("if(!Ready()) return;",route);
        var admission=route.Split("bool BeforeAdmission()")[1].Split(';')[0];
        Assert.Contains("OwnerCurrent() && _scopedWritePending",admission);
        Assert.Contains("Volatile.Read(ref _pendingWrites)==1",admission);
        Assert.Contains("ScopedQueuePending==0",admission);
        Assert.Contains("_scopedUnresolved is null && _scopedQueue?.Blocked!=true",admission);
        Assert.DoesNotContain("ScopedEstimateReady",admission);
        Assert.DoesNotContain("CanStartScopedPositionToSection",admission);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",route);
        var submit=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs").Split("private async Task SubmitScopedEstimateAsync(")[1];
        var reservation=submit.IndexOf("Interlocked.Increment(ref _pendingWrites)",StringComparison.Ordinal);
        var dispatch=submit.IndexOf("await DispatchScopedEstimateAsync",StringComparison.Ordinal);
        Assert.True(reservation>=0 && dispatch>reservation);
    }
    [Fact]
    public void ActualMenuRoutesCreateAndMoveThroughOneJournalAndExactReadback()
    {
        var cells=AppResourceSource.ReadSource("EstimateView.Cells.cs");
        Assert.Contains("await PromoteScopedPositionAsync();",cells);
        var menu=AppResourceSource.ReadSource("EstimateView.TemporaryView.cs");
        Assert.Contains("CanStartScopedPositionToSection(selection)",menu);
        var app=AppResourceSource.ReadSource("EstimateView.ScopedPositionToSection.cs");
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",app);
        Assert.Contains("promote.ResolveAsync(connection,owner,previous.Result,shown)",app);
        var read=AppResourceSource.ReadSource("EstimateView.ScopedStructure.cs");
        Assert.Contains("promote.ReadReceiptValues(conn,tx,expectedGenerated,ct)",read);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlPositionToSectionCommand.cs");
        var create=sql.IndexOf("ids=CreateAndMoveBatch(conn,tx)",StringComparison.Ordinal);
        var journal=sql.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var proof=sql.IndexOf("RequireTerminal(conn,tx,receipt.GeneratedIdentity,default)",StringComparison.Ordinal);
        Assert.True(create>=0 && create<journal && journal<proof);
        Assert.Contains("RestoreBatch(conn,tx,own);",sql);
        Assert.Contains("IF @@ROWCOUNT<>@memberCount THROW 51007,'Incomplete position promotion'",sql);
        Assert.Contains("IF @@ROWCOUNT<>@memberCount THROW 51007,'Incomplete position restore'",sql);
        Assert.Contains("HAVING COUNT_BIG(l.entity_id)<>1",sql);
        Assert.Contains("e.position_id=child.id AND e.parent_id=p.id AND e.system_id=child.system_id",sql);
        Assert.Contains("child.stage_src=p.id",sql);
        Assert.Contains("parent_id=v.parent_id FROM dbo.positions",sql);
        Assert.Contains("SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,token)",sql);
        Assert.Contains("SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate",sql);
        var terminal=sql.IndexOf("private long[] RequireTerminal",StringComparison.Ordinal);
        Assert.Contains("RequireSchema(conn,tx,token);",sql[terminal..]);
        Assert.DoesNotContain("LockRevision",sql);
    }
}
