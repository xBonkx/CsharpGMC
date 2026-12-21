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
        var forward=new SqlPositionToSectionCommand(nonce,sections,[root],root,
            [SqlWriteValue.From("Обычная позиция"),SqlWriteValue.From(Math.BitIncrement(8d))],Guid.NewGuid(),session);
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
            [root,new(44,11,43,5,null,false)],root,[SqlWriteValue.From("Обычная")],Guid.NewGuid(),session));

        SqlWriteExecutionResult Confirm(SqlPositionToSectionCommand c,long id)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                { GeneratedIdentity=SqlWriteGeneratedIds.Encode(c.Intent,nonce,[id]) });
        var receipt=Confirm(forward,55);
        Assert.Throws<SqlWriteDependencyException>(()=>forward.CreateInverse(session,receipt,Guid.NewGuid(),54));
        var undo=forward.CreateInverse(session,receipt,Guid.NewGuid(),55);
        Assert.True(undo.IsUndo);
        Assert.Equal(move.Expected,Assert.Single(undo.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.System).Desired);
        Assert.False(undo.CreateInverse(session,Confirm(undo,55),Guid.NewGuid(),55).IsUndo);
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
        var create=sql.IndexOf("InsertSectionInTransaction(conn,tx",StringComparison.Ordinal);
        var forward=sql.IndexOf("Move(conn,tx,row.SystemId,id)",StringComparison.Ordinal);
        var journal=sql.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var proof=sql.IndexOf("RequireTerminal(conn,tx,receipt.GeneratedIdentity,default)",StringComparison.Ordinal);
        Assert.True(create>=0 && create<forward && forward<journal && journal<proof);
        Assert.Contains("Move(conn,tx,own,row.SystemId);",sql);
        Assert.Contains("DeleteEmpty(conn,tx,own);",sql);
        Assert.Contains("child.parent_id=p.id OR child.stage_src=p.id",sql);
        Assert.Contains("SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,token)",sql);
        Assert.Contains("SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate",sql);
        var terminal=sql.IndexOf("private long RequireTerminal",StringComparison.Ordinal);
        Assert.Contains("RequireSchema(conn,tx,token);",sql[terminal..]);
        Assert.DoesNotContain("LockRevision",sql);
    }
}
