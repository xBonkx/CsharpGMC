using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Independent financial regression gate for the isolated SQL rehearsal.
/// It exercises the application calculation readers, not a second approximation
/// of their formulas. Equality is exact (including sub-cent internal values).
/// This is not a Python-runtime parity certificate or permission to write v31.</summary>
public sealed record MigrationFinanceSnapshot(
    IReadOnlyDictionary<int,ContractTotals> Contracts,
    IReadOnlyDictionary<long,SqlServerActs.ActInfo> Acts,
    IReadOnlyDictionary<(long DocumentId,string Key),MigrationFinanceSnapshot.GroupAmounts> Groups)
{
    public sealed record GroupAmounts(decimal Net,decimal Vat,decimal Gross,
        decimal Year,decimal SinceStart,bool GrossCumulative,int ActCount);

    public static MigrationFinanceSnapshot Read(SqlConnection connection,int expectedVersion)
    {
        SqlMigrationPlan.RequireRehearsalSource(connection.Database);
        return ReadCore(connection,expectedVersion);
    }

    public static MigrationFinanceSnapshot ReadApprovedAgreementMigration(SqlConnection connection,int expectedVersion)
    {
        if (!SqlSchemaCompatibility.IsApprovedCutover(connection.Database,connection.DataSource) &&
            !SqlSchemaCompatibility.IsAgreementTestDatabase(connection.Database,connection.DataSource))
            throw new InvalidOperationException("This migration snapshot requires the approved office database or its dedicated local Agreement Pilot.");
        return ReadCore(connection,expectedVersion);
    }

    // The release comparison uses the very same native readers as migration,
    // inside one frozen Snapshot per isolated copy. The old migration gates
    // still fail immediately; diagnostics may record a precise missing owner.
    internal static MigrationFinanceSnapshot ReadInSnapshot(SqlConnection connection,SqlTransaction tx,int expectedVersion,string? ownedNonce,
        Action<int,IReadOnlyList<SqlServerActs.ActInfo>,SqlServerKsContractScope.Scope?> local,
        Action<int,KsGroupReport> group,Action<int,string,Exception> failure)
    {
        if(ownedNonce is null || SqlRuntimeAdmission.Active) SqlMigrationPlan.RequireRehearsalSource(connection.Database);
        if(tx.IsolationLevel!=IsolationLevel.Snapshot || !ReferenceEquals(tx.Connection,connection))
            throw new InvalidOperationException("Release finance comparison requires an active Snapshot.");
        if(ownedNonce is not null)
        {
            if(expectedVersion!=32) throw new InvalidOperationException("Owned schema32 finance snapshot required.");
            SqlFeedSnapshot.RequireSnapshot(connection,tx);
            SqlWriteClientAdmission.RequireOwnedFixture(connection,tx,ownedNonce);
        }
        return ReadCore(connection,expectedVersion,tx,local,group,failure,ownedNonce is not null);
    }

    private static MigrationFinanceSnapshot ReadCore(SqlConnection connection,int expectedVersion,SqlTransaction? tx=null,
        Action<int,IReadOnlyList<SqlServerActs.ActInfo>,SqlServerKsContractScope.Scope?>? observeLocal=null,
        Action<int,KsGroupReport>? observeGroup=null,Action<int,string,Exception>? failure=null,bool owned=false)
    {
        _=SqlMigrationPlan.Script(expectedVersion,expectedVersion);
        using(var cmd=new SqlCommand(
            "SET QUOTED_IDENTIFIER ON; SELECT [value] FROM dbo.meta WHERE [key]=N'schema_version'",connection,tx))
        using(var reader=cmd.ExecuteReader())
        {
            if(!reader.Read()||
                Convert.ToString(reader.GetValue(0),CultureInfo.InvariantCulture)!=expectedVersion.ToString(CultureInfo.InvariantCulture)
                ||reader.Read())throw new InvalidOperationException("Unexpected finance snapshot schema.");
        }
        var contracts=Totals.ReadSqlBatch(connection,null,out _,expectedVersion,transaction:tx).ToDictionary(c=>c.Id);
        var acts=new Dictionary<long,SqlServerActs.ActInfo>();
        var groups=new Dictionary<(long DocumentId,string Key),GroupAmounts>();
        foreach(var contract in contracts.Values.OrderBy(c=>c.Id))
        {
            try
            {
                var local=SqlServerActs.ActsOfVersion(connection,contract.Id,tx,expectedVersion);
                foreach(var act in local)acts.Add(act.Id,act);
                SqlServerKsContractScope.Scope? scope=null;
                // Also exercise real legal scope and cumulative KS3 openings.
                // Nonlegal KP acts still get their individual KS3 in observeLocal.
                if(local.Count!=0 && contract.Kind is "main" or "dop")
                {
                    var model=owned && expectedVersion==32 && tx is not null ? new SqlKsReadModel(connection,tx,contract.Id,local):null;
                    scope=SqlServerKsContractScope.Read(connection,contract.Id,expectedVersion,transaction:tx,readModel:model);
                    var prepared=new KsGroupReport.Prepared(scope);
                    foreach(var grouping in KsWorkspaceProjection.Build(scope.Acts))
                    {
                        var report=prepared.Group(grouping.Key);
                        groups.Add((contract.Id,grouping.Key),new(report.PeriodNet,report.PeriodVat,
                            report.PeriodGross,report.YearNet,report.SinceStartNet,report.GrossCumulative,report.Acts.Count));
                        observeGroup?.Invoke(contract.Id,report);
                    }
                }
                observeLocal?.Invoke(contract.Id,local,scope);
            }
            catch(Exception ex) when(failure is not null) { failure(contract.Id,"KS2/KS3",ex); }
        }
        using(var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.acts",connection,tx))
            if(SqlInteger.RequireInt64(count.ExecuteScalar())!=acts.Count)
            {
                var error=new InvalidOperationException("Incomplete act finance snapshot.");
                if(failure is null) throw error;
                failure(0,"Act census",error);
            }
        return new(contracts,acts,groups);
    }

    public void RequireSame(MigrationFinanceSnapshot actual,string stage)
    {
        Equal(Contracts,actual.Contracts,"contract",stage);
        Equal(Acts,actual.Acts,"act",stage);
        Equal(Groups,actual.Groups,"KS3 group",stage);
    }

    private static void Equal<TKey,TValue>(IReadOnlyDictionary<TKey,TValue> expected,
        IReadOnlyDictionary<TKey,TValue> actual,string kind,string stage) where TKey:notnull
    {
        if(expected.Count!=actual.Count)
            throw new InvalidOperationException($"{stage}: {kind} count changed.");
        foreach(var (key,value) in expected)
            if(!actual.TryGetValue(key,out var next)||!EqualityComparer<TValue>.Default.Equals(value,next))
            {
                // Group numbers may contain customer text: log only the kind/stage,
                // not monetary values, names or document numbers.
                throw new InvalidOperationException($"{stage}: {kind} calculation or identity changed.");
            }
    }
}
