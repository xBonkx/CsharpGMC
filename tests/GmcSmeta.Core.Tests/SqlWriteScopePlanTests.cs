using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteScopePlanTests
{
    private static SqlWriteScopeRequest Parent(SqlWriteLockMode mode = SqlWriteLockMode.Shared) =>
        new(new(SqlWriteEntity.Contract, 1, SqlWriteScopeRole.Structure), mode);
    private static SqlWriteScopeRequest Field(long row, string field = "note") =>
        new(new(SqlWriteEntity.Position, row, SqlWriteScopeRole.Field, field), SqlWriteLockMode.Exclusive);

    [Fact]
    public void SharedParentDoesNotSerializeDifferentRowsOrFields()
    {
        var first = new SqlWriteScopePlan([Parent(), Field(1)]);
        var otherRow = new SqlWriteScopePlan([Parent(), Field(2)]);
        var otherField = new SqlWriteScopePlan([Parent(), Field(1, "purchase_price")]);
        Assert.False(first.ConflictsWith(otherRow));
        Assert.False(first.ConflictsWith(otherField));
        Assert.False(otherField.ConflictsWith(first));
    }

    [Fact]
    public void SameFieldAndRealStructuralOverlapConflict()
    {
        var first = new SqlWriteScopePlan([Parent(), Field(1)]);
        Assert.True(first.ConflictsWith(new([Parent(), Field(1, "NOTE")])));
        Assert.True(first.ConflictsWith(new([Parent(SqlWriteLockMode.Exclusive)])));
    }

    [Fact]
    public void LockOrderAndStrongestModeAreIndependentOfInputOrder()
    {
        var inputs = new[] { Field(2), Parent(), Field(1), Parent(SqlWriteLockMode.Exclusive) };
        var first = new SqlWriteScopePlan(inputs);
        var reversed = new SqlWriteScopePlan(inputs.Reverse());
        Assert.Equal(first.Requests, reversed.Requests);
        Assert.Equal(3, first.Requests.Count);
        Assert.Equal(SqlWriteLockMode.Exclusive, first.Requests.Single(r => r.Key == Parent().Key).Mode);
        Assert.True(first.Requests.Select(r => r.Key.Resource).SequenceEqual(first.Requests.Select(r => r.Key.Resource).Order(StringComparer.Ordinal)));
        inputs[0] = Field(999);
        Assert.DoesNotContain(first.Requests, r => r.Key == Field(999).Key);
        Assert.Throws<NotSupportedException>(() => ((IList<SqlWriteScopeRequest>)first.Requests).Clear());

        // Every entity/role uses the same canonical ordering, including
        // cross-document groups. The reserved journal/protocol prefix must
        // always precede the complete domain regardless of caller order.
        var operation = new SqlWriteScopeRequest(SqlWriteScopeKey.ForOperation(Guid.NewGuid()), SqlWriteLockMode.Exclusive);
        var protocol = new SqlWriteScopeRequest(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared);
        var mixed = (from entity in Enum.GetValues<SqlWriteEntity>()
                     from role in Enum.GetValues<SqlWriteScopeRole>()
                     select new SqlWriteScopeRequest(SqlWriteTarget.UsesGuid(entity)
                         ? new SqlWriteScopeKey(entity, Guid.Parse("01020304-0506-0708-090a-0b0c0d0e0f10"), role,
                             role == SqlWriteScopeRole.Field ? "note" : null)
                         : new SqlWriteScopeKey(entity, 17, role,
                             role == SqlWriteScopeRole.Field ? "note" : null), SqlWriteLockMode.Shared))
            .Append(operation).Append(protocol).ToArray();
        var canonical = new SqlWriteScopePlan(mixed);
        Assert.Equal(operation, canonical.Requests[0]);
        Assert.Equal(protocol, canonical.Requests[1]);
        Assert.Equal(mixed.Length, canonical.Requests.Count);
        Assert.Equal(canonical.Requests, new SqlWriteScopePlan(mixed.Reverse()).Requests);
        Assert.Equal(canonical.Requests, new SqlWriteScopePlan(mixed.Skip(11).Concat(mixed.Take(11))).Requests);
    }

    [Fact]
    public void IncompleteOrMalformedScopeIsNotSilentlyAccepted()
    {
        Assert.Throws<ArgumentException>(() => new SqlWriteScopePlan([]));
        Assert.Throws<ArgumentException>(() => new SqlWriteScopePlan([new(Parent().Key, (SqlWriteLockMode)999)]));
        Assert.Throws<ArgumentException>(() => new SqlWriteScopeKey(SqlWriteEntity.Position, 1, SqlWriteScopeRole.Field));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlWriteScopeKey(SqlWriteEntity.Position, 0, SqlWriteScopeRole.State));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlWriteScopeKey(SqlWriteEntity.Position, 1, (SqlWriteScopeRole)999));
    }
    [Fact]
    public void LockBindingUsesOneParameterPerScopeAndClosedModeLiterals()
    {
        var plan = new SqlWriteScopePlan([Parent(), Field(1)]);
        using var command = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(command, plan, 123);
        Assert.Equal(3, command.Parameters.Count);
        Assert.Equal(123, command.Parameters["@timeout"].Value);
        Assert.Equal(plan.Requests[0].Key.Resource, command.Parameters["@resource0"].Value);
        Assert.Equal(plan.Requests[1].Key.Resource, command.Parameters["@resource1"].Value);
        Assert.Contains("@Resource=@resource0,@LockMode=N'Shared'", command.CommandText);
        Assert.Contains("@Resource=@resource1,@LockMode=N'Exclusive'", command.CommandText);
        Assert.DoesNotContain(plan.Requests[0].Key.Resource, command.CommandText);
        Assert.DoesNotContain(plan.Requests[1].Key.Resource, command.CommandText);
        Assert.DoesNotContain("\\n", command.CommandText);
        Assert.EndsWith("SELECT 0 AS gmc_scope_code,-1 AS gmc_scope_index;", command.CommandText);

        using var split = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(split, plan, 123, prefixCount: 1);
        Assert.Equal(2, split.Parameters.Count);
        split.CommandText += "SELECT 1; IF @@ROWCOUNT=0 BEGIN ";
        SqlWriteScopeLocks.AppendRemainingAcquisition(split, plan, 1);
        split.CommandText += " END;";
        Assert.Equal(3, split.Parameters.Count);
        Assert.Equal(plan.Requests[1].Key.Resource, split.Parameters["@resource1"].Value);
        Assert.True(split.CommandText.IndexOf("IF @@ROWCOUNT=0", StringComparison.Ordinal) <
            split.CommandText.IndexOf("@Resource=@resource1", StringComparison.Ordinal));
    }

    [Fact]
    public void SplitLockBindingRejectsDifferentPrefixKeyOrModeAndDuplicateSuffix()
    {
        var original = new SqlWriteScopePlan([Parent(), Field(1)]);
        var modeChanged = new SqlWriteScopePlan([Parent() with { Mode = SqlWriteLockMode.Exclusive }, Field(1)]);
        using var cmd = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(cmd, original, 123, prefixCount: 1);
        // The real preparation appends a journal lookup and unrelated
        // typed parameters before the branch that takes domain locks.
        cmd.Parameters.Add("@operation", System.Data.SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
        cmd.CommandText += "SELECT @operation; IF @@ROWCOUNT=0 BEGIN ";
        var before = cmd.CommandText;
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, modeChanged, 1));
        Assert.Equal(before, cmd.CommandText);
        var timeout = cmd.Parameters["@timeout"];
        foreach (var value in new object[] { -1, 15001, "123", DBNull.Value })
        {
            timeout.Value = value;
            Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
            Assert.Equal(before, cmd.CommandText);
            Assert.Equal(3, cmd.Parameters.Count);
        }
        timeout.Value = 123;
        timeout.Direction = System.Data.ParameterDirection.InputOutput;
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
        timeout.Direction = System.Data.ParameterDirection.Input;
        timeout.SqlDbType = System.Data.SqlDbType.BigInt;
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
        timeout.SqlDbType = System.Data.SqlDbType.Int;
        var prefix = cmd.Parameters["@resource0"];
        prefix.Direction = System.Data.ParameterDirection.InputOutput;
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
        prefix.Direction = System.Data.ParameterDirection.Input;
        var alias = cmd.Parameters.Add("TIMEOUT", System.Data.SqlDbType.Int);
        alias.Value = 123;
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
        cmd.Parameters.Remove(alias);
        Assert.Equal(before, cmd.CommandText);
        Assert.Equal(3, cmd.Parameters.Count);
        var key = cmd.Parameters["@resource0"].Value;
        cmd.Parameters["@resource0"].Value = "different-operation";
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
        Assert.Equal(before, cmd.CommandText);
        Assert.Equal(3, cmd.Parameters.Count);
        cmd.Parameters["@resource0"].Value = key;
        SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1);
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, original, 1));
        Assert.Equal(4, cmd.Parameters.Count);
        var completed = cmd.CommandText;
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.BindAcquisition(cmd, original, 123));
        Assert.Equal(completed, cmd.CommandText);
        Assert.Equal(4, cmd.Parameters.Count);
        Assert.Equal(original.Requests[1].Key.Resource, cmd.Parameters["@resource1"].Value);
        // Even a preexisting unprefixed/case-variant parameter reserves the
        // same SQL name; a failed initial bind must leave the command intact.
        foreach (var name in new[] { "timeout", "@TIMEOUT", "RESOURCE0", "@ResourceBatch" })
        {
            using var ambiguous = new Microsoft.Data.SqlClient.SqlCommand("SELECT 1;");
            ambiguous.Parameters.Add(name, System.Data.SqlDbType.Int).Value = 0;
            Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.BindAcquisition(ambiguous, original, 123));
            Assert.Equal("SELECT 1;", ambiguous.CommandText);
            Assert.Single(ambiguous.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>());
        }
        Assert.True(cmd.CommandText.IndexOf("IF @@ROWCOUNT=0", StringComparison.Ordinal) <
            cmd.CommandText.IndexOf("@Resource=@resource1", StringComparison.Ordinal));
    }

    [Fact]
    public void RealJournalBindingDoesNotOccupyReservedScopeParameterNamespace()
    {
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "cell",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))],
            protocolEpoch: Guid.NewGuid());
        var plan = new SqlWriteScopePlan([Parent(), Field(1),
            new(SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive),
            new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared)]);
        using var cmd = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(cmd, plan, 123, prefixCount: 2);
        SqlWriteReceiptStore.BindLookup(cmd, intent);
        Assert.Equal(cmd.Parameters["@resource0"].Value, cmd.Parameters["@journalOperationResource"].Value);
        cmd.CommandText += "IF @@ROWCOUNT=0 BEGIN ";
        SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, plan, 2);
        SqlWriteProtocolAdmission.AppendEnter(cmd, intent);
        cmd.CommandText += " END; SELECT 1 AS preparation_completed;";
        Assert.Equal(4, cmd.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>()
            .Count(p => p.ParameterName.StartsWith("@resource", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("APPLOCK_MODE(N'public',@journalOperationResource,N'Transaction')", cmd.CommandText);
        Assert.True(cmd.CommandText.IndexOf("FROM dbo.gmc_write_operations WHERE operation_id=@operation;", StringComparison.Ordinal) <
            cmd.CommandText.IndexOf("IF @@ROWCOUNT=0 BEGIN", StringComparison.Ordinal));
        Assert.True(cmd.CommandText.IndexOf("IF @@ROWCOUNT=0 BEGIN", StringComparison.Ordinal) <
            cmd.CommandText.IndexOf("@Resource=@resource2", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, plan, 2));
    }

    [Fact]
    public void AcquisitionResultMustMatchExactPhaseAndOneTypedRow()
    {
        using var rows = new System.Data.DataTable();
        rows.Columns.Add("gmc_scope_code", typeof(int));
        rows.Columns.Add("gmc_scope_index", typeof(int));
        using (var empty = rows.CreateDataReader())
            Assert.Throws<InvalidDataException>(() => SqlWriteScopeLocks.ReadAcquisition(empty, 2, 2));
        foreach (var (code, index) in new[] { (0, 0), (1, -1), (-1, 0), (-1, 4), (-999, -1) })
        {
            rows.Clear();
            rows.Rows.Add(code, index);
            using var invalid = rows.CreateDataReader();
            Assert.Throws<InvalidDataException>(() => SqlWriteScopeLocks.ReadAcquisition(invalid, 2, 2));
        }
        foreach (var (code, index) in new[] { (-1, 2), (-2, 3), (-3, 2), (-999, 3) })
        {
            rows.Clear();
            rows.Rows.Add(code, index);
            using var failed = rows.CreateDataReader();
            var error = Assert.Throws<SqlWriteScopeLockException>(() => SqlWriteScopeLocks.ReadAcquisition(failed, 2, 2));
            Assert.Equal(code, error.ReturnCode);
            Assert.Equal(index, error.FailedIndex);
        }
        rows.Clear();
        rows.Rows.Add(0, -1);
        using (var success = rows.CreateDataReader())
            SqlWriteScopeLocks.ReadAcquisition(success, 2, 2);
        rows.Rows.Add(0, -1);
        using (var duplicate = rows.CreateDataReader())
            Assert.Throws<InvalidDataException>(() => SqlWriteScopeLocks.ReadAcquisition(duplicate, 2, 2));
        rows.Clear();
        rows.Rows.Add(DBNull.Value, -1);
        using (var missing = rows.CreateDataReader())
            Assert.Throws<InvalidDataException>(() => SqlWriteScopeLocks.ReadAcquisition(missing, 2, 2));
        rows.Clear();
        rows.Rows.Add(0, -1);
        rows.Columns[0].ColumnName = "unrelated";
        using var unrelated = rows.CreateDataReader();
        Assert.Throws<InvalidDataException>(() => SqlWriteScopeLocks.ReadAcquisition(unrelated, 2, 2));
    }

    [Fact]
    public void FinancialJsonRangeHasExactCanonicalOrdinalsResourcesModesAndSameAcquisition()
    {
        var plan=new SqlWriteScopePlan(Enumerable.Range(1,1000).Reverse().Select(i=>Field(i)));
        using var xml=new Microsoft.Data.SqlClient.SqlCommand();using var json=new Microsoft.Data.SqlClient.SqlCommand();
        var old=SqlWriteScopeBatch.Bind(xml,plan,2,999);var next=SqlWriteScopeBatch.BindJson(json,plan,2,999);
        Assert.Equal(old[old.IndexOf("IF (SELECT COUNT(*)",StringComparison.Ordinal)..],next[next.IndexOf("IF (SELECT COUNT(*)",StringComparison.Ordinal)..]);
        Assert.Equal(System.Data.SqlDbType.NVarChar,json.Parameters["@resourceBatch"].SqlDbType);
        using var payload=System.Text.Json.JsonDocument.Parse((string)json.Parameters["@resourceBatch"].Value);
        Assert.Equal(997,payload.RootElement.GetArrayLength());
        for(int i=2;i<999;i++)
        {
            var row=payload.RootElement[i-2];Assert.Equal(i,row.GetProperty("i").GetInt32());
            Assert.Equal(plan.Requests[i].Key.Resource,row.GetProperty("r").GetString());
            Assert.Equal(plan.Requests[i].Mode==SqlWriteLockMode.Shared?0:1,row.GetProperty("m").GetInt32());
        }
        Assert.Contains("OPENJSON(@resourceBatch)",next);
        Assert.Throws<ArgumentException>(()=>SqlWriteScopeBatch.BindJson(json,plan,2,999));
    }

    [Fact]
    public void LockBindingPreservesBudgetAndOrderAtMaximumPlan()
    {
        var plan = new SqlWriteScopePlan(Enumerable.Range(1, 1000).Reverse().Select(i => Field(i)));
        using var command = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(command, plan, 0);
        Assert.Equal(4, command.Parameters.Count);
        Assert.Equal(System.Data.SqlDbType.Xml, command.Parameters["@resourceBatch"].SqlDbType);
        var rows=System.Xml.Linq.XElement.Parse((string)command.Parameters["@resourceBatch"].Value).Elements("lock").ToArray();
        Assert.Equal(1000,rows.Length);
        Assert.Equal(plan.Requests[999].Key.Resource,(string?)rows[999].Attribute("r"));
        Assert.Equal(999,(int?)rows[999].Attribute("i"));
        Assert.Throws<SqlWriteDependencyException>(() => SqlWriteScopeLocks.BindAcquisition(
            command, new SqlWriteScopePlan(Enumerable.Range(1, 1001).Select(i => Field(i))), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlWriteScopeLocks.BindAcquisition(command, plan, 15001));
    }

    [Fact]
    public void ScopeNormalizationStopsAtFirstExcessUniqueKeyButStillMergesDuplicates()
    {
        var limit = SqlWriteScopeLocks.MaxRequests;
        var visited = 0;
        IEnumerable<SqlWriteScopeRequest> Excess()
        {
            for (var index = 1; index <= limit + 1; index++)
            {
                visited++;
                yield return Field(index);
            }
            throw new InvalidOperationException("Oversized source was drained.");
        }
        Assert.Throws<SqlWriteDependencyException>(() => new SqlWriteScopePlan(Excess()));
        Assert.Equal(limit + 1, visited);
        var full = Enumerable.Range(1, limit).Select(i => Field(i) with { Mode = SqlWriteLockMode.Shared });
        var plan = new SqlWriteScopePlan(full.Concat(Enumerable.Repeat(Field(limit), limit + 1)));
        Assert.Equal(limit, plan.Requests.Count);
        Assert.True(plan.TryGetMode(Field(limit).Key, out var mode));
        Assert.Equal(SqlWriteLockMode.Exclusive, mode);
    }

    [Fact]
    public void ExpandedPaletteScopesRetainEveryExactKeyWithoutChangingOrdinaryBudget()
    {
        var requests = Enumerable.Range(1, 1500).Select(i => Field(i, "cost_color")).ToArray();
        Assert.Throws<SqlWriteDependencyException>(() => new SqlWriteScopePlan(requests));
        var domain = new SqlWriteScopePlan(requests, estimateColorSelection: true);
        Assert.Throws<SqlWriteDependencyException>(() => SqlWriteScopeLocks.RequireDomainBudget(domain));
        SqlWriteScopeLocks.RequireDomainBudget(domain, estimateColorSelection: true);
        Assert.Throws<SqlWriteDependencyException>(() => SqlWriteScopeLocks.RequireDomainBudget(
            new SqlWriteScopePlan([Field(1)]), estimateColorSelection: true));
        Assert.False(domain.ConflictsWith(new SqlWriteScopePlan([Field(1501, "cost_color")])));
        Assert.True(domain.ConflictsWith(new SqlWriteScopePlan([Field(1500, "cost_color")])));
        var operation = Guid.NewGuid();
        var execution = domain.WithExecutorPrefix(operation);
        Assert.Equal(new SqlWriteScopeRequest(SqlWriteScopeKey.ForOperation(operation), SqlWriteLockMode.Exclusive),
            execution.Requests[0]);
        Assert.Equal(new SqlWriteScopeRequest(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared),
            execution.Requests[1]);
        Assert.Equal(domain.Requests, execution.Requests.Skip(2).ToArray());
        Assert.Same(domain.Requests[0], execution.Requests[2]);
        Assert.True(execution.IsEstimateColorSelection);
        Assert.Throws<ArgumentException>(() => new SqlWriteScopePlan(
            [new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared), Field(1)]).WithExecutorPrefix(operation));
        Assert.Throws<ArgumentException>(() => new SqlWriteScopePlan(
            [new(SqlWriteScopeKey.ForOperation(Guid.NewGuid()), SqlWriteLockMode.Exclusive), Field(1)]).WithExecutorPrefix(operation));
        using var cmd = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(cmd, domain, 0);
        Assert.Equal(4, cmd.Parameters.Count);
        var rows = System.Xml.Linq.XElement.Parse((string)cmd.Parameters["@resourceBatch"].Value)
            .Elements("lock").ToArray();
        Assert.Equal(requests.Length, rows.Length);
        for (var index = 0; index < rows.Length; index++)
        {
            Assert.Equal(index, (int?)rows[index].Attribute("i"));
            Assert.Equal(domain.Requests[index].Key.Resource, (string?)rows[index].Attribute("r"));
            Assert.Equal(1, (int?)rows[index].Attribute("m"));
        }
        // Check the existing full estimate target range without allocating
        // a synthetic 160k-lock worst-case plan in every offline test run.
        var fullEstimate = new SqlWriteScopePlan(
            Enumerable.Range(1, SqlNoteWriteBatchAdapter.MaxEstimateColorPositions)
                .Select(i => Field(i, "cost_color")), estimateColorSelection: true);
        SqlWriteScopeLocks.RequireDomainBudget(fullEstimate, estimateColorSelection: true);
        Assert.Equal(16 * GmcSmeta.Core.Domain.EstimateDragPlan.MaxPositions + 64, fullEstimate.RequestLimit);
        Assert.True(fullEstimate.ConflictsWith(new SqlWriteScopePlan(
            [Field(SqlNoteWriteBatchAdapter.MaxEstimateColorPositions, "cost_color")])));
        var last = new SqlWriteScopePlan([Field(SqlNoteWriteBatchAdapter.MaxEstimateColorPositions, "cost_color")]);
        var missing = new SqlWriteScopePlan([Field(SqlNoteWriteBatchAdapter.MaxEstimateColorPositions + 1, "cost_color")]);
        Assert.True(last.ConflictsWith(fullEstimate));
        Assert.False(fullEstimate.ConflictsWith(missing));
        Assert.False(missing.ConflictsWith(fullEstimate));
        var shared = new SqlWriteScopePlan([Parent()]);
        Assert.False(shared.ConflictsWith(shared));
        Assert.True(shared.ConflictsWith(new SqlWriteScopePlan([Parent(SqlWriteLockMode.Exclusive)])));
    }

    [Fact]
    public void BinaryScopeLookupMatchesCanonicalPlanAtBothBoundsAndMissingKeys()
    {
        var requests = Enumerable.Range(1, 999).Reverse().Select(i => Field(i))
            .Append(Parent()).Append(Parent(SqlWriteLockMode.Exclusive));
        var plan = new SqlWriteScopePlan(requests);
        Assert.Equal(1000, plan.Requests.Count);
        foreach (var request in plan.Requests)
        {
            Assert.True(plan.TryGetMode(request.Key, out var mode));
            Assert.Equal(request.Mode, mode);
        }
        Assert.False(plan.TryGetMode(Field(1000).Key, out _));
        Assert.False(plan.TryGetMode(Field(1, "price").Key, out _));
        var shared = new SqlWriteScopePlan([Parent(), Field(1)]);
        Assert.True(shared.TryGetMode(Parent().Key, out var sharedMode));
        Assert.Equal(SqlWriteLockMode.Shared, sharedMode);
        Assert.True(plan.TryGetMode(Parent().Key, out var exclusiveMode));
        Assert.Equal(SqlWriteLockMode.Exclusive, exclusiveMode);
    }

    [Fact]
    public void CompactSuffixPreservesEveryCanonicalIndexAndModeAfterJournal()
    {
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),"cell",
            [new(new(SqlWriteEntity.Position,1,"note"),SqlWriteValue.From("old"),SqlWriteValue.From("new"))],
            protocolEpoch:Guid.NewGuid());
        var plan=new SqlWriteScopePlan(Enumerable.Range(1,256).Reverse().Select(i=>Field(i) with
            {Mode=i%2==0?SqlWriteLockMode.Shared:SqlWriteLockMode.Exclusive})
            .Append(new(SqlWriteScopeKey.ForOperation(intent.OperationId),SqlWriteLockMode.Exclusive))
            .Append(new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Shared)));
        using var cmd=new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(cmd,plan,123,prefixCount:2);
        SqlWriteReceiptStore.BindLookup(cmd,intent);
        cmd.CommandText+="IF @@ROWCOUNT=0 BEGIN ";
        var before=cmd.CommandText;
        var key=cmd.Parameters["@resource1"].Value;
        cmd.Parameters["@resource1"].Value="incorrect";
        Assert.Throws<ArgumentException>(()=>SqlWriteScopeLocks.AppendRemainingAcquisition(cmd,plan,2));
        Assert.Equal(before,cmd.CommandText);
        cmd.Parameters["@resource1"].Value=key;
        var count=cmd.Parameters.Count;
        SqlWriteScopeLocks.AppendRemainingAcquisition(cmd,plan,2);
        Assert.Equal(count+3,cmd.Parameters.Count);
        Assert.Equal(2,cmd.Parameters["@resourceStart"].Value);
        Assert.Equal(plan.Requests.Count,cmd.Parameters["@resourceEnd"].Value);
        var rows=System.Xml.Linq.XElement.Parse((string)cmd.Parameters["@resourceBatch"].Value).Elements("lock").ToArray();
        Assert.Equal(256,rows.Length);
        for(var i=0;i<rows.Length;i++)
        {
            Assert.Equal(i+2,(int?)rows[i].Attribute("i"));
            Assert.Equal(plan.Requests[i+2].Key.Resource,(string?)rows[i].Attribute("r"));
            Assert.Equal(plan.Requests[i+2].Mode==SqlWriteLockMode.Shared?0:1,(int?)rows[i].Attribute("m"));
            Assert.DoesNotContain(plan.Requests[i+2].Key.Resource,cmd.CommandText);
        }
        Assert.StartsWith(before,cmd.CommandText);
        Assert.Contains("WHERE i=@gmc_scope_index",cmd.CommandText);
        Assert.Contains("@LockOwner=N'Transaction'",cmd.CommandText);
        Assert.Contains("@gmc_scope_index AS gmc_scope_index; RETURN;",cmd.CommandText);
        var after=cmd.CommandText;
        Assert.Throws<ArgumentException>(()=>SqlWriteScopeLocks.AppendRemainingAcquisition(cmd,plan,2));
        Assert.Equal(after,cmd.CommandText);
    }

}
