using System.Data;
using GmcSmeta.Core.Db;
using static GmcSmeta.Core.Db.SqlServerWorkspace;

namespace GmcSmeta.Core.Tests;

public sealed class ContractTransferPolicyTests
{
    [Fact]
    public void MainAndLinkedAgreementsAccepted() =>
        ValidateTransferGroup(1,new TransferDocument[]{new(1,10,"main",null),new(2,10,"dop",null)});

    [Theory]
    [InlineData(11,"dop",null)]
    [InlineData(10,"kp",null)]
    [InlineData(10,"dop",9L)]
    public void CrossObjectWrongKindOrExternalStageRejected(long obj,string kind,long? stage) =>
        Assert.Throws<InvalidOperationException>(()=>ValidateTransferGroup(1,
            new TransferDocument[]{new(1,10,"main",null),new(2,obj,kind,stage)}));

    [Fact]
    public void SameActiveLegalIdentityAccepted() =>
        Assert.Equal(42L,ValidateTransferLegalGroup(new long?[]{42,42},new long[]{42,43}));

    [Theory]
    [InlineData(null,42L)]
    [InlineData(42L,null)]
    [InlineData(42L,43L)]
    [InlineData(99L,99L)]
    public void MissingMixedOrForeignLegalIdentityRejected(long? first,long? second) =>
        Assert.Throws<InvalidOperationException>(()=>ValidateTransferLegalGroup(new[]{first,second},new long[]{42,43}));

    [Theory]
    [InlineData(1,false)]
    [InlineData(2,false)]
    [InlineData(0,true)]
    public void ExistingDestinationOrLegalFilesCannotBeSilentlyReassigned(int count,bool files) =>
        Assert.Throws<InvalidOperationException>(()=>SqlServerAgreements.ValidateTransferDestination(count,files));

    [Fact]
    public void TransferCoverageRequiresEntireLegalGroup()
    {
        ValidateTransferCoverage(new long[] { 1, 2 }, new long[] { 2, 1 });
        Assert.Throws<InvalidOperationException>(() => ValidateTransferCoverage(new long[] { 1 }, new long[] { 1, 2 }));
        Assert.Throws<InvalidOperationException>(() => ValidateTransferCoverage(new long[] { 1, 2 }, new long[] { 1 }));
        Assert.Throws<InvalidOperationException>(() => ValidateTransferCoverage(new long[] { 1, 1 }, new long[] { 1 }));
    }

    [Fact]
    public void EmptyDestinationWithoutLegalFilesAccepted() =>
        SqlServerAgreements.ValidateTransferDestination(0,false);

