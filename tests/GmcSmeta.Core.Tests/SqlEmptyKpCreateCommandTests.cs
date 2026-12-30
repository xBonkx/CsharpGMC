using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlEmptyKpCreateCommandTests
{
    [Fact]
    public void EmptyKpProvesGeneratedIdentityAfterReceiptWithoutUsingLegacyOrExcel()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string db = "src/GmcSmeta.Core/Db";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, db, "SqlServerWorkspace.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root!.FullName, db, "SqlEmptyKpCreateCommand.cs");
        Assert.True(File.Exists(path), "There is no dedicated scoped empty-KP writer.");
        var code = File.ReadAllText(path);
        var apply = code.Split("internal SqlWriteReceipt ApplyAndRecord(", StringSplitOptions.None)[1]
            .Split("internal Task<PublishedResult> ReadConfirmedAsync(", StringSplitOptions.None)[0];
        var insert = apply.IndexOf("InsertEmptyContract(", StringComparison.Ordinal);
        var journal = apply.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        var verify = apply.IndexOf("VerifyCreatedContract(", StringComparison.Ordinal);
        var confirm = apply.IndexOf("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), SqlWriteGeneratedIds.PayloadBytes(1), default)", StringComparison.Ordinal);
        Assert.True(insert >= 0 && insert < journal && journal < verify && verify < confirm);
        Assert.Contains("DecodeConfirmedId(SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), SqlWriteGeneratedIds.PayloadBytes(1), token), ack.GeneratedIdentity)", code);
        Assert.DoesNotContain("SqlWriteGeneratedIds.Read(conn", code);
        Assert.Equal(2, code.Split("SqlWriteGeneratedIds.IsFixtureColumnInstalled(").Length - 1);
        Assert.Contains("!generated.AsSpan().SequenceEqual(stored)", apply);
        Assert.DoesNotContain("CheckRevision", code);
        Assert.DoesNotContain("BumpRevision", code);
        Assert.DoesNotContain("SqlServerExcelImport", code);
        Assert.DoesNotContain("c.agreement_id IS NULL", code);
        Assert.Contains("navigation.Documents.Single(d => d.Id == id).LegalIdentity?.AgreementId", code);
    }

    private static readonly SqlServerWorkspace.NewContractData Request = new("kp", "", "", "Новый", null, null);
    private static readonly SqlWriteFeedCursor Cursor = new(Guid.NewGuid(), 8, 1, 2);
    private static readonly string Nonce = Guid.NewGuid().ToString("N");
    private static readonly Guid Operation = Guid.NewGuid(), Owner = Guid.NewGuid();

    private static SqlEmptyKpCreateCommand.Basis Original() =>
        new(15, "Объект", "", [new(10, -1, null), new(13, 3, 5)],
            [new(new(5, "ООО", 20m), 20d), new(new(9, "АО", 22m), 22d)], Cursor);

    [Fact]
    public void EmptyAnnexRequiresTheSelectedAgreementAndAnExactCompanyAndFolder()
    {
        var basis = Original() with
        {
            Agreement = new(new(12, 15, "52_Н", "26.11.2026", 5, false), new(5, "ООО", 20m), "native") { NativeVat = 20d },
            LegalMembers = [13]
        };
        var input = new SqlServerWorkspace.NewContractData("main", "52_Н", "26.11.2026", "Проект", 5, null)
            { AgreementId = 12, AnnexNumber = "2" };
        SqlEmptyKpCreateCommand Create(SqlServerWorkspace.NewContractData value) => new(Nonce, basis, value, Operation, Owner);
        var command = Create(input);
        _ = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(5, command.PrepareScope(command.Intent).Requests.Count);
        Assert.NotEqual(command.Intent.RequestFingerprint, Create(input with { AnnexNumber = "3" }).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Create(input with { AgreementId = 13 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(input with { Number = "Другой" }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(input with { CompanyId = 9 }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(input with { BaseContractId = 10 }));
        Assert.Throws<SqlWriteDependencyException>(() => new SqlEmptyKpCreateCommand(Nonce, Original(), input, Operation, Owner));
    }

    [Fact]
    public void CopyAnnexBindsSourceAndLegalMembersWithoutChangingTheOriginal()
    {
        var basis = Original() with
        {
            Agreement = new(new(12, 15, "52_Н", "26.11.2026", 5, false), new(5, "ООО", 20m), "native") { NativeVat = 20d },
            LegalMembers = [13]
        };
        var doc = new GmcSmeta.Core.Domain.DocRow(13, 15, "main", "Приложение", "№1", "Проект", "52_Н", "26.11.2026", false, 0, 0, 0, 125)
            { CompanyId = 5, LegalIdentity = new(12, true, "52_Н", "26.11.2026", 5, "1") };
        var source = new SqlKpCopySourceSnapshot.Evidence(Nonce, 15, 13, Cursor, "source", Annex: SqlKpCopyCommand.AnnexIdentity(doc));
        var original = new SqlKpCopyCommand.Basis(source, basis, doc);
        var input = new SqlServerWorkspace.NewContractData("main", "52_Н", "26.11.2026", "Копия", 5, null)
            { AgreementId = 12, AnnexNumber = "2" };
        SqlKpCopyCommand Create(SqlKpCopyCommand.Basis data) => new(Nonce, data, input, Operation, Owner);
        var command = Create(original);
        _ = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(9, command.PrepareScope(command.Intent).Requests.Count);
        Assert.NotEqual(command.Intent.RequestFingerprint,
            Create(original with { Source = source with { NativeDigest = "other" } }).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Create(original with { Destination = basis with { LegalMembers = [] } }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(original with { SourceDocument = doc with { CompanyId = 9 } }));
        Assert.Throws<SqlWriteDependencyException>(() => Create(original with { Source = source with { FullId = 10 } }));
    }

    [Fact]
    public void CanConfirmExactOwnGeneratedIdAfterJournalOnlyRecoveryWithoutAckPayload()
    {
        var command = new SqlEmptyKpCreateCommand(Nonce, Original(), Request, Operation, Owner);
        // An ID from another table can have the same numeric value as the owner.
        var payload = SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [15]);
        Assert.Equal(15, command.DecodeConfirmedId(payload, acknowledged: null));
        Assert.Equal(15, command.DecodeConfirmedId(payload, payload));
        var otherId = SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [16]);
        var otherOwner = SqlWriteGeneratedIds.Encode(command.Intent, Guid.NewGuid().ToString("N"), [15]);
        var other = new SqlEmptyKpCreateCommand(Nonce, Original(), Request with { Name = "Чужой" }, Operation, Owner);
        Assert.Throws<InvalidDataException>(() => command.DecodeConfirmedId(payload, otherId));
        Assert.Throws<InvalidDataException>(() => command.DecodeConfirmedId(otherOwner, null));
        Assert.Throws<InvalidDataException>(() => other.DecodeConfirmedId(payload, null));
        Assert.Throws<InvalidDataException>(() => command.DecodeConfirmedId(null, payload));
        var range = SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [(long)int.MaxValue + 1]);
        Assert.Throws<InvalidDataException>(() => command.DecodeConfirmedId(range, null));
    }

    [Fact]
    public void MembershipAllowsOnlyTheOwnNewIdAndKeepsExactOwnerAndPriorOrder()
    {
        var basis = Original();
        var added = new SqlEmptyKpCreateCommand.Member(15, 4, 9);
        var actual = basis with { Members = [..basis.Members, added] };
        Assert.True(SqlEmptyKpCreateCommand.MatchesMembership(basis, basis));
        Assert.True(SqlEmptyKpCreateCommand.MatchesMembership(basis, actual, added));
        Assert.False(SqlEmptyKpCreateCommand.MatchesMembership(basis, actual));
        Assert.False(SqlEmptyKpCreateCommand.MatchesMembership(basis, basis, added));
        Assert.False(SqlEmptyKpCreateCommand.MatchesMembership(basis, actual with { Name = basis.Name + " " }, added));
        Assert.False(SqlEmptyKpCreateCommand.MatchesMembership(basis, actual with { Form = null }, added));
        Assert.False(SqlEmptyKpCreateCommand.MatchesMembership(basis, actual with { Members = [basis.Members[0] with { Order = 0 }, basis.Members[1], added] }, added));
        Assert.False(SqlEmptyKpCreateCommand.MatchesMembership(basis, actual with { Members = [..actual.Members, added with { CompanyId = 5 }] }, added));
        Assert.False(SqlEmptyKpCreateCommand.MatchesMembership(basis, actual with { Members = [..basis.Members, added with { CompanyId = null }] }, added));
    }

    [Fact]
    public void RejectsLinkedAndSpecialRequestsAndBindsChosenNativeCompanyToIntent()
    {
        var basis = Original();
        SqlEmptyKpCreateCommand Build(SqlServerWorkspace.NewContractData request, SqlEmptyKpCreateCommand.Basis b) =>
            new(Nonce, b, request, Operation, Owner);
        Assert.Equal(5, basis.DefaultCompanyId);
        Assert.Throws<SqlWriteDependencyException>(() => Build(Request with { BaseContractId = 13 }, basis));
        Assert.Throws<SqlWriteDependencyException>(() => Build(Request with { Kind = "main" }, basis));
        Assert.Throws<SqlWriteDependencyException>(() => Build(Request with { AgreementId = 25 }, basis));
        Assert.Throws<SqlWriteDependencyException>(() => Build(Request, basis with { Form = "dns" }));
        Assert.Throws<SqlWriteDependencyException>(() => Build(Request with { CompanyId = 99 }, basis));
        var a = Build(Request with { CompanyId = 9 }, basis);
        var b = Build(Request with { CompanyId = 5 }, basis);
        var c = Build(Request with { CompanyId = 9 }, basis with
        { NativeCompanies = [new(new(9, "АО", 22m), Math.BitIncrement(22d))] });
        Assert.NotEqual(a.Intent.RequestFingerprint, b.Intent.RequestFingerprint);
        Assert.NotEqual(a.Intent.RequestFingerprint, c.Intent.RequestFingerprint);
        Assert.Contains(a.PrepareScope(a.Intent).Requests,
            request => request.Key == new SqlWriteScopeKey(SqlWriteEntity.Object, 15, SqlWriteScopeRole.Membership) &&
                request.Mode == SqlWriteLockMode.Exclusive);
    }

    [Fact]
    public void MembershipBudgetReservesOneSlotForTheNewDocument()
    {
        var basis = Original() with
        { Members = Enumerable.Range(1, 512).Select(i => new SqlEmptyKpCreateCommand.Member(i, i, null)).ToArray() };
        Assert.Throws<SqlWriteDependencyException>(() => new SqlEmptyKpCreateCommand(Nonce, basis, Request, Operation, Owner));
        var withinBudget = basis with { Members = basis.Members.Take(511).ToArray() };
        Assert.NotNull(new SqlEmptyKpCreateCommand(Nonce, withinBudget, Request, Operation, Owner));
    }

    [Fact]
    public void RefusesAnotherOperationOrSessionEvenWithIdenticalFields()
    {
        var basis = Original();
        var command = new SqlEmptyKpCreateCommand(Nonce, basis, Request, Operation, Owner);
        var otherOp = new SqlEmptyKpCreateCommand(Nonce, basis, Request, Guid.NewGuid(), Owner);
        var otherSession = new SqlEmptyKpCreateCommand(Nonce, basis, Request, Operation, Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => command.PrepareScope(otherOp.Intent));
        Assert.Throws<ArgumentException>(() => command.PrepareScope(otherSession.Intent));
    }
}
