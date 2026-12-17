using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSystemSmrTransferTests
{
    [Fact]
    public void TransferExecutorJournalsBothChangedAndNoOpBeforeTerminalRead()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlWriteExecutor.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var executor = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("if (adapter is SqlSystemSmrTransferCommand systemSmr)", executor);
        Assert.Contains("systemSmr.ApplyAndRecordBulk(conn, tx, intent)", executor);
        var command = File.ReadAllText(Path.Combine(root.FullName,
            "src/GmcSmeta.Core/Db/SqlSystemSmrTransferCommand.cs"));
        var bulk = command.Split("private SqlWriteReceipt ApplyCore", StringSplitOptions.None)[1]
            .Split("private SqlWriteReceipt ApplyDirect", StringSplitOptions.None)[0];
        var noOp = bulk.IndexOf("actual.Add(new(mode.Target, mode.Expected, mode.Expected));", StringComparison.Ordinal);
        var journal = bulk.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        var terminal = bulk.IndexOf("var final = SqlSystemSmrTransferOriginal.Read(conn, tx", StringComparison.Ordinal);
        Assert.True(noOp >= 0 && noOp < journal && journal < terminal);
        Assert.Contains("if (changed || recordReceipt)", bulk);
        Assert.Contains("!value.Equals(change.After)", bulk);
    }

    [Fact]
    public void TransferTerminalReadProvesUntargetedAmountsAfterJournal()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlSystemSmrTransferCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var bulk = source.Split("private SqlWriteReceipt ApplyCore", StringSplitOptions.None)[1]
            .Split("private SqlWriteReceipt ApplyDirect", StringSplitOptions.None)[0];
        var journal = bulk.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var terminal = bulk.IndexOf("current.UntargetedAmountProof", StringComparison.Ordinal);
        Assert.True(journal >= 0 && terminal > journal);
        Assert.Contains("final.UntargetedAmountProof", bulk[terminal..]);
    }

    private static string AmountProof((long Id, double? Amount)[] rows, params long[] targets)
    {
        using var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("amount", typeof(double));
        foreach (var (id, amount) in rows)
            table.Rows.Add(id, (object?)amount ?? DBNull.Value);
        using var reader = table.CreateDataReader();
        return SqlSystemSmrTransfer.ReadUntargetedAmountProof(reader, targets.ToHashSet());
    }

    [Fact]
    public void UntargetedSystemProofPreservesExactAmountAndMembershipWithoutOwningSelectedValues()
    {
        var before = AmountProof([(1, 123), (2, null), (3, 10d)], 1);
        Assert.Equal(before, AmountProof([(1, 444), (2, null), (3, 10d)], 1));
        Assert.NotEqual(before, AmountProof([(1, 444), (2, 0d), (3, 10d)], 1));
        Assert.NotEqual(before, AmountProof([(1, 444), (2, null), (3, Math.BitIncrement(10d))], 1));
        Assert.NotEqual(before, AmountProof([(1, 444), (2, null)], 1));
        Assert.NotEqual(before, AmountProof([(1, 444), (2, null), (3, 10d), (4, null)], 1));
        Assert.Throws<SqlWriteDependencyException>(() => AmountProof([(2, null), (3, 10d)], 1));
        Assert.Throws<InvalidDataException>(() => AmountProof([(2, null), (2, 10d)]));
        var oversized = Enumerable.Range(1, SqlSystemSmrTransfer.MaxAmountWitnessSystems + 1)
            .Select(i => ((long)i, (double?)null)).ToArray();
        Assert.Throws<SqlWriteDependencyException>(() => AmountProof(oversized));
    }

    [Theory]
    [InlineData(null, -1, true)]
    [InlineData(null, 0, false)]
    [InlineData(0d, 0, true)]
    [InlineData(1.25d, 1.25, true)]
    [InlineData(1.25d, 1.26, false)]
    [InlineData(-2d, -2, true)]
    public void TransferRepeatKeepsExistingLegacyComparison(double? stored, double computed, bool same)
    {
        var entry = new SqlSystemSmrTransfer.Entry(1, (decimal)computed, SqlWriteValue.From(stored));
        Assert.Equal(same, SqlSystemSmrTransfer.LegacyUnchanged(entry));
    }

    [Fact]
    public void DirectAmountReaderRejectsSystemAndPositionLinksWithoutRequiringAnActOrStageHeader()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlSystemSmrTransfer.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var directSql = source.Split("private const string DirectSql", StringSplitOptions.None)[1]
            .Split("\"\"\"", StringSplitOptions.None)[1];
        Assert.Contains("sy.stage_sys_src IS NULL", directSql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.systems linked WHERE linked.stage_sys_src=sy.id)", directSql);
        Assert.Contains("FROM dbo.positions p WHERE p.system_id=sy.id", directSql);
        Assert.Contains("p.stage_src IS NOT NULL", directSql);
        Assert.Contains("FROM dbo.positions linked_position WHERE linked_position.stage_src=p.id", directSql);
        Assert.Contains("FROM dbo.act_lines al WHERE al.position_id=p.id", directSql);
        // Do not filter the edges by the referring owner's contract. An
        // invalid cross-owner reference must not disappear from admission.
        Assert.DoesNotContain("JOIN dbo.acts", directSql);
        Assert.DoesNotContain("linked_position.system_id", directSql);
    }

    [Fact]
    public async Task CancelledScopedTransferPreviewNeverConnects()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SqlSystemSmrTransferOriginal.CaptureAsync("must not connect", 7, cts.Token));
    }

    [Fact]
    public void LinkedSingleSystemPreviewWriteAndReadbackUseSameOwnedRoute()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.ScopedStructure.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("SqlSystemSmrTransferOriginal.SupportsDirectOwner(context.Identity)", source);
        Assert.Contains("legalDirect: context.Identity.Kind is \"main\" or \"dop\"", source);
        Assert.Contains("captured.Original.Identity.LegalOwner != context.Identity", source);
        Assert.Contains("legalDirect: smr.IsLegalDirect", source);
        var db = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var read = File.ReadAllText(Path.Combine(db, "SqlSystemSmrTransfer.cs"));
        Assert.Contains("legalDocument: legalDirect", read);
        Assert.Contains("d.stage_of=c.id OR d.stage_of=c.base_contract_id", read);
        Assert.Contains("|| identity.LegalHasActs", read);
        var command = File.ReadAllText(Path.Combine(db, "SqlSystemSmrTransferCommand.cs"));
        Assert.Contains("final.Entries.Single().LegalFinancialCollateral != legalMoney", command);
        Assert.Contains("SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive", command);
    }

    [Theory]
    [InlineData("kp", null, null, null, false, true)]
    [InlineData("main", 11L, null, null, false, true)]
    [InlineData("dop", 11L, 10L, null, false, true)]
    [InlineData("dop", null, 10L, null, false, false)]
    [InlineData("dop", 11L, null, null, false, false)]
    [InlineData("dop", 11L, 10L, 18L, false, false)]
    [InlineData("main", 11L, null, null, true, false)]
    public void DirectOwnerDistinguishesLegalAnnexFromPhysicalStage(string kind, long? agreement,
        long? parent, long? stage, bool locked, bool supported)
    {
        var owner = new SqlSectionIdentity(42, 4, Guid.NewGuid(), "", kind, null,
            agreement, parent, "", null, "T-1", null, locked, true, stage);
        Assert.Equal(supported, SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner));
    }

    [Fact]
    public void LegalFinancialEvidenceDistinguishesRawCompensatingAndBaseChanges()
    {
        var exact = ReadBasis(2d, 6d, 25d);
        Assert.Equal(exact, ReadBasis(2d, 6d, 25d));
        Assert.NotEqual(exact, ReadBasis(3d, 5d, 25d)); // unchanged aggregate
        Assert.NotEqual(exact, ReadBasis(2d, 6d, Math.BitIncrement(25d)));
        Assert.NotEqual(ReadBasis(2d, 6d, 0d), ReadBasis(2d, 6d, null));
        Assert.Throws<SqlWriteDependencyException>(() => ReadBasis(2d, 6d, 25d, owner: 999));
        Assert.Throws<SqlWriteDependencyException>(() => ReadBasis(2d, 6d, 25d, duplicate: true));
    }

    private static string ReadBasis(double first, double second, double? baseAmount, long owner = 42, bool duplicate = false)
    {
        static DataTable Columns(params Type[] types)
        {
            var table = new DataTable();
            foreach (var type in types) table.Columns.Add(null, type);
            return table;
        }
        var document = Columns([typeof(long), typeof(bool), typeof(string), ..Enumerable.Repeat(typeof(double), 10)]);
        document.Rows.Add(10L, false, "systems", (object?)baseAmount ?? DBNull.Value,
            1d, 1d, 1d, 1d, 1d, 1d, 1d, 1d, 1d);
        var systems = Columns(typeof(long), typeof(long), typeof(double));
        systems.Rows.Add(10L, 8L, 0d);
        systems.Rows.Add(owner, 12L, first);
        systems.Rows.Add(owner, duplicate ? 12L : 13L, second);
        using var reader = new DataTableReader([document, systems]);
        return SqlSystemSmrTransfer.ReadLegalFinancialCollateral(reader, 42, 10);
    }
}
