using GmcSmeta.Core.Db;
using DateCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlAgreementDateCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAgreementDateCandidateTests
{
    private static readonly Guid Epoch = Guid.Parse("42919d73-2f2a-4e27-97c3-0ee8c88ca71a");
    private static readonly DateTime Day = new(2026,12,30);
    private static readonly DateTime Created = new(2026,11,17,15,12,13,DateTimeKind.Unspecified);
    private const string V1 = "00000000000000AB";
    private const string V2 = "00000000000000AC";
    private static readonly string Family = new('A',64);

    private static SqlWriteValue[] CardFields(DateTime? date) =>
        new object?[]{"M-12",date,2L,"Subject",null,null,"address ","full","post","name",
            "customer","org","post","signer","role","org2","post2","name2","title"}
            .Select(SqlWriteValue.From).ToArray();

    private static DateCommand.Basis Original(DateTime? date,string version=V1,long dop=42,string? family=null,
        IEnumerable<SqlWriteValue>? fields=null) =>
        new(Epoch,13,17,41,dop,family??Family,version,Created,fields??CardFields(date));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnIntentOnlyChangesNativeLegalDateWithoutTouchingMainOrDop(bool clear)
    {
        var before=Original(clear?Day:null);
        var session=Guid.NewGuid();
        var edit=new DateCommand(Guid.NewGuid().ToString("N"),before,clear?"":"30.12.2026",session);
        Assert.Equal(DateCommand.FixtureKind,edit.Kind);
        Assert.Equal(Epoch,edit.Intent.ProtocolEpoch);
        Assert.Equal(session,edit.Intent.ClientSessionId);
        Assert.Equal(edit.Intent.OperationId,edit.Intent.AtomicGroupId);
        var change=Assert.Single(edit.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Agreement,17,"agreement_date"),change.Target);
        Assert.True(change.Expected.MatchesNative(clear?Day:null));
        Assert.True(change.Desired.MatchesNative(clear?null:Day));
        // SqlWriteIntent folds each changed field's original into Expectations
        // alongside explicit dependency witnesses. Both must remain exact.
        Assert.Equal(2,edit.Intent.Expectations.Count);
        var dateExpectation=Assert.Single(edit.Intent.Expectations,x=>x.Target==change.Target);
        Assert.Equal(change.Expected,dateExpectation.Expected);
        var ownerTarget=new SqlWriteTarget(SqlWriteEntity.Agreement,17,"agreement_date_owner");
        var owner=Assert.Single(edit.Intent.Expectations,x=>x.Target==ownerTarget);
        Assert.Equal(SqlWriteValue.From(before.OwnerDigest),owner.Expected);

        var encoded=SqlWriteReceiptCodec.Encode(new(edit.Intent,[new(change.Target,change.Expected,change.Desired)]));
        var decoded=SqlWriteReceiptCodec.Decode(encoded,edit.Intent);
        Assert.True(Assert.Single(decoded.Changes).After.MatchesNative(clear?null:Day));
        Assert.DoesNotContain(edit.Kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(edit.Kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(edit.Kind));
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(edit.Kind));
        Assert.Equal(edit.FixtureNonce,SqlWriteProtocolAdmission.RequireFixtureNonce(edit.Kind,edit));
    }

    [Fact]
    public void ExactScopeUsesAgreementIdentityAndMembershipWithoutExclusiveDocumentLocks()
    {
        var edit=new DateCommand(Guid.NewGuid().ToString("N"),Original(null),"30.12.2026",Guid.NewGuid());
        var requests=edit.PrepareScope(edit.Intent).Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement,17,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),requests);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement,17,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),requests);
        Assert.Contains(new SqlWriteScopeRequest(SqlWriteScopeKey.ForField(Assert.Single(edit.Intent.Changes).Target),SqlWriteLockMode.Exclusive),requests);
        foreach(var id in new long[]{41,42})
            foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure})
                Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,id,role),SqlWriteLockMode.Shared),requests);
        Assert.DoesNotContain(requests,x=>x.Mode==SqlWriteLockMode.Exclusive&&
            x.Key.Resource.Contains("/Contract/",StringComparison.Ordinal));
    }

    [Fact]
    public void NativeDateAndVersionPostimagePreservesEveryOtherCardFieldAndRejectsChangedFamily()
    {
        var fields=CardFields(Day);
        var before=Original(Day,fields:fields);
        fields[6]=SqlWriteValue.From("mutation"); // displayed basis cannot be mutated by caller
        Assert.Equal("address ",before.Native[6].Value);
        var after=before.After(null,V2);
        Assert.Null(after.Date);
        Assert.Equal(V2,after.Version);
        Assert.Equal(before.CreatedUtc.ToBinary(),after.CreatedUtc.ToBinary());
        Assert.True(after.Same(Original(null,V2)));
        Assert.False(after.Same(Original(null,V1)));
        Assert.False(after.Same(Original(null,V2,dop:43)));
        Assert.False(after.Same(Original(null,V2,family:new string('B',64))));
        Assert.NotEqual(before.OwnerDigest,after.OwnerDigest);
        Assert.NotEqual(after.OwnerDigest,Original(null,V2,dop:43).OwnerDigest);
        Assert.NotEqual(after.OwnerDigest,Original(null,V2,family:new string('B',64)).OwnerDigest);
        var altered=CardFields(null);
        altered[6]=SqlWriteValue.From("address");
        Assert.False(after.Same(Original(null,V2,fields:altered)));
        Assert.Equal(before.Native.Where((_,i)=>i!=1),after.Native.Where((_,i)=>i!=1));
        Assert.Throws<SqlWriteDependencyException>(()=>before.After(null,V1));
        Assert.Throws<SqlWriteDependencyException>(()=>before.After(Day,V2));
    }

    [Fact]
    public void NativeDateNeverAcceptsTimestampOffsetOrStringAsSqlDate()
    {
        Assert.True(DateCommand.IsNativeDate(null));
        Assert.True(DateCommand.IsNativeDate(Day));
        Assert.False(DateCommand.IsNativeDate(Day.AddSeconds(1)));
        Assert.False(DateCommand.IsNativeDate(DateTime.SpecifyKind(Day,DateTimeKind.Utc)));
        Assert.False(DateCommand.IsNativeDate("30.12.2026"));
        Assert.False(DateCommand.IsNativeDate(new DateTimeOffset(Day,TimeSpan.Zero)));
        Assert.Throws<SqlWriteDependencyException>(()=>Original(Day.AddTicks(1)));
        Assert.Throws<SqlWriteDependencyException>(()=>Original(DateTime.SpecifyKind(Day,DateTimeKind.Utc)));
        Assert.Throws<SqlWriteDependencyException>(()=>Original(null,version:"wrong"));
        Assert.Throws<SqlWriteDependencyException>(()=>Original(null,dop:41));
        Assert.Throws<ArgumentException>(()=>new DateCommand(Guid.NewGuid().ToString("N"),Original(null),"31.02.2026",Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>new DateCommand(Guid.NewGuid().ToString("N"),Original(Day),"30.12.2026",Guid.NewGuid()));
    }

    [Fact]
    public void SyntheticAckCannotCreateOwnInverseWithoutExactNativePostJournalWitness()
    {
        var session=Guid.NewGuid();
        var before=Original(null);
        var edit=new DateCommand(Guid.NewGuid().ToString("N"),before,"30.12.2026",session);
        var change=Assert.Single(edit.Intent.Changes);
        var receipt=new SqlWriteReceipt(edit.Intent,[new(change.Target,change.Expected,change.Desired)]);
        var current=before.After(Day,V2);
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        Assert.False(edit.CanUndo(session,ack,current));
        Assert.False(edit.CanUndo(Guid.NewGuid(),ack,current));
        Assert.False(edit.CanUndo(session,new(SqlWriteExecutionState.Unconfirmed),current));
        Assert.Throws<SqlWriteDependencyException>(()=>edit.Inverse(session,ack,current));
    }

    [Fact]
    public void NewSqlIsOnlyLegalDateCasAndNoRuntimeActivationIsBorrowed()
    {
        var sql=DateCommand.DateUpdateSql;
        Assert.Contains("UPDATE dbo.agreements SET agreement_date=@date",sql);
        Assert.Contains("row_version=CONVERT(binary(8),@version,2)",sql);
        Assert.Contains("agreement_date IS NULL AND @old IS NULL",sql);
        Assert.Contains("OUTPUT inserted.row_version",sql);
        Assert.DoesNotContain("UPDATE dbo.contracts",sql);
        Assert.DoesNotContain("meta.rev",sql);
        Assert.DoesNotContain("company_id=",sql);
        Assert.Contains("system_type_id=TYPE_ID(N'date')",DateCommand.DateFieldAvailabilitySql);
        Assert.Contains("max_length=3 AND is_nullable=1",DateCommand.DateFieldAvailabilitySql);
        Assert.Contains("sys.foreign_key_columns",DateCommand.DateFieldAvailabilitySql);
        Assert.Contains("c.name COLLATE Latin1_General_100_BIN2=N'agreement_date'",DateCommand.DateFieldAvailabilitySql);
    }
}
