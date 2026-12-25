using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSystemSmrTransferTests
{
    [Fact]
    public void NativeSourceProofDistinguishesCompensatingChangesAndLargeNativeInputs()
    {
        string Proof(double first, double second, int count = 2, string? note = null)
        {
            using var table = new DataTable();
            table.Columns.Add("id", typeof(long));
            table.Columns.Add("qty", typeof(double));
            table.Columns.Add("note", typeof(string));
            for (var i = 0; i < count; i++)
                table.Rows.Add((long)i + 1, i == 0 ? first : second, (object?)note ?? DBNull.Value);
            using var reader = table.CreateDataReader();
            return SqlSystemSmrTransfer.ReadNativeProof(reader, [3]);
        }
        Assert.NotEqual(Proof(2, 6), Proof(3, 5)); // same sum, different original
        Assert.NotEqual(Proof(2, 6), Proof(Math.BitIncrement(2d), 6));
        Assert.NotEqual(Proof(2, 6), Proof(2, 6, note: ""));
        Assert.Equal(Proof(2, 6, 513), Proof(2, 6, 513));
        Assert.NotEqual(Proof(2, 6, 513), Proof(2, 6, 512));
        var longNote = new string('n', 40000);
        Assert.Equal(Proof(2, 6, note: longNote), Proof(2, 6, note: longNote));
        Assert.NotEqual(Proof(2, 6, note: longNote), Proof(2, 6, note: longNote + " "));
    }

    [Fact]
    public void NativeProofRejectsMissingAndUnexpectedResultSets()
    {
        using var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Rows.Add(1L);
        using (var missing = table.CreateDataReader())
            Assert.Throws<InvalidDataException>(() => SqlSystemSmrTransfer.ReadNativeProof(missing, [1, 1]));
        using var extra = new DataTableReader([table, table.Copy()]);
        Assert.Throws<InvalidDataException>(() => SqlSystemSmrTransfer.ReadNativeProof(extra, [1]));
    }

    [Theory]
    [InlineData("kp")]
    [InlineData("main")]
    [InlineData("dop")]
    public void SystemAmountsAdmitVerifiedStageOwnersWithoutGrantingStructuralRights(string parentKind)
    {
        var owner = new SqlSectionIdentity(42, 4, Guid.NewGuid(), "dns", "kp", null, 11, null,
            "", null, "", null, false, true, 18, parentKind);
        Assert.True(SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner));
        Assert.False(SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner with { Locked = true }));
        Assert.False(SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner with { ParentKind = null }));
    }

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

    [Fact]
    public void VerifiedAggregateTerminalReusesCalculatedAmountsButReadsAllActualNativeValues()
    {
        var retained=new SqlSystemSmrTransfer.Entry[]{
            new(1,12.34m,SqlWriteValue.From((object?)null)),
            new(3,56.78m,SqlWriteValue.From(6d))};
        (SqlSystemSmrTransfer.Entry[] Entries,string Proof) Read(params (long Id,double? Amount)[] rows)
        {
            using var table=new DataTable();
            table.Columns.Add("id",typeof(long));
            table.Columns.Add("amount",typeof(double));
            foreach(var (id,amount) in rows)table.Rows.Add(id,(object?)amount??DBNull.Value);
            using var reader=table.CreateDataReader();
            return SqlSystemSmrTransfer.ReadVerifiedAggregateAmounts(reader,retained);
        }
        var actual=Read((1,0d),(2,null),(3,Math.BitIncrement(6d)),(4,17d));
        Assert.Equal(retained.Select(e=>e.Amount),actual.Entries.Select(e=>e.Amount));
        Assert.Equal(SqlWriteValue.From(0d),actual.Entries[0].Original);
        Assert.Equal(SqlWriteValue.From(Math.BitIncrement(6d)),actual.Entries[1].Original);
        Assert.Equal(AmountProof([(1,0d),(2,null),(3,Math.BitIncrement(6d)),(4,17d)],1,3),actual.Proof);
        // Receipt values change independently of the preserved untargeted digest.
        var inverse=Read((1,null),(2,null),(3,6d),(4,17d));
        Assert.Equal(actual.Proof,inverse.Proof);
        Assert.Equal(retained.Select(e=>e.Original),inverse.Entries.Select(e=>e.Original));
        Assert.NotEqual(actual.Proof,Read((1,0d),(2,0d),(3,6d),(4,17d)).Proof);
        Assert.NotEqual(actual.Proof,Read((1,0d),(2,null),(3,6d),(4,Math.BitIncrement(17d))).Proof);
        Assert.Throws<SqlWriteDependencyException>(()=>Read((1,0d),(2,null),(4,17d)));
        Assert.Throws<InvalidDataException>(()=>Read((1,0d),(1,0d),(3,6d)));
    }

    [Fact]
    public void ConfirmedOrdinarySystemReadbackRequiresSameNativeSourceAndOwnSystemsModeReceipt()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(42,4,epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        SqlSystemSmrTransferOriginal Original(SqlSectionIdentity identity,string mode="systems",string? source="exact-native-proof",bool acts=false,bool stageGroup=false)
        {
            var articles=Enum.GetValues<SqlTotalsArticle>().Select(_=>V(null)).ToArray();
            var article=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(flags).Single().Invoke(
                [42L,4L,epoch,V("kp"),articles,V(identity.Locked),V(mode),true,null,identity,acts,stageGroup,false,false]);
            return (SqlSystemSmrTransferOriginal)typeof(SqlSystemSmrTransferOriginal).GetConstructors(flags).Single().Invoke(
                [article,new SqlSystemSmrTransfer.Entry[]{new(5,12m,V(null))},null,null,source,null]);
        }
        SqlSystemSmrTransferCommand Command(SqlSystemSmrTransferOriginal original)=>
            SqlSystemSmrTransferCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,Guid.NewGuid());
        SqlWriteReceipt Receipt(SqlSystemSmrTransferCommand cmd)=>new(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var cursor=new SqlWriteFeedCursor(epoch,7,1,11);
        var original=Original(owner);var command=Command(original);var receipt=Receipt(command);
        Assert.True(command.CanReuseConfirmedAggregate(nonce,cursor,session,receipt));
        Assert.False(command.CanReuseConfirmedAggregate(nonce,cursor,Guid.NewGuid(),receipt));
        Assert.False(command.CanReuseConfirmedAggregate(Guid.NewGuid().ToString("N"),cursor,session,receipt));
        Assert.False(command.CanReuseConfirmedAggregate(nonce,new(Guid.NewGuid(),7,1,11),session,receipt));
        Assert.False(command.CanReuseConfirmedAggregate(nonce,cursor,session,Receipt(Command(original))));
        var nonSystem=Command(Original(owner,"pos"));
        Assert.False(nonSystem.CanReuseConfirmedAggregate(nonce,cursor,session,Receipt(nonSystem)));
        var companyOwner=owner with {CompanyId=9};
        var companyOriginal=Original(companyOwner);var company=Command(companyOriginal);
        Assert.False(companyOriginal.OrdinarySystemsAggregate);
        Assert.True(companyOriginal.CompanySystemsAggregate);
        Assert.True(company.CanReuseConfirmedAggregate(nonce,cursor,session,Receipt(company)));
        Assert.False(company.CanReuseConfirmedAggregate(nonce,cursor,session,receipt));
        Assert.True(companyOriginal.MatchesReadbackSystemsOwner(Original(companyOwner).Identity));
        Assert.False(companyOriginal.MatchesReadbackSystemsOwner(original.Identity));
        Assert.False(companyOriginal.MatchesReadbackSystemsOwner(Original(companyOwner with {CompanyId=8}).Identity));
        Assert.False(Original(companyOwner with {Locked=true}).CompanySystemsAggregate);
        Assert.False(Original(companyOwner with {StageOf=2}).CompanySystemsAggregate);
        Assert.False(Original(companyOwner with {AgreementId=3}).CompanySystemsAggregate);
        Assert.False(Original(companyOwner with {BaseContractId=4}).CompanySystemsAggregate);
        Assert.False(Original(companyOwner with {AnnexNumber="2"}).CompanySystemsAggregate);
        Assert.False(Original(companyOwner,mode:"sum").CompanySystemsAggregate);
        Assert.False(Original(companyOwner,acts:true).CompanySystemsAggregate);
        Assert.False(Original(companyOwner,stageGroup:true).CompanySystemsAggregate);
        Assert.False(Original(companyOwner,source:null).CompanySystemsAggregate);
        Assert.False(Original(owner with {Locked=true}).OrdinarySystemsAggregate);
        Assert.False(Original(owner with {StageOf=2}).OrdinarySystemsAggregate);
        Assert.False(Original(owner,acts:true).OrdinarySystemsAggregate);
        Assert.False(Original(owner,stageGroup:true).OrdinarySystemsAggregate);
        Assert.False(Original(owner,source:null).OrdinarySystemsAggregate);
        Assert.False(original.SameSource(Original(owner,source:"different-native-proof")));

        DirectoryInfo? root=new(AppContext.BaseDirectory);
        const string relative="src/GmcSmeta.Core/Db/SqlSystemSmrTransfer.cs";
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        Assert.NotNull(root);
        var read=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.Contains("readbackAggregate is not null ? AmountWitnessSql",read);
        Assert.Contains("var captureSource = schema32Fixture && directSystemId is null && verifiedAggregate is null",read);
        var branch=read.Split("if (readbackAggregate is not null)",StringSplitOptions.None)[1];
        Assert.Contains("ReadVerifiedAggregateAmounts(reader, readbackAggregate.Entries, token)",branch);
        Assert.Contains("ReadNativeProof(reader, [7], token)",branch);
        Assert.Contains("!readbackAggregate.MatchesReadbackSystemsOwner(identity)",branch);
        var writer=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlSystemSmrTransferCommand.cs"));
        Assert.Contains("Identity.SameIdentity(current) && (OrdinarySystemsAggregate && OrdinarySystemsOwner(current)",writer);
        Assert.Contains("CompanySystemsAggregate && CompanySystemsOwner(current)",writer);
        Assert.Contains("SqlTotalsArticleCommand.CompanyClientReadback(owner)",writer);
        Assert.Contains("companyQuantitiesCurrent!()",writer);
        Assert.Contains("source != readbackAggregate.SourceProof",branch);
        var app=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.App/EstimateView.ScopedStructure.cs"));
        Assert.Contains("smr.TryReadConfirmedAggregate(conn,tx,contractId,cursor,ct,own.Receipt,own.Nonce,own.Session)",app);
        Assert.Contains("current ??= SqlSystemSmrTransferOriginal.Read(conn, tx, contractId, ct",app);
        Assert.Contains("if (!smr.MatchesReadbackScope(current)) return null;",app);
    }
    [Fact]
    public void OwnedAggregateReuseFollowsJournalAndFullIndependentPreservation()
    {
        const string relative="src/GmcSmeta.Core/Db/SqlSystemSmrTransferCommand.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        Assert.NotNull(root);
        var command=File.ReadAllText(Path.Combine(root!.FullName,relative));
        var bulk=command.Split("private SqlWriteReceipt ApplyCore",StringSplitOptions.None)[1]
            .Split("private SqlWriteReceipt ApplyDirect",StringSplitOptions.None)[0];
        var journal=bulk.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)",StringComparison.Ordinal);
        var preserved=bulk.IndexOf("RequirePreservation();",journal,StringComparison.Ordinal);
        var terminal=bulk.IndexOf("verifiedAggregate: retained is not null ? current : null",StringComparison.Ordinal);
        Assert.True(journal>=0 && journal<preserved && preserved<terminal);
        Assert.Contains("ReadRetainedProof(conn, tx, current.Identity, DirectSystemId)",bulk);
        Assert.Contains("ReadPeerProof(conn, tx, current.Identity)",bulk);
        Assert.Contains("!current.SameSource(final)",bulk);
        Assert.Contains("!value.Equals(change.After)",bulk);
        var source=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlSystemSmrTransfer.cs"));
        Assert.Contains("verifiedAggregate is not null ? AmountWitnessSql",source);
        Assert.Contains("captureUntargetedAmounts && verifiedAggregate is null",source);
        Assert.Contains("schema32Fixture && directSystemId is null && verifiedAggregate is null",source);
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
        Assert.Contains("source.contract_id=c.stage_of", directSql);
        Assert.Contains("source_system.contract_id=c.stage_of", directSql);
        Assert.Contains("child.stage_of IS NULL OR child.stage_of<>c.id", directSql);
        Assert.Contains("a.contract_id<>c.id", directSql);
        Assert.Contains("sy.parent_id IS NULL OR EXISTS", directSql);
        Assert.DoesNotContain("AND sy.stage_sys_src IS NULL", directSql);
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
        Assert.Contains("SqlTotalsArticleOriginal.SmrOwnerSql(includeTransportNote)", read);
        Assert.Contains("d.stage_of=c.id OR d.stage_of=c.base_contract_id", read);
        Assert.Contains("owner.StageOf is null && identity.StageGroupAllocated", read);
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
