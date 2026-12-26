using System.Data;
using System.Xml.Linq;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageAllocationBatchBudgetTests
{
    [Fact]
    public void ScopedReceiptRunsAfterMoneyDmlAndBeforeProofIncludingInverse()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs")))
            root = root.Parent;
        var db = Path.Combine(root!.FullName, "src/GmcSmeta.Core/Db");
        var cmd = File.ReadAllText(Path.Combine(db, "SqlStageAllocationCommand.cs"));
        var executor = File.ReadAllText(Path.Combine(db, "SqlWriteExecutor.cs"));
        Assert.Contains("allocation.ApplyAndRecord(conn, tx, intent)", executor[..executor.IndexOf("var receipt = adapter.Apply(", StringComparison.Ordinal)]);
        Assert.Contains("request, operation, owner, prune, preserveClearMembership: preserveClearMembership", cmd);
        var apply = cmd[cmd.IndexOf("var moneyPlans = SqlServerStages.ApplyScopedAllocations", StringComparison.Ordinal)..];
        Assert.Contains("afterFinalWrite: recordReceipt", apply[..apply.IndexOf("var after = Read(", StringComparison.Ordinal)]);
        Assert.Contains("RequireCreatedIdentity(createdPhysicalIds, input.StageId, node.Id, next.Id)", apply);
        var scoped = File.ReadAllText(Path.Combine(db, "SqlServerStages.ScopedAllocation.cs"));
        Assert.Contains("afterFinalWrite: afterFinalWrite", scoped);
        var stages = File.ReadAllText(Path.Combine(db, "SqlServerStages.cs"));
        var refresh = stages[stages.IndexOf("private static void RefreshAllocationMoneyAndRest", StringComparison.Ordinal)..
            stages.IndexOf("private static int SyncRestCore", StringComparison.Ordinal)];
        var forward = refresh.IndexOf("afterRestMoney: afterFinalWrite", StringComparison.Ordinal);
        var noRest = refresh.IndexOf("else afterFinalWrite?.Invoke()", StringComparison.Ordinal);
        var verify = refresh.IndexOf("VerifyRefreshedStageMoney(", StringComparison.Ordinal);
        Assert.True(forward >= 0 && noRest > forward && verify > noRest);
    }

    [Fact]
    public void RemovalProofRequiresExactSingleResult()
    {
        static DataTable Proof(string name = "gmc_stage_proof", Type? type = null, params object[] values)
        {
            var table = new DataTable();
            table.Columns.Add(name, type ?? typeof(int));
            foreach (var value in values) table.Rows.Add(value);
            return table;
        }

        using var success = Proof(values: [1]);
        using var rejected = Proof(values: [0]);
        using (var reader = success.CreateDataReader())
            Assert.True(SqlServerStages.ReadScopedAllocationProof(reader));
        using (var reader = rejected.CreateDataReader())
            Assert.False(SqlServerStages.ReadScopedAllocationProof(reader));

        foreach (var table in new[]
        {
            Proof("unrelated", values: [1]), Proof(type: typeof(long), values: [1L]),
            Proof(), Proof(values: [DBNull.Value]), Proof(values: [2]),
            Proof(values: [1, 1])
        })
        {
            using (table)
            using (var reader = table.CreateDataReader())
                Assert.Throws<InvalidDataException>(() => SqlServerStages.ReadScopedAllocationProof(reader));
        }

        using var trailing = new DataTableReader([success, rejected]);
        Assert.Throws<InvalidDataException>(() => SqlServerStages.ReadScopedAllocationProof(trailing));
    }

    [Fact]
    public void RestDigestChecksTextBeforeMaterializationWithoutChangingNativeRow()
    {
        var normal = new SqlTextRecord(1L, "  ё  ", DBNull.Value);
        var oversized = new SqlTextRecord(2L, new string('x', SqlWriteBinaryCodec.MaxTextLength + 1), "");
        var fields = new object[normal.FieldCount];
        SqlStageCreationCommand.ReadRestDigestRow(normal, fields, [1, 2]);
        Assert.Equal(1L, fields[0]);
        Assert.Equal("  ё  ", fields[1]);
        Assert.Null(fields[2]);
        Assert.Equal(1, normal.LengthProbes);
        Assert.Equal(1, normal.Materializations);
        var old = fields.ToArray();

        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlStageCreationCommand.ReadRestDigestRow(oversized, fields, [1, 2]));
        Assert.Equal(1, oversized.LengthProbes);
        Assert.Equal(0, oversized.Materializations);
        Assert.Equal(old, fields);
    }

    // SqlDataReader reports the character length of an nvarchar string;
    // DataTableReader.GetChars instead expects the stored value to be char[].
    private sealed class SqlTextRecord(params object[] row) : IDataRecord
    {
        public int LengthProbes { get; private set; }
        public int Materializations { get; private set; }
        public int FieldCount => row.Length;
        public bool IsDBNull(int i) => row[i] is DBNull;
        public long GetChars(int i, long fieldOffset, char[]? buffer, int bufferOffset, int length)
        {
            Assert.Null(buffer);
            LengthProbes++;
            return Assert.IsType<string>(row[i]).Length;
        }
        public int GetValues(object[] values)
        {
            Materializations++;
            var count = Math.Min(row.Length, values.Length);
            Array.Copy(row, values, count);
            return count;
        }
        public object this[int i] => throw new NotSupportedException();
        public object this[string name] => throw new NotSupportedException();
        public bool GetBoolean(int i) => throw new NotSupportedException();
        public byte GetByte(int i) => throw new NotSupportedException();
        public long GetBytes(int i, long offset, byte[]? buffer, int start, int count) => throw new NotSupportedException();
        public char GetChar(int i) => throw new NotSupportedException();
        public IDataReader GetData(int i) => throw new NotSupportedException();
        public string GetDataTypeName(int i) => throw new NotSupportedException();
        public DateTime GetDateTime(int i) => throw new NotSupportedException();
        public decimal GetDecimal(int i) => throw new NotSupportedException();
        public double GetDouble(int i) => throw new NotSupportedException();
        public Type GetFieldType(int i) => throw new NotSupportedException();
        public float GetFloat(int i) => throw new NotSupportedException();
        public Guid GetGuid(int i) => throw new NotSupportedException();
        public short GetInt16(int i) => throw new NotSupportedException();
        public int GetInt32(int i) => throw new NotSupportedException();
        public long GetInt64(int i) => throw new NotSupportedException();
        public string GetName(int i) => throw new NotSupportedException();
        public int GetOrdinal(string name) => throw new NotSupportedException();
        public string GetString(int i) => Assert.IsType<string>(row[i]);
        public object GetValue(int i) => throw new NotSupportedException();
    }

    [Fact]
    public void AllocationFormulaBudgetIsSharedAcrossRowsAndKeepsNativeText()
    {
        static SqlTextRecord Record(object value) =>
            new(0, 0, 0, 0, 0, 0, 0, 0, value);
        var budget = new SqlFeedProjectionBudget();
        Assert.Equal(SqlWriteValue.From(null), SqlStageAllocationCommand.ReadAllocationFormula(Record(DBNull.Value), budget));
        Assert.Equal(SqlWriteValue.From(""), SqlStageAllocationCommand.ReadAllocationFormula(Record(""), budget));
        const string text = "  ё😀  ";
        Assert.Equal(SqlWriteValue.From(text), SqlStageAllocationCommand.ReadAllocationFormula(Record(text), budget));
        Assert.Equal(text.Length * 2L, budget.Bytes);
        var full = new string('x', SqlWriteBinaryCodec.MaxTextLength);
        for (var i = 0; i < SqlWriteBinaryCodec.MaxPayloadBytes / (2 * SqlWriteBinaryCodec.MaxTextLength); i++)
            SqlStageAllocationCommand.ReadAllocationFormula(Record(full), budget);
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlStageAllocationCommand.ReadAllocationFormula(Record(full), budget));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlStageAllocationCommand.ReadAllocationFormula(Record(full + "x"), new SqlFeedProjectionBudget()));
    }

    [Fact]
    public void AllocationTransportUsesSentinelsWithoutTruncatingRepeatedSections()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("Value = SqlWriteBinaryCodec.MaxItems - totalNodes - sections.Count + 1", source);
        Assert.Equal(2, source.Split("SELECT TOP (@rowLimit)", StringSplitOptions.None).Length - 1);
        Assert.Contains("SELECT TOP (@sectionLimit) sy.contract_id", source);
        Assert.Contains("Value = SqlWriteBinaryCodec.MaxItems + 1", source);
        Assert.Contains("if (!seenSections.Add(key))", source);
        Assert.Contains("if (sections.TryGetValue(key, out var previous))", source);
        Assert.Contains("if (sections.Count > SqlWriteBinaryCodec.MaxItems - totalNodes)", source);
        Assert.Contains("SELECT TOP (@limit) p.id FROM dbo.positions", source);
        Assert.Contains("Value = StageBatchPlanner.MaxPositions + 1", source);
        Assert.Contains("if (ids.Count >= StageBatchPlanner.MaxPositions)", source);
    }

    [Fact]
    public void BudgetReservesEverySeparateDependencyAndCountsBothNativeFields()
    {
        const int dependencies=2; // source row + full group
        var max=SqlWriteBinaryCodec.MaxItems;
        var admitted=SqlStageAllocationCommand.AddAllocationTargets(0,(max-dependencies)/2,dependencies);
        Assert.Equal(max-dependencies,admitted);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageAllocationCommand.AddAllocationTargets(admitted,1,dependencies));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageAllocationCommand.AddAllocationTargets(0,int.MaxValue,dependencies));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageAllocationCommand.AddAllocationTargets(0,1,max));
    }

    [Fact]
    public void PutRemainingOnExistingAllocationBindsBothSectionEdgesButNotDerivedMoney()
    {
        const long full = 1, stage = 2, source = 3, sourceSection = 4, targetSection = 5;
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var group = new SqlStageCreationCommand.Original(epoch, full, 1, null, "КП", "header",
            [new(stage, 1, false, false, "Этап", false)], false, null);
        var parent = new SqlStageAllocationCommand.Node(source, null, null, sourceSection, null,
            SqlWriteValue.From(10d), SqlWriteValue.From(""), "copy", null);
        var allocated = parent with { Id = 6, SourceId = source, SystemId = targetSection, SourceSystem = sourceSection,
            Quantity = SqlWriteValue.From(4d) };
        var row = new SqlStageAllocationCommand.Row(source, [parent],
            new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>> { [stage] = [allocated] },
            [new(stage, allocated.Id, allocated.Quantity)]);

        string Fingerprint(long? fromParent, long? toParent, string sourceDigest, string targetDigest)
        {
            var original = new SqlStageAllocationCommand.Original(group, [stage], [row], false,
                new Dictionary<(long, long), SqlStageAllocationCommand.Section>
                {
                    [(full, sourceSection)] = new(sourceSection, fromParent, sourceDigest),
                    [(stage, sourceSection)] = new(targetSection, toParent, targetDigest)
                });
            return SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, original,
                StageBatchPlanner.Action.PutRemaining, stage, operation, session)!.Intent.RequestFingerprint;
        }

        // A whole newly created path is owned; an existing ancestor is not.
        const long ancestor = 20, targetAncestor = 21;
        var sourceLeaf = new SqlStageAllocationCommand.Section(sourceSection, ancestor, "leaf")
            { MetadataDigest = "source leaf", CopyDigest = "leaf" };
        var sourceRoot = new SqlStageAllocationCommand.Section(ancestor, null, "root")
            { MetadataDigest = "source root", CopyDigest = "root" };
        var targetLeaf = new SqlStageAllocationCommand.Section(targetSection, targetAncestor, "target leaf")
            { MetadataDigest = "target leaf", CopyDigest = "leaf", EmptySourceNumber = true, Smr = 3d };
        var targetRoot = new SqlStageAllocationCommand.Section(targetAncestor, null, "target root")
            { MetadataDigest = "target root", CopyDigest = "root", EmptySourceNumber = true };
        var paths = new Dictionary<(long, long), SqlStageAllocationCommand.Section>
        {
            [(full, sourceSection)] = sourceLeaf, [(full, ancestor)] = sourceRoot
        };
        var beforePath = new SqlStageAllocationCommand.Original(group, [stage], [row], false, paths);
        var overBudget = beforePath with
        {
            Rows = [row with { Source = Enumerable.Repeat(parent,SqlWriteBinaryCodec.MaxItems/2).ToArray() }]
        };
        Assert.Throws<SqlWriteDependencyException>(() => SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, overBudget,
            StageBatchPlanner.Action.PutRemaining, stage, operation, session));
        var ownerPlan = SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, beforePath,
            StageBatchPlanner.Action.PutRemaining, stage, operation, session)!;
        Assert.Contains(ownerPlan.PrepareScope(ownerPlan.Intent).Requests,
            request => request.Key == new SqlWriteScopeKey(SqlWriteEntity.Object, group.ObjectId, SqlWriteScopeRole.Identity) &&
                request.Mode == SqlWriteLockMode.Shared);
        Assert.DoesNotContain(ownerPlan.PrepareScope(ownerPlan.Intent).Requests,
            request => request.Key == new SqlWriteScopeKey(SqlWriteEntity.Object, group.ObjectId, SqlWriteScopeRole.Identity) &&
                request.Mode == SqlWriteLockMode.Exclusive);
        var afterPath = beforePath with
        {
            Sections = new Dictionary<(long, long), SqlStageAllocationCommand.Section>(paths)
            {
                [(stage, sourceSection)] = targetLeaf, [(stage, ancestor)] = targetRoot
            }
        };
        var pathInput = new SqlStageAllocationCommand.Input(stage, source, 10m, Inline: false);
        var prune = SqlStageAllocationCommand.PlanOwnedSectionUndo(beforePath, afterPath, [pathInput, pathInput]);
        Assert.Equal(new[] { targetSection, targetAncestor }, prune.Select(s => s.Section.Id));
        Assert.Equal(new[] { 1, 0 }, prune.Select(s => s.Depth));
        Assert.Empty(SqlStageAllocationCommand.PlanOwnedSectionUndo(afterPath, beforePath, [pathInput]));
        var retainedAncestor = beforePath with
        {
            Sections = new Dictionary<(long, long), SqlStageAllocationCommand.Section>(paths)
                { [(stage, ancestor)] = targetRoot }
        };
        Assert.Equal(targetSection, Assert.Single(SqlStageAllocationCommand.PlanOwnedSectionUndo(
            retainedAncestor, afterPath, [pathInput])).Section.Id);
        var changed = new Dictionary<(long, long), SqlStageAllocationCommand.Section>(afterPath.Sections)
        {
            [(stage, sourceSection)] = targetLeaf with { CopyDigest = "customized" }
        };
        Assert.Throws<InvalidOperationException>(() => SqlStageAllocationCommand.PlanOwnedSectionUndo(
            beforePath, afterPath with { Sections = changed }, [pathInput]));
        changed[(stage, sourceSection)] = targetLeaf with { ParentId = 99 };
        Assert.Throws<InvalidOperationException>(() => SqlStageAllocationCommand.PlanOwnedSectionUndo(
            afterPath, afterPath with { Sections = changed }, [pathInput]));
        changed[(stage, sourceSection)] = targetLeaf with { Digest = "derived money", Smr = 7d };
        Assert.Empty(SqlStageAllocationCommand.PlanOwnedSectionUndo(
            afterPath, afterPath with { Sections = changed }, [pathInput]));

        var noAllocation = row with
        {
            Destinations = new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>>(),
            Allocations = []
        };
        string CreationFingerprint(SqlStageAllocationCommand.Section ancestorCopy)
        {
            var graph = retainedAncestor with
            {
                Rows = [noAllocation],
                Sections = new Dictionary<(long, long), SqlStageAllocationCommand.Section>(retainedAncestor.Sections)
                    { [(stage, ancestor)] = ancestorCopy }
            };
            return SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, graph,
                StageBatchPlanner.Action.PutRemaining, stage, operation, session)!.Intent.RequestFingerprint;
        }
        var creation = CreationFingerprint(targetRoot);
        Assert.NotEqual(creation, CreationFingerprint(targetRoot with { Id = 99 }));
        Assert.Equal(creation, CreationFingerprint(targetRoot with { Smr = 8d, Digest = "derived money" }));

        var baseline = Fingerprint(20, 21, "before", "before");
        Assert.NotEqual(baseline, Fingerprint(22, 21, "before", "before"));
        Assert.NotEqual(baseline, Fingerprint(20, 22, "before", "before"));
        Assert.Equal(baseline, Fingerprint(20, 21, "after", "after"));

        var input = new SqlStageAllocationCommand.Input(stage, source, 10m, Inline: false);
        var replacement = row with
        {
            Destinations = new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>>
                { [stage] = [allocated with { Id = 99 }] }
        };
        var moved = row with
        {
            Destinations = new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>>
                { [stage] = [allocated with { SystemId = 99 }] }
        };
        var absentRow = row with
        {
            Destinations = new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>>(),
            Allocations = []
        };
        Assert.True(SqlStageAllocationCommand.MatchesReceiptIdentity(row, row, input, row));
        Assert.False(SqlStageAllocationCommand.MatchesReceiptIdentity(row, replacement, input, row));
        Assert.False(SqlStageAllocationCommand.MatchesReceiptIdentity(row, moved, input, row));
        Assert.False(SqlStageAllocationCommand.MatchesReceiptIdentity(row, replacement, input, null));
        Assert.True(SqlStageAllocationCommand.MatchesReceiptIdentity(absentRow, row, input, null));
        Assert.False(SqlStageAllocationCommand.MatchesReceiptIdentity(row, absentRow, input, null));
        Assert.True(SqlStageAllocationCommand.MatchesReceiptIdentity(row, absentRow, input with { Quantity = 0m }, null));
        Assert.False(SqlStageAllocationCommand.MatchesReceiptIdentity(row, replacement, input with { Quantity = 0m }, null));

        // A recovered receipt does not carry a transaction-local postimage.
        // An existing destination's known physical ID is still mandatory,
        // and a logical absence cannot be proved by a live row with NULLs.
        var readbackBasis = new SqlStageAllocationCommand.Original(group, [stage], [row], false,
            new Dictionary<(long, long), SqlStageAllocationCommand.Section>
            {
                [(full, sourceSection)] = new(sourceSection, null, "source"),
                [(stage, sourceSection)] = new(targetSection, null, "target")
            });
        SqlStageAllocationCommand Prepare(SqlStageAllocationCommand.Original basis, decimal quantity) =>
            SqlStageAllocationCommand.CreateOwnedSchema32(nonce, basis,
                [new(stage, source, quantity)], Guid.NewGuid(), session);
        static SqlWriteReceipt Receipt(SqlStageAllocationCommand command) =>
            new(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var journalOnly = Prepare(readbackBasis, 6m);
        var receipt = Receipt(journalOnly);
        var proof = journalOnly.DescribeSingleCellReadback(receipt);
        var saved = allocated with
        {
            Quantity = receipt.Changes.Single(c => c.Target.Field == "stage_2_qty").After,
            Formulas = receipt.Changes.Single(c => c.Target.Field == "stage_2_formulas").After
        };
        SqlStageAllocationCommand.Original Observe(SqlStageAllocationCommand.Node node) =>
            readbackBasis with { Rows = [row with
            {
                Destinations = new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>> { [stage] = [node] }
            }] };
        Assert.True(proof.Matches(Observe(saved)));
        Assert.False(proof.Matches(Observe(saved), requireNativeIdentity: true));
        Assert.False(proof.Matches(Observe(saved with { Id = 99 })));
        Assert.False(proof.Matches(Observe(saved) with { Group = group with { Epoch = Guid.NewGuid() } }));
        Assert.False(proof.Matches(Observe(saved) with { Group = group with { FullId = 99 } }));
        Assert.False(proof.Matches(Observe(saved) with { Group = group with { ObjectId = 99 } }));
        Assert.False(proof.Matches(Observe(saved) with { Group = group with { AgreementId = 99 } }));
        Assert.False(proof.Matches(Observe(saved) with { TargetStages = [] }));
        Assert.False(proof.Matches(Observe(saved with { Quantity = SqlWriteValue.From(7d) })));
        Assert.Throws<InvalidOperationException>(() => journalOnly.DescribeSingleCellReadback(Receipt(Prepare(readbackBasis, 6m))));

        var create = Prepare(readbackBasis with { Rows = [absentRow] }, 6m);
        var createReceipt = Receipt(create);
        var createProof = create.DescribeSingleCellReadback(createReceipt);
        var created = saved with { Id = 99,
            Quantity = createReceipt.Changes.Single(c => c.Target.Field == "stage_2_qty").After,
            Formulas = createReceipt.Changes.Single(c => c.Target.Field == "stage_2_formulas").After };
        Assert.True(createProof.Matches(Observe(created)));
        Assert.False(createProof.Matches(Observe(created), requireNativeIdentity: true));

        var removal = Prepare(readbackBasis, 0m);
        var removalProof = removal.DescribeSingleCellReadback(Receipt(removal));
        Assert.True(removalProof.Matches(readbackBasis with { Rows = [absentRow] }));
        Assert.False(removalProof.Matches(Observe(allocated with
            { Quantity = SqlWriteValue.From(null), Formulas = SqlWriteValue.From(null) })));


        // A structural transfer must also preserve physical sections; a
        // new mapping is allowed, and only inline removal may prune it.
        (long?, long?, long?, long?) existing = (sourceSection, 20, targetSection, 21);
        (long?, long?, long?, long?) absent = (sourceSection, 20, null, null);
        (long?, long?, long?, long?) replaced = (sourceSection, 20, 22, 21);
        (long?, long?, long?, long?) movedSource = (sourceSection, 22, targetSection, 21);
        (long?, long?, long?, long?) movedTarget = (sourceSection, 20, targetSection, 22);
        Assert.True(SqlStageAllocationCommand.PreservesSectionEdges(existing, existing, false, false));
        Assert.True(SqlStageAllocationCommand.PreservesSectionEdges(absent, existing, false, false));
        Assert.False(SqlStageAllocationCommand.PreservesSectionEdges(absent, absent, false, false));
        Assert.True(SqlStageAllocationCommand.PreservesSectionEdges(existing, existing, true, false));
        Assert.False(SqlStageAllocationCommand.PreservesSectionEdges(existing, absent, true, false));
        Assert.True(SqlStageAllocationCommand.PreservesSectionEdges(existing, absent, true, true));
        Assert.False(SqlStageAllocationCommand.PreservesSectionEdges(existing, replaced, true, true));
        Assert.False(SqlStageAllocationCommand.PreservesSectionEdges(existing, movedSource, true, true));
        Assert.False(SqlStageAllocationCommand.PreservesSectionEdges(existing, movedTarget, false, false));

        // Selected roots form one exact intent, including the native children
        // of a newly allocated root and the existing destination of another.
        var second = parent with { Id = 7, Quantity = SqlWriteValue.From(6d) };
        var component = parent with { Id = 8, ParentId = second.Id, Quantity = SqlWriteValue.From(3d) };
        SqlWriteIntent Selected(SqlStageAllocationCommand.Node child)
        {
            var another = new SqlStageAllocationCommand.Row(second.Id, [second, child],
                new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>>(), []);
            var original = new SqlStageAllocationCommand.Original(group, [stage], [row, another], false,
                new Dictionary<(long, long), SqlStageAllocationCommand.Section>
                {
                    [(full, sourceSection)] = new(sourceSection, 20, "before"),
                    [(stage, sourceSection)] = new(targetSection, 21, "before")
                });
            return SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, original,
                StageBatchPlanner.Action.PutRemaining, stage, operation, session)!.Intent;
        }
        var batch = Selected(component);
        Assert.Equal(6, batch.Changes.Count);
        Assert.Equal(9, batch.Expectations.Count);
        var quantities = batch.Changes.Where(c => c.Target.Field == "stage_2_qty").ToDictionary(c => c.Target.Id);
        Assert.Equal(SqlWriteValue.From(4d), quantities[source].Expected);
        Assert.Equal(SqlWriteValue.From(10d), quantities[source].Desired);
        Assert.Equal(SqlWriteValue.From(null), quantities[second.Id].Expected);
        Assert.Equal(SqlWriteValue.From(6d), quantities[second.Id].Desired);
        Assert.Equal(SqlWriteValue.From(null), quantities[component.Id].Expected);
        Assert.Equal(SqlWriteValue.From(3d), quantities[component.Id].Desired);
        Assert.NotEqual(batch.RequestFingerprint, Selected(component with
            { Formulas = SqlWriteValue.From("{\"qty\":\"=1+2\"}") }).RequestFingerprint);
    }

    [Fact]
    public void ClearUndoUsesEachInsertedIdentityExactlyOnce()
    {
        var created = new Dictionary<(long, long), long> { [(2, 10)] = 100, [(2, 11)] = 101 };
        SqlStageAllocationCommand.RequireCreatedIdentity(created, 2, 10, 100);
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlStageAllocationCommand.RequireCreatedIdentity(created, 2, 10, 100));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlStageAllocationCommand.RequireCreatedIdentity(created, 3, 11, 101));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlStageAllocationCommand.RequireCreatedIdentity(created, 2, 11, 102));
    }

    private static SqlWriteExecutionResult ConfirmHistory(SqlStageAllocationCommand command, SqlStageAllocationCommand.Original image)
    {
        // Use the real codec, construction, receipt/owner checks and history
        // machinery; the test supplies the already-verified database image.
        typeof(SqlStageAllocationCommand).GetField("confirmedReadback",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(command, image);
        var expected = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        return new(SqlWriteExecutionState.ConfirmedApplied,
            SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(expected), command.Intent));
    }

    [Theory]
    [InlineData(0d, "", true, false, false)]
    [InlineData(null, "", true, false, false)]
    [InlineData(null, null, true, false, false)]
    [InlineData(0.000000073d, " { } ", true, false, false)]
    [InlineData(0d, "", false, false, false)]
    [InlineData(0.000000073d, " { } ", false, false, false)]
    [InlineData(0d, "", true, true, false)]
    [InlineData(0.000000073d, " { } ", false, true, false)]
    [InlineData(7.000000000000001d, " { \"qty\":\"=3+4\", \"price\":\"=2*3\" } ", false, true, true)]
    [InlineData(5d, " { \"qty\":\"=1+4\" } ", false, false, true)]
    [InlineData(null, null, false, true, true)]
    public void ConfirmedHistoryRestoresPhysicalNativeQuantityAndFormula(double? quantity, string? formulas, bool clear, bool withChild, bool inline)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        const long full = 1, stage = 2, source = 3, sourceSystem = 4, targetSystem = 5, physical = 6;
        var session = Guid.NewGuid();
        var group = new SqlStageCreationCommand.Original(Guid.NewGuid(), full, 1, null, "КП", "header",
            [new(stage, 1, false, false, "Этап", false)], false, null);
        var sourceNode = new SqlStageAllocationCommand.Node(source, null, null, sourceSystem, null,
            SqlWriteValue.From(10d), SqlWriteValue.From("{}"), "copy", null);
        var destination = sourceNode with { Id = physical, SourceId = source, SystemId = targetSystem, SourceSystem = sourceSystem,
            Quantity = SqlWriteValue.From(quantity), Formulas = SqlWriteValue.From(formulas) };
        var sourceChild = sourceNode with { Id = 13, ParentId = source, Quantity = SqlWriteValue.From(4d) };
        var destinationChild = destination with { Id = 16, SourceId = sourceChild.Id, ParentId = physical,
            Quantity = SqlWriteValue.From(0.000000031d), Formulas = SqlWriteValue.From("  {} ") };
        SqlStageAllocationCommand.Original Image(SqlStageAllocationCommand.Node? node, bool whole = false,
            SqlStageAllocationCommand.Node? child = null) =>
            new(group, [stage], [new(source, withChild ? [sourceNode, sourceChild] : [sourceNode],
                node is null ? new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>>() :
                    new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>> { [stage] = child is null ? [node] : [node, child] },
                node is null ? [] : [new(stage, node.Id, node.Quantity)])], whole,
                new Dictionary<(long,long), SqlStageAllocationCommand.Section>
                {
                    [(full, sourceSystem)] = new(sourceSystem, null, "source"),
                    [(stage, sourceSystem)] = new(targetSystem, null, "target")
                });
        var original = Image(destination, whole: clear, child: withChild ? destinationChild : null);
        var command = clear
            ? SqlStageAllocationCommand.CreateClearOwnedSchema32(nonce, original, stage, Guid.NewGuid(), session)!
            : inline
                ? SqlStageAllocationCommand.CreateOwnedSchema32(nonce, original, [new(stage, source, 5m, "=2+3")],
                    Guid.NewGuid(), session)
                : SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, original, StageBatchPlanner.Action.PutRemaining,
                    stage, Guid.NewGuid(), session)!;
        SqlStageAllocationCommand.Node ApplyIntent(SqlStageAllocationCommand.Node node) => node with
        {
            Quantity = command.Intent.Changes.Single(c => c.Target.Id == node.SourceId && c.Target.Field == "stage_2_qty").Desired,
            Formulas = command.Intent.Changes.Single(c => c.Target.Id == node.SourceId && c.Target.Field == "stage_2_formulas").Desired
        };
        var saved = clear ? null : ApplyIntent(destination);
        var savedChild = clear || !withChild ? null : ApplyIntent(destinationChild);
        var ack = ConfirmHistory(command, Image(saved, whole: clear, child: savedChild));
        Assert.Contains(ack.Receipt!.Changes, c => !c.Before.Equals(c.After));
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), ack, Guid.NewGuid()));
        var undo = command.CreateInverse(session, ack, Guid.NewGuid());
        var inverse = undo.Intent.Changes.Where(c => c.Target.Id == source).ToDictionary(c => c.Target.Field);
        Assert.Equal(destination.Quantity, inverse["stage_2_qty"].Desired);
        Assert.Equal(destination.Formulas, inverse["stage_2_formulas"].Desired);
        if (clear && quantity is null && formulas is null)
        {
            Assert.Equal(SqlWriteValue.From(true), inverse["stage_2_present"].Desired);
            Assert.Equal(SqlWriteValue.From(false), inverse["stage_2_present"].Expected);
        }
        var restored = clear ? destination with { Id = 99 } : destination;
        var restoredChild = !withChild ? null : clear ? destinationChild with { Id = 109, ParentId = restored.Id } : destinationChild;
        if (withChild)
        {
            Assert.Equal(destinationChild.Quantity, undo.Intent.Changes.Single(c =>
                c.Target.Id == sourceChild.Id && c.Target.Field == "stage_2_qty").Desired);
            Assert.Equal(destinationChild.Formulas, undo.Intent.Changes.Single(c =>
                c.Target.Id == sourceChild.Id && c.Target.Field == "stage_2_formulas").Desired);
        }
        var ownAck = ConfirmHistory(undo, Image(restored, child: restoredChild));
        Assert.True(undo.DescribeSingleCellReadback(ownAck.Receipt!).Matches(Image(restored, child: restoredChild), requireNativeIdentity: true));
        Assert.False(undo.DescribeSingleCellReadback(ownAck.Receipt!).Matches(Image(null)));
        Assert.False(undo.DescribeSingleCellReadback(ownAck.Receipt!).Matches(Image(restored with { Id = 100 }, child: restoredChild)));
        var redo = undo.CreateInverse(session, ownAck, Guid.NewGuid());
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void InlineZeroRestoresCanonicalRowsAndExactNativeHistory(bool pruned, bool nullableChild)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        const long full = 1, stage = 2, source = 3, sourceSection = 4, targetSection = 5, physical = 6;
        var session = Guid.NewGuid();
        var group = new SqlStageCreationCommand.Original(Guid.NewGuid(), full, 1, null, "КП", "header",
            [new(stage, 1, false, false, "Этап", false)], false, null);
        var root = new SqlStageAllocationCommand.Node(source, null, null, sourceSection, null,
            SqlWriteValue.From(10d), SqlWriteValue.From("{}"), "root fields", null);
        var child = root with { Id = 13, ParentId = source, CopyDigest = "child fields" };
        var originalRoot = root with { Id = physical, SourceId = source, SystemId = targetSection, SourceSystem = sourceSection,
            Quantity = SqlWriteValue.From(Math.BitIncrement(7d)), Formulas = SqlWriteValue.From(" { \"qty\":\"=3+4\" } ") };
        var originalChild = child with { Id = 16, SourceId = child.Id, ParentId = physical,
            SystemId = targetSection, SourceSystem = sourceSection,
            Quantity = SqlWriteValue.From(nullableChild ? (double?)null : Math.BitIncrement(2d)),
            Formulas = SqlWriteValue.From(nullableChild ? null : "  {} ") };
        SqlStageAllocationCommand.Original Image(long? section, params SqlStageAllocationCommand.Node[] nodes)
        {
            var sections = new Dictionary<(long, long), SqlStageAllocationCommand.Section>
            {
                [(full, sourceSection)] = new(sourceSection, null, "source") { CopyDigest = "canonical" }
            };
            if (section is long id)
                sections[(stage, sourceSection)] = new(id, null, "dest")
                    { CopyDigest = "canonical", EmptySourceNumber = true };
            return new(group, [stage], [new(source, [root, child],
                nodes.Length == 0 ? new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>>() :
                    new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>> { [stage] = nodes },
                nodes.Length == 0 ? [] : [new(stage, nodes[0].Id, nodes[0].Quantity)])], false, sections);
        }

        var original = Image(targetSection, originalRoot, originalChild);
        var removed = Image(pruned ? null : targetSection);
        SqlStageAllocationCommand Clear(SqlStageAllocationCommand.Original basis) =>
            SqlStageAllocationCommand.CreateOwnedSchema32(nonce, basis, [new(stage, source, 0m)], Guid.NewGuid(), session);
        var noop = Clear(removed);
        Assert.Equal(4, noop.Intent.Changes.Count);
        Assert.All(noop.Intent.Changes, change => Assert.Equal(change.Expected, change.Desired));

        var clear = Clear(original);
        var ack = ConfirmHistory(clear, removed);
        var presence = clear.Intent.Changes.Where(c => c.Target.Field.EndsWith("_present", StringComparison.Ordinal)).ToArray();
        if (nullableChild)
        {
            var deleted = Assert.Single(presence);
            Assert.Equal(child.Id, deleted.Target.Id);
            Assert.Equal(SqlWriteValue.From(true), deleted.Expected);
            Assert.Equal(SqlWriteValue.From(false), deleted.Desired);
        }
        else Assert.Empty(presence);

        var undo = clear.CreateInverse(session, ack, Guid.NewGuid());
        var recreatedSystem = pruned ? 25L : targetSection;
        var restoredRoot = originalRoot with { Id = 30, SystemId = recreatedSystem };
        var restoredChild = originalChild with { Id = 31, ParentId = restoredRoot.Id, SystemId = recreatedSystem };
        var restored = Image(recreatedSystem, restoredRoot, restoredChild);
        var undoAck = ConfirmHistory(undo, restored);
        var proof = undo.DescribeSingleCellReadback(undoAck.Receipt!);
        Assert.True(proof.Matches(restored, requireNativeIdentity: true));
        Assert.False(proof.Matches(Image(recreatedSystem, restoredRoot), requireNativeIdentity: true));
        Assert.False(proof.Matches(Image(recreatedSystem, restoredRoot, restoredChild with { Id = 32 }), requireNativeIdentity: true));
        var redo = undo.CreateInverse(session, undoAck, Guid.NewGuid());
        Assert.Equal(clear.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        var redoAck = ConfirmHistory(redo, removed);
        var redoProof = redo.DescribeSingleCellReadback(redoAck.Receipt!);
        Assert.True(redoProof.Matches(removed, requireNativeIdentity: true));
        Assert.False(redoProof.Matches(restored));
        Assert.Equal(new[] { restoredRoot.Id, restoredChild.Id }, redoProof.RemovedPhysicalIds);
        Assert.Equal(pruned ? new[] { recreatedSystem } : [], redoProof.RemovedPhysicalSectionIds);
    }

    [Fact]
    public void FullPlannerBoundWithComponentsProducesOneExactIntent()
    {
        const long full = 1, stage = 2, sourceSection = 4, targetSection = 5;
        var count = StageBatchPlanner.MaxPositions;
        var group = new SqlStageCreationCommand.Original(Guid.NewGuid(), full, 1, null, "КП", "header",
            [new(stage, 1, false, false, "Этап", false)], false, null);
        var rows = Enumerable.Range(0, count).Select(i =>
        {
            long id = 100L + i * 4L;
            var root = new SqlStageAllocationCommand.Node(id, null, null, sourceSection, null,
                SqlWriteValue.From(10d), SqlWriteValue.From(""), "copy", null);
            var child = root with { Id = id + 1, ParentId = id, Quantity = SqlWriteValue.From(5d) };
            var target = root with { Id = id + 2, SourceId = id, SystemId = targetSection,
                SourceSystem = sourceSection, Quantity = SqlWriteValue.From(4d) };
            var targetChild = child with { Id = id + 3, ParentId = target.Id, SourceId = child.Id,
                SystemId = targetSection, SourceSystem = sourceSection, Quantity = SqlWriteValue.From(2d) };
            return new SqlStageAllocationCommand.Row(id, [root, child],
                new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>>
                {
                    [stage] = [target, targetChild]
                }, [new(stage, target.Id, target.Quantity)]);
        }).ToArray();
        var original = new SqlStageAllocationCommand.Original(group, [stage], rows, true,
            new Dictionary<(long, long), SqlStageAllocationCommand.Section>
            {
                [(full, sourceSection)] = new(sourceSection, null, "source"),
                [(stage, sourceSection)] = new(targetSection, null, "target")
            });
        var command = SqlStageAllocationCommand.CreateBatchOwnedSchema32(Guid.NewGuid().ToString("N"),
            original, StageBatchPlanner.Action.PutRemaining, stage, Guid.NewGuid(), Guid.NewGuid());
        Assert.NotNull(command);
        var intent = command!.Intent;
        Assert.Equal(4 * count, intent.Changes.Count);
        Assert.Equal(5 * count + 1, intent.Expectations.Count);
        Assert.InRange(intent.EncodedPayloadBytes, 1, SqlWriteBinaryCodec.MaxPayloadBytes);
        var lastChild = rows[^1].Source[1].Id;
        var finalQuantity = Assert.Single(intent.Changes.Where(c =>
            c.Target.Id == lastChild && c.Target.Field == "stage_2_qty"));
        Assert.Equal(SqlWriteValue.From(2d), finalQuantity.Expected);
        Assert.Equal(SqlWriteValue.From(5d), finalQuantity.Desired);

        // Both existing removal routes must also support the full planner bound
        // in one intent. No per-root commits or inferred physical IDs.
        var clearIntent = SqlStageAllocationCommand.CreateClearOwnedSchema32(Guid.NewGuid().ToString("N"),
            original, stage, Guid.NewGuid(), Guid.NewGuid())!.Intent;
        var returnIntent = SqlStageAllocationCommand.CreateBatchOwnedSchema32(Guid.NewGuid().ToString("N"),
            original, StageBatchPlanner.Action.ReturnSelected, null, Guid.NewGuid(), Guid.NewGuid())!.Intent;
        Assert.Equal(4 * count, clearIntent.Changes.Count);
        Assert.Equal(clearIntent.Changes, returnIntent.Changes);
        Assert.All(clearIntent.Changes, change => Assert.Equal(SqlWriteValue.From(null), change.Desired));
        Assert.InRange(clearIntent.EncodedPayloadBytes, 1, SqlWriteBinaryCodec.MaxPayloadBytes);
        Assert.InRange(returnIntent.EncodedPayloadBytes, 1, SqlWriteBinaryCodec.MaxPayloadBytes);

        // Clear membership includes independent positions and empty sections;
        // equal row counts do not prove that the correct rows survived.
        var retained = new SqlStageAllocationCommand.ClearPosition(1, targetSection, null, null, true, ProcurementId: 7);
        var section = new SqlStageAllocationCommand.ClearSection(targetSection, null, sourceSection);
        var emptySection = new SqlStageAllocationCommand.ClearSection(99, targetSection, null);
        var physical = rows.SelectMany(r => r.Destination(stage)).Select(n =>
            new SqlStageAllocationCommand.ClearPosition(n.Id, n.SystemId, n.ParentId, n.SourceId, false)).ToArray();
        var removedIds = physical.Select(p => p.Id).ToArray();
        var beforeClear = new SqlStageAllocationCommand.ClearMembership([retained, .. physical], [section, emptySection]);
        var afterClear = new SqlStageAllocationCommand.ClearMembership([retained], [section, emptySection]);
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear, removedIds));
        var movement = new SqlStageAllocationCommand.ClearAuxLink(1, 120, retained.Id, null);
        var shipment = new SqlStageAllocationCommand.ClearAuxLink(2, 121, retained.Id, 12);
        var act = new SqlStageAllocationCommand.ClearAuxLink(3, 122, retained.Id, 13);
        beforeClear = beforeClear with { Auxiliary = [movement, shipment, act] };
        afterClear = afterClear with { Auxiliary = [movement, shipment, act] };
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Auxiliary = [movement, shipment with { Owner = 14 }, act] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Auxiliary = [movement with { Id = 123 }, shipment, act] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Auxiliary = [shipment, act] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Positions = [retained with { Order = 15 }] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Positions = [retained with { QuantityBits = BitConverter.DoubleToInt64Bits(2.5d) }] }, removedIds));

        // Undo is allowed to create exactly the native IDs proved by its own
        // new ordinary allocations, not to recreate a link or erase a peer row.
        var restored = physical.Select(p => p with { Id = p.Id + 100_000 }).ToArray();
        var restoredIds = restored.Select(p => p.Id).ToArray();
        var undo = afterClear with { Positions = [retained, .. restored] };
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(afterClear, undo, [], restoredIds));
        Assert.True(SqlStageAllocationCommand.MatchesClearMembership(undo, afterClear, restoredIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(afterClear, undo, [],
            [.. restoredIds.SkipLast(1), 999999L]));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(afterClear, undo with
            { Auxiliary = [movement with { Position = restoredIds[^1] }, shipment, act] }, [], restoredIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(afterClear, undo with
            { Positions = [retained, .. restored.SkipLast(1), restored[^1] with { ProcurementId = 99 }] }, [], restoredIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Positions = [retained with { ProcurementId = null }] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Positions = [retained with { ProcurementId = 8 }] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear with
            { Positions = [retained with { ProcurementId = null }, .. physical] }, afterClear, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Positions = [retained with { Id = 2 }] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Positions = [retained with { System = 99 }] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Positions = [retained with { Source = 20 }] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Positions = [retained with { OutOfKp = false }] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Sections = [section] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear with
            { Sections = [section, emptySection with { Parent = null }] }, removedIds));
        Assert.False(SqlStageAllocationCommand.MatchesClearMembership(beforeClear, afterClear,
            [.. removedIds.Skip(1), 999999L]));

        var deletions = rows.Select(r => new SqlStageAllocationCommand.Edit(r,
            new(stage, r.Id, 0m, Inline: false))).ToArray();
        using var removal = new SqlCommand();
        Assert.True(SqlServerStages.BindScopedAllocationRemoval(removal, deletions));
        Assert.Equal(3, removal.Parameters.Count);
        Assert.Equal(SqlDbType.Xml, removal.Parameters["@allocationRows"].SqlDbType);
        Assert.Equal(2 * count, Assert.IsType<int>(removal.Parameters["@expected"].Value));
        Assert.Equal(count, Assert.IsType<int>(removal.Parameters["@children"].Value));
        var elements = XElement.Parse(Assert.IsType<string>(removal.Parameters["@allocationRows"].Value))
            .Elements("r").ToArray();
        Assert.Equal(2 * count, elements.Length);
        Assert.Equal(2 * count, elements.Select(e => (long)e.Attribute("id")!).Distinct().Count());
        Assert.Equal(rows[^1].Destination(stage)[1].Id, (long)elements[^1].Attribute("id")!);
        Assert.Equal(rows[^1].Destination(stage)[0].Id, (long)elements[^1].Attribute("parent")!);
        Assert.Equal(lastChild, (long)elements[^1].Attribute("source")!);
        Assert.Equal(sourceSection, (long)elements[^1].Attribute("sourceSystem")!);

        // Inline zero/tolerance and mixed inverse removal share the very
        // same exact physical deletion binder. Positive inputs and a bulk
        // quantity at the inline-only threshold must not reach deletion.
        var inline = deletions[0] with { Input = deletions[0].Input with { Inline = true, Quantity = 0.000001m } };
        using var inlineRemoval = new SqlCommand();
        Assert.True(SqlServerStages.BindScopedAllocationRemoval(inlineRemoval, [inline]));
        Assert.Equal(2, Assert.IsType<int>(inlineRemoval.Parameters["@expected"].Value));
        Assert.Equal(1, Assert.IsType<int>(inlineRemoval.Parameters["@children"].Value));
        Assert.Equal(elements.Take(2).Select(e => (long)e.Attribute("id")!),
            XElement.Parse(Assert.IsType<string>(inlineRemoval.Parameters["@allocationRows"].Value))
                .Elements("r").Select(e => (long)e.Attribute("id")!));
        foreach (var notRemoved in new[]
        {
            inline with { Input = inline.Input with { Quantity = 0.000002m } },
            inline with { Input = inline.Input with { Inline = false } }
        })
        {
            using var invalidQuantity = new SqlCommand();
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlServerStages.BindScopedAllocationRemoval(invalidQuantity, [notRemoved]));
            Assert.Empty(invalidQuantity.Parameters);
        }

        using var invalid = new SqlCommand();
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlServerStages.BindScopedAllocationRemoval(invalid, [deletions[0], deletions[0]]));
        Assert.Empty(invalid.Parameters);
    }

    [Theory]
    [InlineData("SqlStageCreationCommand.cs", "original.ObjectId")]
    [InlineData("SqlStageAllocationCommand.cs", "g.ObjectId")]
    [InlineData("SqlStageDeleteCommand.cs", "h.ObjectId")]
    [InlineData("SqlStageRestoreCommand.cs", "s.ObjectId")]
    public void GroupHeaderReadersFenceObjectIdentityWithoutExclusiveObjectLock(string file, string owner)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        Assert.Contains($"new(new(SqlWriteEntity.Object, {owner}, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared)", source);
        Assert.DoesNotContain($"new(new(SqlWriteEntity.Object, {owner}, SqlWriteScopeRole.Identity), SqlWriteLockMode.Exclusive)", source);
        var header = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlStageCreationCommand.cs"));
        Assert.Contains("{SqlSectionOrderOriginal.AgreementVersionHexSql},o.name", header);
        var objectWriter = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerWorkspace.ObjectHeaderCommand.cs"));
        Assert.Contains("new(new(SqlWriteEntity.Object,ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)", objectWriter);
    }
}
