using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using DateCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlAgreementDateCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAgreementDateOptionalAdmissionTests
{
    private sealed class WrongAdapter : ISqlWriteAdapter
    {
        public string Kind => DateCommand.FixtureKind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => throw new NotSupportedException();
        public void Validate(SqlConnection cn,SqlTransaction tx,SqlWriteIntent intent) => throw new NotSupportedException();
        public SqlWriteReceipt Apply(SqlConnection cn,SqlTransaction tx,SqlWriteIntent intent) => throw new NotSupportedException();
    }

    [Fact]
    public void DateIsExactIndependentOptionalKindWithoutGeneratedIdentityOrDefaultInstall()
    {
        var kind=DateCommand.FixtureKind;
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind+" "));
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(kind,new WrongAdapter()));
        var capability=SqlRuntimeOptionalAdapterStatus.AgreementDateCapability;
        Assert.Equal(kind,capability.Kind);
        Assert.False(capability.RequiresGeneratedIdentity);
        Assert.DoesNotContain(capability,SqlRuntimeOptionalAdapterStatus.Kinds);
        using var recovery=new SqlCommand();
        SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(recovery,kind);
        Assert.Equal(kind,recovery.Parameters["@catalogFenceKind"].Value);
        Assert.Equal(kind,recovery.Parameters["@manifestAgreementDateKind"].Value);
        Assert.Contains("protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@manifestAgreementDateKind)",recovery.CommandText);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@catalogFenceKind)",recovery.CommandText);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@catalogFenceKind)",recovery.CommandText);
        Assert.DoesNotContain(SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql,recovery.CommandText);
    }

    [Theory]
    [InlineData(true,0,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,1,true,true,"READY","METADATA_ONLY")]
    [InlineData(true,1,true,false,"INCOMPATIBLE","LEGAL_DATE_NATIVE_MEMBERSHIP_OR_HISTORY_RANGES_NOT_VERIFIED")]
    [InlineData(true,1,false,true,"INCOMPATIBLE","TYPED_ADAPTER_NOT_REGISTERED")]
    [InlineData(true,2,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,-1,true,true,"INCOMPATIBLE","ADAPTER_METADATA_INVALID")]
    [InlineData(false,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    public void MetadataStatusNeverConfusesMissingDisabledOrUnprovenWithReady(
        bool installation,int state,bool registered,bool shape,string expected,string reason)
    {
        var capability=SqlRuntimeOptionalAdapterStatus.AgreementDateCapability;
        var result=SqlRuntimeOptionalAdapterStatus.Classify(capability,installation,state,registered,
            generated:false,agreementDateShape:shape);
        Assert.Equal(expected,result.Status);
        Assert.Equal(reason,result.Reason);
    }

    [Fact]
    public void ExplicitActivationAndRecoveryReuseExactExistingInfrastructure()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var tools=Path.Combine(app,"..","..","tools","runtime-setup","GmcSmeta.RuntimeSetup");
        var upgrade=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));
        var activation=upgrade.Split("internal static bool EnableAgreementDate(")[1]
            .Split("private static bool HasExactGeneratedIdentitySlot(")[0];
        Assert.Contains("EnableKind(conn, tx, target, deployment, epoch, SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind",activation);
        Assert.Contains("SqlServerWorkspace.SqlAgreementDateCommand.ReviewedDateShape(c,t,default)",activation);
        Assert.DoesNotContain("prepareMissing",activation);
        Assert.DoesNotContain("CREATE INDEX",activation);
        Assert.DoesNotContain("EnableAgreementDate",File.ReadAllText(Path.Combine(db,"SqlRuntimeInstaller.cs")));
        Assert.DoesNotContain("EnableAgreementDate",File.ReadAllText(Path.Combine(tools,"RuntimeOfficeProtocolApply.cs")));
        var preparation=File.ReadAllText(Path.Combine(db,"SqlWritePreparation.cs"));
        Assert.Contains("SqlAgreementCompanyCommand.FixtureKind or SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind",preparation);
        Assert.Contains("AppendOptionalRecoveryFence(command, intent.Kind)",preparation);
        var executor=File.ReadAllText(Path.Combine(db,"SqlWriteExecutor.cs"));
        Assert.Contains("adapter is SqlServerWorkspace.SqlAgreementDateCommand agreementDate",executor);
        Assert.Contains("SqlWriteJournalResult.Recorded(agreementDate.ApplyAndRecord(conn, tx, intent))",executor);
        var setup=File.ReadAllText(Path.Combine(tools,"Program.cs"));
        Assert.Contains("var agreementDateStatus=args is [\"--agreement-date-status\", _, _, _]",setup);
        Assert.Contains("\"--enable-agreement-date\" => SqlRuntimeObjectCreateUpgrade.EnableAgreementDate(conn,tx,target,args[2],upgradeEpoch)",setup);
        Assert.Contains("Inspect --agreement-date-status; do not retry an uncertain activation.",setup);
    }

    [Fact]
    public void OnlyAcknowledgedDateRefreshesTheAffectedOwnerUsingExistingNavigationAndHistory()
    {
        var app=AppResourceSource.AppDirectory();
        var modal=File.ReadAllText(Path.Combine(app,"AgreementCardView.OwnedLegalCreate.cs"));
        var card=File.ReadAllText(Path.Combine(app,"AgreementCardView.xaml.cs"));
        var shell=File.ReadAllText(Path.Combine(app,"MainWindow.AgreementCard.cs"));
        var known=modal.IndexOf("_=SqlWriteReceipt.RequireConfirmed(_legalCreateSession,command.Intent,result)",StringComparison.Ordinal);
        var marker=modal.IndexOf("_dateNavigation=new(_objectId,dateChange.MainId,dateChange.DopId,floor)",known,StringComparison.Ordinal);
        var reload=modal.IndexOf("if(await LoadCard(legalId",marker,StringComparison.Ordinal);
        Assert.True(known>=0&&marker>known&&reload>marker);
        Assert.Contains("return (page._editObjectFolderTagRequested, page._editOwnedApplicationRequested, page._dateNavigation)",card);
        Assert.Contains("action.DateChange is { } date",shell);
        var refresh=shell.Split("private async Task RefreshOwnedAgreementDateAsync(")[1]
            .Split("private bool CanOpenOwnedObjectLegalCard(")[0];
        Assert.Contains("Workspace.ReadScopedObjectNavigation(conn,tx,owner,null,cursor,ct,mode)",refresh);
        Assert.Contains("fresh.Cursor.IsCompletedContinuationOf(ScopedShellCursor)",refresh);
        Assert.Contains("PublishScopedObjectRows(fresh)",refresh);
        Assert.Contains("ShowObject(fresh.Object,fresh)",refresh);
        Assert.Contains("OpenScopedEstimate(affected,route.Connection,nonce,rebuildTree:true)",refresh);
        Assert.Contains("(open==date.MainId || open==date.DopId)",refresh);
        Assert.DoesNotContain("ReloadNavigationDataAsync",refresh);
        Assert.DoesNotContain("SqlWriteExecutor",refresh);
        Assert.DoesNotContain("_estimateCache.Remove",refresh);
    }
}
