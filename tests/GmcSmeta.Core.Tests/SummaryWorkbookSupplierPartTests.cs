using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryWorkbookSupplierPartTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private const string Name = "Approved supply";
    private readonly Guid epoch = Guid.NewGuid(), session = Guid.NewGuid();

    private SqlMaterialSupplierAbsence Missing(long id) =>
        new(1, id, epoch, 8, 9, null, $"Pipe {id}", "m", false, null, null) { OrdinaryRootForm = "kp" };

    private static SqlWriteExecutionResult Confirm(SqlWriteIntent intent, byte[] payload) => new(
        SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(intent,
            intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) { GeneratedIdentity = payload });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void FirstProcurementsCarryExactOrderedIdsAndSupplierThroughOnlyConfirmedParent(bool known, bool batch)
    {
        var choice = new SqlSupplierChoice(55, Name, epoch);
        var native = new SqlServerSuppliers.Identity(choice.Id, choice.Name);
        var command = batch
            ? SqlMaterialSupplierCreateCommand.CreateSummaryBatch(Nonce, [(Missing(17), (long?)null), (Missing(11), 4L)],
                known ? choice : null, Name, Guid.NewGuid(), session)
            : SqlMaterialSupplierCreateCommand.CreateSummary(Nonce, Missing(11), 4L, known ? choice : null,
                Name, Guid.NewGuid(), session);
        var part = command.AsWorkbookPart();
        Assert.Equal(SqlSummaryWorkbookPartKind.Supplier, part.PartKind);
        Assert.Equal(Nonce, part.Nonce);
        Assert.Equal(1L, part.ContractId);
        Assert.Same(command.Intent, part.Intent);
        Assert.Equal(batch ? new long[]{11,17} : [11L], part.PositionIds.ToArray());
        var proofs = part.PositionIds.Select(id => new SqlMaterialSupplierCreateCommand.CreatedProof(
            id + 200, new DateTime(125000 + id), "operator", native)).ToArray();
        var payload = batch ? command.EncodeBatchProof(proofs) : command.EncodeProof(part.Intent, proofs[0]);
        Assert.Equal(payload.Length, part.ArtifactBytes);
        Assert.Equal(proofs, command.DecodeWorkbookArtifact(payload, new(part.Intent)));
        var confirmed = Confirm(part.Intent, payload);
        var inverse = part.CreateInverse(session, confirmed, Guid.NewGuid());
        Assert.Equal(part.ArtifactBytes, inverse.ArtifactBytes);
        Assert.Equal(part.PositionIds.ToArray(), inverse.PositionIds.ToArray());
        Assert.All(inverse.Intent.Changes, change =>
        {
            var forward = Assert.Single(part.Intent.Changes, c => c.Target == change.Target);
            Assert.Equal(forward.Desired, change.Expected);
            Assert.Equal(forward.Expected, change.Desired);
        });
        Assert.Throws<InvalidOperationException>(() => part.CreateInverse(session,
            new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => part.CreateInverse(Guid.NewGuid(), confirmed, Guid.NewGuid()));

        // The outer command cannot use another part's bytes or crop the native touch.
        var foreign = SqlMaterialSupplierCreateCommand.CreateSummary(Nonce, Missing(11), 4L, known ? choice : null,
            Name, Guid.NewGuid(), session);
        var wrong = batch ? payload[..^1] : foreign.EncodeProof(foreign.Intent, proofs[0]);
        Assert.Throws<InvalidDataException>(() => part.CreateInverse(session, Confirm(part.Intent, wrong), Guid.NewGuid()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MixedCreationRetainsExactFactAndCannotClaimAnAlreadyOwnedProcurementId(bool known)
    {
        var first = ScopedSummarySupplierSelectionTests.Original(epoch, 2, 33, "buy");
        var fact = new SqlProcurementFieldCommand.SummaryFactWitness(2, first.ProcurementId, 17.25);
        var choice = new SqlSupplierChoice(55, Name, epoch);
        var command = SqlMaterialSupplierCreateCommand.AssignSummaryMixed(Nonce, [first], [(Missing(27), 8L)],
            known ? choice : null, Name, Guid.NewGuid(), session, exactFacts: [fact]);
        var part = command.AsWorkbookPart();
        Assert.Equal(new long[] {2,27}, part.PositionIds.ToArray());
        var native = new SqlServerSuppliers.Identity(choice.Id, choice.Name);
        var created = new SqlMaterialSupplierCreateCommand.CreatedProof(327, new DateTime(123456), "operator", native);
        var own = Confirm(part.Intent, command.EncodeBatchProof([created]));
        var inverse = part.CreateInverse(session, own, Guid.NewGuid());
        var exactFact = Assert.Single(part.Intent.Expectations, c => c.Target.Entity == SqlWriteEntity.Procurement &&
            c.Target.Id == first.ProcurementId && c.Target.Field == "cost_price");
        Assert.Contains(exactFact, inverse.Intent.Expectations);
        var alias = command.EncodeBatchProof([created with { Id = first.ProcurementId }]);
        Assert.Throws<InvalidDataException>(() => part.CreateInverse(session, Confirm(part.Intent, alias), Guid.NewGuid()));
    }

    [Fact]
    public void ExistingReassignmentNeverClaimsCreationOrAnotherProcurementsTouch()
    {
        var row = ScopedSummarySupplierSelectionTests.Original(epoch, 2, 33, "buy");
        var command = SqlMaterialSupplierCreateCommand.ReassignSummaryByName(Nonce, row, Name, Guid.NewGuid(), session);
        var part = command.AsWorkbookPart();
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(row.ProcurementId, default, "", new(55,Name));
        var inverse = part.CreateInverse(session, Confirm(part.Intent, command.EncodeProof(part.Intent, proof)), Guid.NewGuid());
        Assert.Equal(new long[] {row.PositionId}, inverse.PositionIds.ToArray());
        foreach (var alien in new[] {proof with { Id = 991 }, proof with { UpdatedBy = "another writer" } })
            Assert.Throws<InvalidDataException>(() => part.CreateInverse(session,
                Confirm(part.Intent, command.EncodeProof(part.Intent, alien)), Guid.NewGuid()));
        var material = SqlMaterialSupplierCreateCommand.CreateByName(Nonce, Missing(27), Name, Guid.NewGuid(), session);
        Assert.Throws<SqlWriteDependencyException>(() => material.AsWorkbookPart());
    }
}