    [Fact]
    public void MoveProvesBothSidesAfterAuditAndRevision()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerWorkspace.ContractTransfer.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var writer = source.Split("public static void TransferContract(", StringSplitOptions.None)[1];
        var apply = writer.IndexOf("ApplyContractTransferInTransaction(", StringComparison.Ordinal);
        Assert.InRange(apply, writer.IndexOf("CheckRevision(conn,tx,expectedRevision);", StringComparison.Ordinal) + 1,
            writer.IndexOf("BumpRevision(conn,tx);", StringComparison.Ordinal) - 1);
        var body = source.Split("private static AppliedContractTransfer ApplyContractTransferInTransaction(", StringSplitOptions.None)[1];
        Assert.DoesNotContain("CheckRevision(", body);
        Assert.DoesNotContain("BumpRevision(", body);
        Assert.DoesNotContain("tx.Commit(", body);
        Assert.Contains("return new(contractId, sourceId, targetId, legal?.Id, targetLegal, expectedPostimage, legalProof);", body);
        var legal = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlServerAgreements.cs"))
            .Split("internal static long TransferTarget(", StringSplitOptions.None)[1];
        Assert.Contains("ValidateTransferDestination(", legal);
        Assert.Contains("Id=0,ObjectId=targetObject,Print=print},captureWithTrigger:true", legal);
        var proof = writer.IndexOf("VerifyTransferPostimage(", StringComparison.Ordinal);
        Assert.InRange(proof, writer.IndexOf("BumpRevision(conn,tx);", StringComparison.Ordinal) + 1,
            writer.IndexOf("tx.Commit();", StringComparison.Ordinal) - 1);
        Assert.Contains("o.id IN (@source,@target)", source);
        Assert.Contains("WHERE agreement_id=@sourceLegal", source);
        Assert.Contains("agreement_id=@targetLegal", source);
    }

    [Fact]
    public void MoveCarriesTheSameUnchangedNativeHeaderThroughItsBeforeAndTerminalGroupReadsOnly()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlServerWorkspace.ContractTransfer.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("var group=ReadTransferGroup(conn,tx,contractId,readLegal:readLegal,captureNativeHeader:true,bounded:owned is not null);", source);
        Assert.Contains("readLegal: sourceLegal.HasValue, validate: false, captureNativeHeader: true", source);
        Assert.Contains("(readLegal ? \",annex_number\" : \"\")", source);
        Assert.Contains("captureNativeHeader ? ReadTransferNativeHeader(r, readLegal ? 7 : 6, readLegal) : null", source);
        Assert.Contains(",number,[date],company_id,vat_rate,form,locked,locked_by,locked_at", source);
        var preview = source.Split("public static ContractTransferSnapshot DescribeContractTransfer(", StringSplitOptions.None)[1]
            .Split("internal static void RequireTransferDocumentPostimage(", StringSplitOptions.None)[0];
        Assert.Contains("var group=ReadTransferGroup(conn,tx,contractId,readLegal:readLegal);", preview);
        Assert.DoesNotContain("captureNativeHeader", preview);
        Assert.Contains("expectedPostimage.Add(doc with { ObjectId = targetId, Order = order, LegalId = targetLegal });", source);
    }

    [Fact]
    public void MovePostimageRejectsChangedOwnersLinksOrderAndMembership()
    {
        TransferDocument[] expected = [
            new(1, 21, "main", null) { Order = 10, LegalId = 50 },
            new(2, 21, "dop", null) { Order = 11, BaseContractId = 1, LegalId = 50 }
        ];
        RequireTransferDocumentPostimage(expected, [.. expected]);
        var dop = expected[1];
        TransferDocument[] mutations = [
            dop with { ObjectId = 20 }, dop with { Kind = "DOP" }, dop with { Order = 12 },
            dop with { StageOf = 1 }, dop with { BaseContractId = null }, dop with { LegalId = null }
        ];
        foreach (var changed in mutations)
            Assert.Throws<System.Data.DBConcurrencyException>(() =>
                RequireTransferDocumentPostimage(expected, [expected[0], changed]));
        Assert.Throws<System.Data.DBConcurrencyException>(() =>
            RequireTransferDocumentPostimage(expected, [expected[0]]));
        Assert.Throws<System.Data.DBConcurrencyException>(() =>
            RequireTransferDocumentPostimage(expected, [.. expected, dop with { Id = 3 }]));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public void MoveRejectsNativeHeaderDriftOnACapturedMemberInEitherSchemaProjection(int start)
    {
        const double nativeVat = 19.375;
        var lockedAt = new DateTime(2026, 12, 17, 1, 2, 3).AddTicks(17);
        object?[] values = ["01 ", "17.12.2026 ", null, nativeVat, "КП", false, "", lockedAt];
        var header = Read(values);
        Assert.Equal(SqlWriteValue.From("01 "), header.Number);
        Assert.Equal(SqlWriteValue.From("17.12.2026 "), header.Date);
        Assert.Equal(SqlWriteValue.From(null), header.Company);
        Assert.Equal(SqlWriteValue.From(nativeVat), header.Vat);
        Assert.Equal(SqlWriteValue.From("КП"), header.Form);
        Assert.Equal(SqlWriteValue.From(false), header.Locked);
        Assert.Equal(SqlWriteValue.From(""), header.LockedBy);
        Assert.Equal(SqlWriteValue.From(lockedAt), header.LockedAt);
        var main = new TransferDocument(10, 4, "main", null) { Order = 20 };
        var child = new TransferDocument(11, 4, "dop", null)
            { Order = 21, BaseContractId = 10, LegalId = start == 7 ? 78L : null, NativeHeader = header };
        RequireTransferDocumentPostimage([main, child], [main, child with { NativeHeader = Read(values) }]);
        foreach (var (ordinal, change) in new (int, object?)[]
        {
            (0, "01"), (1, "17.12.2026"), (2, 0L), (3, double.BitIncrement(nativeVat)), (3, null),
            (4, "КП "), (5, true), (6, null), (7, null), (7, lockedAt.AddTicks(1))
        })
        {
            var changed = (object?[])values.Clone();
            changed[ordinal] = change;
            Assert.Throws<DBConcurrencyException>(() =>
                RequireTransferDocumentPostimage([main, child], [main, child with { NativeHeader = Read(changed) }]));
        }

        TransferNativeHeader Read(object?[] row)
        {
            using var table = new DataTable();
            for (var i = 0; i < start; i++) table.Columns.Add($"prefix{i}", typeof(long));
            foreach (var type in new[] { typeof(string), typeof(string), typeof(long), typeof(double), typeof(string),
                         typeof(bool), typeof(string), typeof(DateTime) })
                table.Columns.Add($"field{table.Columns.Count}", type);
            table.Rows.Add(Enumerable.Repeat<object>(-1L, start).Concat(row.Select(v => v ?? DBNull.Value)).ToArray());
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            return ReadTransferNativeHeader(reader, start);
        }
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", null)]
    [InlineData("01 ", "01")]
    [InlineData("а", "А")]
    public void MoveRejectsChangedLegalAnnexNumberAfterBusinessAudit(string? before, string? after)
    {
        TransferNativeHeader Header(string? annex)
        {
            using var table = new DataTable();
            for (int i = 0; i < 16; ++i) table.Columns.Add($"f{i}", typeof(string));
            var values = Enumerable.Repeat<object>(DBNull.Value, 16).ToArray();
            values[^1] = (object?)annex ?? DBNull.Value;
            table.Rows.Add(values);
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            Assert.Throws<DataException>(() => ReadTransferNativeHeader(reader, 7, legalAnnex: false));
            return ReadTransferNativeHeader(reader, 7, legalAnnex: true);
        }

        var moved = new TransferDocument(10, 4, "main", null)
            { LegalId = 78L, Order = 20, NativeHeader = Header(before) };
        RequireTransferDocumentPostimage([moved], [moved with { NativeHeader = Header(before) }]);
        Assert.Throws<DBConcurrencyException>(() => RequireTransferDocumentPostimage(
            [moved], [moved with { NativeHeader = Header(after) }]));
    }

    [Fact]
    public void ProductionNeverOpened() =>
        Assert.Throws<InvalidOperationException>(()=>DescribeContractTransfer(
            "Server=localhost;Database=GmcSmetaPilot_Cutover_Production;Integrated Security=true",1));
}
