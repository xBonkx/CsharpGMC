using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlKpCopyCommandTests
{
    [Fact]
    public void OrdinaryForwardCopyJournalLookupReleasesOnlyTheMissingGuidRangeNotItsOperationLock()
    {
        var copy=Sample(doc=>doc with {Locked=false});
        Assert.True(copy.IsOrdinaryIndependentReceiptCopy);
        var ordinary=SqlWriteReceiptStore.LookupSql;
        var exact=SqlWriteReceiptStore.LookupSqlForExactCopy(copy,copy.Intent);
        Assert.Equal(ordinary,exact.Replace(" WITH (READCOMMITTEDLOCK)","",StringComparison.Ordinal));
        Assert.Contains("FROM dbo.gmc_write_operations WITH (READCOMMITTEDLOCK) WHERE operation_id=@operation;",exact);
        Assert.Contains("APPLOCK_MODE(N'public',@journalOperationResource,N'Transaction')",exact);
        Assert.DoesNotContain("READCOMMITTEDLOCK",ordinary);
        Assert.DoesNotContain("NOLOCK",exact);
        var other=Sample(doc=>doc with {Locked=false});
        Assert.Throws<ArgumentException>(()=>SqlWriteReceiptStore.LookupSqlForExactCopy(copy,other.Intent));
        var locked=Sample();
        Assert.Equal(ordinary,SqlWriteReceiptStore.LookupSqlForExactCopy(locked,locked.Intent));

        // Default lookup still binds the exact operation resource and unique key.
        using var bind=new SqlCommand();
        SqlWriteReceiptStore.BindLookup(bind,copy.Intent);
        Assert.Equal(ordinary,bind.CommandText);
        Assert.Equal(copy.Intent.OperationId,bind.Parameters["@operation"].Value);
        Assert.Equal(SqlWriteScopeKey.ForOperation(copy.Intent.OperationId).Resource,bind.Parameters["@journalOperationResource"].Value);
        Assert.Equal(SqlWriteReceiptCodec.MaxPayloadBytes,bind.Parameters["@maxReceiptBytes"].Value);
        // Every same-ID replay or fence must wait for the exact exclusive
        // operation resource; independent IDs share only the protocol lock.
        var prefix=copy.PrepareScope(copy.Intent).WithExecutorPrefix(copy.Intent.OperationId);
        SqlWriteScopePlan Fence(Guid op)=>new([
            new(SqlWriteScopeKey.ForOperation(op),SqlWriteLockMode.Exclusive),
            new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Shared)]);
        Assert.True(prefix.ConflictsWith(Fence(copy.Intent.OperationId)));
        Assert.False(prefix.ConflictsWith(Fence(other.Intent.OperationId)));

        var prep=File.ReadAllText(Path.Combine(CoreSources(),"SqlWritePreparation.cs"));
        Assert.True(prep.IndexOf("SqlWriteScopeLocks.AppendAcquisition(command, plan, prefixCount:",StringComparison.Ordinal) <
            prep.IndexOf("SqlWriteReceiptStore.AppendLookup(command, intent, kpCopy)",StringComparison.Ordinal));
        Assert.True(prep.IndexOf("SqlWriteReceiptStore.AppendLookup(command, intent, kpCopy)",StringComparison.Ordinal) <
            prep.IndexOf("SqlWriteScopeLocks.AppendRemainingAcquisition",StringComparison.Ordinal));
        var executor=File.ReadAllText(Path.Combine(CoreSources(),"SqlWriteExecutor.cs"));
        Assert.Contains("kpCopy is null ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable",executor);
    }
    [Fact]
    public void TheVariantRoutesThroughTheExistingCopierWithoutLegacyRevisionAndRechecksSourceAfterJournal()
    {
        var path = Path.Combine(CoreSources(), "SqlKpCopyCommand.cs");
        Assert.True(File.Exists(path), "There is no scoped variant writer for the existing copy core.");
        var source = File.ReadAllText(path);
        Assert.Contains("SqlServerWorkspace.CopyContractInTransaction", source);
        Assert.Contains("SqlEmptyKpCreateCommand.Read(", source);
        Assert.Contains("SqlEmptyKpCreateCommand.RequireSelectedCompany(", source);
        Assert.Contains("verifiedOrder: nextOrder, beforeStructure: () =>", source);
        Assert.Contains("c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_rest=0 AND c.stage_sum IS NULL",source);
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)",source);
        var shared = File.ReadAllText(Path.Combine(CoreSources(), "SqlServerWorkspace.cs"))
            .Split("internal static long CopyContractInTransaction(")[1];
        Assert.True(shared.IndexOf("beforeStructure?.Invoke();", StringComparison.Ordinal) <
            shared.IndexOf("CopyStructure(conn, tx, sourceId, id)", StringComparison.Ordinal));
        var record = source.IndexOf("SqlWriteReceiptStore.RecordKpCopy(", StringComparison.Ordinal);
        var terminalCheck = source.IndexOf("SqlKpCopySourceSnapshot.RequireUnchanged(", record + 1, StringComparison.Ordinal);
        Assert.True(record >= 0 && terminalCheck > record);
        Assert.DoesNotContain("BumpRevision", source);
        Assert.DoesNotContain("CheckRevision", source);
        Assert.DoesNotContain("SqlServerWorkspace.CopyContract(", source);
    }

    [Fact]
    public void CopyTerminalAndMapReadersRequireTheSameStaticExactGeneratedIdentitySlot()
    {
        var source=File.ReadAllText(Path.Combine(CoreSources(),"SqlKpCopyCommand.cs"));
        var map=File.ReadAllText(Path.Combine(CoreSources(),"SqlKpCopyReceiptMap.cs"));
        var required="SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), payload.Length, default)";
        var journal=source.IndexOf("SqlWriteReceiptStore.RecordKpCopy(conn, tx, this, receipt)",StringComparison.Ordinal);
        var terminal=source.IndexOf(required,StringComparison.Ordinal);
        var graph=source.IndexOf(".CaptureWithProof(conn,tx,basis.ObjectId,basis.SourceId,id,maps).Encode(Intent, FixtureNonce)",StringComparison.Ordinal);
        Assert.Contains("!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default)",source);
        Assert.True(journal>=0&&journal<terminal&&terminal<graph);
        Assert.Contains("!payload.AsSpan().SequenceEqual("+required+")",source);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(",source);
        var slot=map.IndexOf("!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token)",StringComparison.Ordinal);
        var size=map.IndexOf("if (length is not long bytes || bytes is < FixedBytes or > MaxBytes) throw Invalid();",StringComparison.Ordinal);
        var exact=map.IndexOf("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), (int)bytes, token) ?? throw Invalid()",StringComparison.Ordinal);
        Assert.True(slot>=0&&slot<size&&size<exact);
        Assert.Contains("operation_id=@operation AND client_session_id=@session",map[slot..exact]);
        Assert.Contains("request_hash=@hash AND receipt_version=1 AND outcome=1",map[slot..exact]);
        Assert.DoesNotContain("SqlWriteGeneratedIds.ReadPayload(",map);
        var sql=SqlWriteGeneratedIds.ReadRequiredPayloadSql;
        Assert.StartsWith(SqlWriteGeneratedIds.RequireFixtureColumnSql,sql);
        Assert.Contains("DATALENGTH(generated_identity)=@length",sql);
        Assert.Contains("operation_id=@op AND client_session_id=@owner",sql);
        Assert.Contains("request_hash=@fingerprint AND receipt_version=1 AND outcome=1",sql);
        Assert.DoesNotContain("sp_executesql",sql);
    }

    [Fact]
    public void TheOptionalKindCannotBeCreatedByTheGenericInstallerAndKeepsExistingManifests()
    {
        Assert.DoesNotContain(SqlKpCopyCommand.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlKpCopyCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        using var bind = new SqlCommand();
        var sql = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(bind);
        // Existing manifests remain accepted without the opt-in kind installed.
        Assert.Equal(44, bind.Parameters["@manifestKindCount"].Value);
        if (SqlWriteProtocolAdmission.IsFixture32Kind(SqlKpCopyCommand.FixtureKind))
        {
            Assert.Equal(SqlKpCopyCommand.FixtureKind, bind.Parameters["@manifestKpCopyKind"].Value);
            Assert.Contains("DATALENGTH(@manifestKpCopyKind)", sql);
            Assert.Contains("CONVERT(varbinary(128),@manifestKpCopyKind)", sql);
        }
    }

    [Fact]
    public void ExecutorRejectsCopyWithoutTheExactOptionalAdapterBeforeOpeningSql()
    {
        var command = Sample();
        Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Prepare(command.Intent, new GenericCopy()));
        if (!SqlWriteProtocolAdmission.IsFixture32Kind(command.Kind))
            Assert.Throws<ArgumentException>(() => SqlWriteExecutor.Prepare(command.Intent, command));
        else
            Assert.Equal(command.FixtureNonce, SqlWriteExecutor.Prepare(command.Intent, command).FixtureNonce);
    }

    [Fact]
    public void DirectExecutionRejectsAFalseTypedCopyBeforeParsingAnyTarget()
    {
        var command = Sample();
        var domain = command.PrepareScope(command.Intent);
        var plan = domain.WithExecutorPrefix(command.Intent.OperationId);
        var wrongType = new SqlWritePreparedCommand(command.Intent, new GenericCopy(), domain, plan, command.FixtureNonce);
        var wrongPlan = new SqlWritePreparedCommand(command.Intent, command, domain, domain, command.FixtureNonce);
        var wrongNonce = new SqlWritePreparedCommand(command.Intent, command, domain, plan, Guid.NewGuid().ToString("N"));
        foreach (var invalid in new[] { wrongType, wrongPlan, wrongNonce })
        {
            // The deliberately unparseable value makes network access impossible.
            var error = Assert.Throws<InvalidOperationException>(() =>
                SqlWriteExecutor.ExecutePrepared("not a connection string", invalid));
            Assert.Contains("exact KP copy execution", error.Message);
        }
    }

    private sealed class GenericCopy : ISqlWriteAdapter
    {
        public string Kind => SqlKpCopyCommand.FixtureKind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => throw new InvalidOperationException("Generic copy scope must never be reached.");
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => throw new NotSupportedException();
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => throw new NotSupportedException();
    }

    [Fact]
    public void PrepareBindsTheExactCopyOwnerAndReusesDestinationMembershipWithoutDeclaringSourceWrites()
    {
        var command = Sample();
        var domain = command.PrepareScope(command.Intent);
        var plan = domain.WithExecutorPrefix(command.Intent.OperationId);
        Assert.True(command.OwnsExecutionPlan(plan));
        Assert.False(command.OwnsExecutionPlan(domain));
        var scope = domain.Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Object, 9, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive), scope);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, 77, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared), scope);
        Assert.Single(scope.Where(s => s.Mode == SqlWriteLockMode.Exclusive));
        Assert.Throws<InvalidOperationException>(() => command.Apply(null!, null!, command.Intent));
        var executor = File.ReadAllText(Path.Combine(CoreSources(), "SqlWriteExecutor.cs"));
        Assert.Contains("kpCopy is null ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable", executor);
        Assert.Contains("if (kpCopy is not null && (reconciling || !kpCopy.OwnsIntent(intent)", executor);
        var store = File.ReadAllText(Path.Combine(CoreSources(), "SqlWriteReceiptStore.cs"));
        Assert.Contains("Validate(connection, transaction, intent);", store);
        Assert.Contains("Validate(connection, transaction, kpCopy.Intent, kpCopy);", store);
    }

    [Fact]
    public void TypedGeneratedMapSurvivesReconciliationWithoutAliasingOtherEntityIds()
    {
        var command = Sample();
        var map = new SqlKpCopyReceiptMap(77, 78, [new(4, 9), new(1, 8)], [new(1, 8), new(5, 9)]);
        var encoded = map.Encode(command.Intent, command.FixtureNonce);
        var decoded = SqlKpCopyReceiptMap.Decode(encoded, command.Intent, command.FixtureNonce, 77);
        Assert.Equal(78L, decoded.TargetId);
        Assert.Equal(map.Sections, decoded.Sections.ToArray());
        Assert.Equal(map.Positions, decoded.Positions.ToArray());
        Assert.Throws<InvalidDataException>(() => SqlKpCopyReceiptMap.Decode(encoded, command.Intent, command.FixtureNonce, 76));
        Assert.Throws<InvalidDataException>(() => SqlKpCopyReceiptMap.Decode(encoded, Sample().Intent, command.FixtureNonce, 77));
        Assert.Throws<InvalidDataException>(() =>
            SqlKpCopyReceiptMap.Decode(encoded, command.Intent, Guid.NewGuid().ToString("N"), 77));
        Assert.Throws<InvalidDataException>(() => SqlKpCopyReceiptMap.Decode([.. encoded, 0], command.Intent, command.FixtureNonce, 77));
        Assert.Throws<InvalidDataException>(() => new SqlKpCopyReceiptMap(77, 78, [new(2, 4), new(4, 6)], []));
    }

    [Theory]
    [InlineData(2, "")]
    [InlineData(0, " ")]
    [InlineData(0, "A-1")]
    public void SourceRejectsNativeStageNumberOrNonblankAnnex(int stageNumber, string annex)
    {
        Assert.Throws<SqlWriteDependencyException>(() => Sample(doc => doc with
            { StageNo = stageNumber, LegalIdentity = doc.LegalIdentity! with { AnnexNumber = annex } }));
    }

    [Fact]
    public void TargetUsesOneNativeIdentityGuardBeforeCommitAndBeforePublication()
    {
        var code = File.ReadAllText(Path.Combine(CoreSources(), "SqlKpCopyCommand.cs"));
        Assert.Contains("if (!HasExpectedTarget(conn, tx, basis.ObjectId, id, beforeCommit: true, default, desired)", code);
        Assert.Contains("if (!HasExpectedTarget(conn, tx, basis.ObjectId, id, beforeCommit: false, token, desired))", code);
        var guard = code.Split("private static bool HasExpectedTarget(")[1].Split("private static bool IsStandalone")[0];
        Assert.Contains("c.stage_no IS NULL", guard);
        Assert.Contains("@agreement IS NULL AND c.kind", guard);
        Assert.Contains("c.agreement_id IS NULL AND (c.annex_number IS NULL", guard);
        Assert.Contains("c.base_contract_id IS NULL AND c.locked=0", guard);
        Assert.Contains("FROM dbo.agreement_migration_links ml WITH (FORCESEEK) WHERE ml.document_id=c.id", guard);
        Assert.Contains("c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0", guard);
        Assert.Contains("DATALENGTH(c.kp_phase)=DATALENGTH(N'volumes')", guard);
        Assert.Contains("SqlServerWorkspace.KpArchiveExistsInSnapshotSql", guard);
        Assert.DoesNotContain("dbo.positions", guard);
        Assert.Contains("c.kind=N'main' AND c.agreement_id=@agreement AND c.company_id=@company", guard);
        Assert.Contains("a.id=@agreement AND a.object_id=o.id AND a.company_id=@company AND a.archived=0", guard);
        var reset = guard.Split("(beforeCommit ? \" AND c.declared_material")[1].Split(" : \"\"")[0];
        Assert.Contains("c.declared_total IS NULL AND c.pnr_cost IS NULL", reset);
        Assert.Contains("c.consumables_cost IS NULL AND c.other_cost IS NULL AND c.reserve_cost IS NULL", reset);
        Assert.Contains("WHERE d.base_contract_id=c.id", reset);
        Assert.Contains("WHERE d.stage_of=c.id", reset);
        Assert.DoesNotContain("c.transport_cost IS NULL", guard);
    }

    [Fact]
    public void CompanyBearingSourceAndExplicitDirectoryVatStayDistinct()
    {
        SqlServerWorkspace.NativeCompany FromDirectory(long id,string name,double? vat) =>
            new(new(id,name,0m),vat);
        var directory = new[] { FromDirectory(12,"Источник",20d), FromDirectory(34,"Другая организация",22d) };
        SqlWriteValue Proof(SqlKpCopyCommand command) => command.Intent.Expectations
            .Single(e=>e.Target.Field=="kp_copy_destination").Expected;

        var inherited = Sample(sourceCompany:12);
        Assert.NotEqual(Proof(inherited),Proof(Sample(sourceCompany:34)));
        // No requested choice inherits the source company and its historical VAT.
        // An explicit choice, even the same company, is witnessed at current directory VAT.
        var explicitSame = Sample(sourceCompany:12,selectedCompany:12,directory:directory);
        var explicitOther = Sample(sourceCompany:12,selectedCompany:34,directory:directory);
        Assert.NotEqual(Proof(inherited),Proof(explicitSame));
        Assert.NotEqual(Proof(explicitSame),Proof(explicitOther));
        Assert.NotEqual(Proof(explicitOther),Proof(Sample(sourceCompany:12,selectedCompany:34,
            directory:[directory[0],FromDirectory(34,"Другая организация",double.BitIncrement(22d))])));
        Assert.NotEqual(Proof(explicitOther),Proof(Sample(sourceCompany:12,selectedCompany:34,
            directory:[directory[0],FromDirectory(34,"Другая организация ",22d)])));
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(sourceCompany:12,selectedCompany:34,directory:[directory[0]]));
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(sourceCompany:12,selectedCompany:34,
            directory:[FromDirectory(34,"Другая организация",null)]));
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(doc=>doc with { CompanyId=34 },sourceCompany:12));

        var core = File.ReadAllText(Path.Combine(CoreSources(),"SqlServerWorkspace.cs"));
        Assert.Contains("v.CompanyId ?? src.CompanyId",core);
        Assert.Contains("? rate : src.VatRate",core);
        Assert.Contains("!MatchesScopedCopyVat(actual.GetValue(9), vat)",core);
        Assert.True(SqlServerWorkspace.MatchesScopedCopyVat(22d,22d));
        Assert.False(SqlServerWorkspace.MatchesScopedCopyVat(double.BitIncrement(22d),22d));
        Assert.False(SqlServerWorkspace.MatchesScopedCopyVat(22m,22d));
        Assert.False(SqlServerWorkspace.MatchesScopedCopyVat(DBNull.Value,0d));
        Assert.False(SqlServerWorkspace.MatchesScopedCopyVat(BitConverter.Int64BitsToDouble(long.MinValue),0d));
        var route = File.ReadAllText(Path.Combine(CoreSources(),"SqlKpCopyCommand.cs"));
        Assert.Contains("var companyId = desired.CompanyId ?? basis.SourceCompanyId;",route);
        Assert.Contains("new(id, nextOrder, companyId)",route);
        Assert.Contains("SqlEmptyKpCreateCommand.RequireSelectedCompany(conn, tx, selectedCompany)",route);
    }

    [Theory]
    [InlineData("dns")]
    [InlineData("r4")]
    public void CopyPreservesTheExactTaggedFolderAndDoesNotUseItsFormAsADocumentDefault(string tag)
    {
        SqlWriteValue Proof(SqlKpCopyCommand command) => command.Intent.Expectations
            .Single(e => e.Target.Field == "kp_copy_destination").Expected;
        Assert.NotEqual(Proof(Sample()), Proof(Sample(destinationForm: tag)));
        Assert.NotEqual(Proof(Sample(destinationForm: tag)), Proof(Sample(destinationForm: tag.ToUpperInvariant())));

        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 5, 1, 12);
        var folder = new SqlEmptyKpCreateCommand.Basis(9, "Object", tag, [new(77, 1, null)], [], cursor);
        Assert.True(SqlEmptyKpCreateCommand.MatchesMembership(folder, folder with
            { Members = [new(77, 1, null), new(78, 2, null)] }, new(78, 2, null)));
        Assert.False(SqlEmptyKpCreateCommand.MatchesMembership(folder, folder with
            { Form = tag.ToUpperInvariant(), Members = [new(77, 1, null), new(78, 2, null)] }, new(78, 2, null)));

        var recipe = File.ReadAllText(Path.Combine(CoreSources(), "SqlKpCopyCommand.cs"));
        Assert.Equal(2, recipe.Split("allowTaggedFolder: true", StringSplitOptions.None).Length - 1);
        var membership = File.ReadAllText(Path.Combine(CoreSources(), "SqlEmptyKpCreateCommand.cs"));
        Assert.Contains("bool allowTaggedFolder = false", membership);
        Assert.Contains("original.Form is not (null or \"\")", membership);
        var shared = File.ReadAllText(Path.Combine(CoreSources(), "SqlServerWorkspace.cs"));
        Assert.Contains("insert.Parameters.Add(\"@form\", SqlDbType.NVarChar, 32).Value = src.Form;", shared);
    }

    [Fact]
    public void RemainderRequiresTheDisplayedParentAndKeepsItsAllocationReadOnly()
    {
        static DocRow Rest(DocRow doc) => doc with { StageOf = 12, StageRest = true, StageNo = 2 };
        var command = Sample(Rest, fullId: 12);
        var scope = command.PrepareScope(command.Intent).Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, 12, SqlWriteScopeRole.Aggregate),
            SqlWriteLockMode.Shared), scope);
        Assert.Single(scope.Where(s => s.Mode == SqlWriteLockMode.Exclusive));
        Assert.Throws<SqlWriteDependencyException>(() => Sample(Rest));
        Assert.Throws<SqlWriteDependencyException>(() => Sample(Rest, fullId: 13));
        Assert.Throws<SqlWriteDependencyException>(() => Sample(doc => Rest(doc) with { Locked = false }, fullId: 12));
        Assert.Throws<SqlWriteDependencyException>(() => Sample(doc => Rest(doc) with { StageRest = false }, fullId: 12));
        Assert.Throws<SqlWriteDependencyException>(() => Sample(doc => Rest(doc) with { StageOf = 77 }, fullId: 77));
    }

    [Fact]
    public void RegularStageSingleCopyPinsParentWithoutOwningItsDistributionOrChangingTheTargetKind()
    {
        static DocRow Stage(DocRow doc)=>doc with {StageOf=12,StageNo=2,StageRest=false,Locked=false};
        var command=Sample(Stage,fullId:12,regularStage:true);
        var scope=command.PrepareScope(command.Intent).Requests;
        foreach(var role in new[]{SqlWriteScopeRole.Aggregate,SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership})
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,12,role),SqlWriteLockMode.Shared),scope);
        Assert.Single(scope.Where(s=>s.Mode==SqlWriteLockMode.Exclusive));
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(Stage,fullId:12));
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(Stage,regularStage:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(Stage,fullId:13,regularStage:true));
        var signed=Sample(doc=>Stage(doc) with {Locked=true},fullId:12,regularStage:true);
        Assert.Equal(scope,signed.PrepareScope(signed.Intent).Requests);
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(doc=>Stage(doc) with {StageRest=true},fullId:12,regularStage:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(doc=>Stage(doc) with {StageNo=0},fullId:12,regularStage:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Sample(doc=>Stage(doc) with {StageOf=77},fullId:77,regularStage:true));
    }

    [Fact]
    public void LinkedAppendixAndEitherDsCannotBeCopiedAsAnIndependentKp()
    {
        foreach (var locked in new[] { false, true })
        foreach (var shape in new (string Kind, int? Base, string Number)[]
            { ("main", null, "A-01"), ("dop", 42, "DS-1"), ("dop", 42, "DS-2"), ("kp", 42, "") })
        {
            Assert.Throws<SqlWriteDependencyException>(() => Sample(d => d with
                { Kind = shape.Kind, Locked = locked, BaseContractId = shape.Base,
                  LegalIdentity = d.LegalIdentity! with { AgreementId = 12L, AnnexNumber = shape.Number } }));
        }
        Assert.Throws<SqlWriteDependencyException>(() => Sample(d => d with { ObjectId = 99 }));
    }

    private static SqlKpCopyCommand Sample(Func<DocRow, DocRow>? shape = null, long? sourceCompany = null,
        long? selectedCompany = null, IReadOnlyList<SqlServerWorkspace.NativeCompany>? directory = null, string? destinationForm = "", int? fullId = null,bool regularStage=false)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 5, 1, 12);
        var source = new SqlKpCopySourceSnapshot.Evidence(nonce, 9, 77, cursor, "source-proof", fullId,regularStage);
        var destination = new SqlEmptyKpCreateCommand.Basis(9, "Object", destinationForm, [new(77, 1, sourceCompany)], directory ?? [], cursor);
        var doc = new DocRow(77, 9, "kp", "КП", "Источник", "Источник", "", "", true, 0m, 0m, 0m, 0)
            { CompanyId = sourceCompany, LegalIdentity = new(null, false, "", "", null, "") };
        var contract = new SqlServerWorkspace.NewContractData("kp", "8", "19.12.2026", "Вариант", selectedCompany, null);
        return new(nonce, new(source, destination, shape?.Invoke(doc) ?? doc), contract, Guid.NewGuid(), Guid.NewGuid());
    }

    private static string CoreSources()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
    }
}
