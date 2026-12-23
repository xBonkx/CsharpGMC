using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class SqlScopedSystemCopyTests
{
    [Fact]
    public void LocalCopyLayoutRejectsMissingForeignOrStagedMembersBeforeShowingRows()
    {
        EstimateRow Row(int id, bool header, int? parent = null) =>
            new(header ? RowKind.System : RowKind.Position,0,0,id,parent.HasValue,"","x","",1,2,2,null,false,"")
                { SystemId = 7, ParentPositionId = parent };
        var rows = new[] { Row(0,true), Row(10,false), Row(12,false,10) };
        Dictionary<int,(int,int?,int?,long?,bool?)> native = new()
            { [10]=(7,null,0,null,false), [12]=(7,10,1,null,false) };
        var snapshot = new EstimateDocument(33,"","","","","",0,false,false,"",1,2,rows,rows[1..],
            new(33,"","",0,0,0,0,0,0,2)) { NativeSectionOrders = new Dictionary<int,int?>{[7]=0},
                NativeSectionSources = new Dictionary<int,long?>{[7]=null}, NativePositionOrders=native };
        var shown = SqlSystemCopyCommand.CaptureDisplayed(snapshot,7);
        Assert.Equal(7, shown.Source);
        Assert.Equal(new SqlSystemCopyCommand.Position[]{new(10,null,0,7),new(12,10,1,7)}, shown.Positions);
        foreach (var edge in new (int,int?,int?,long?,bool?)[]{(7,99,1,null,false),(8,10,1,null,false),
                     (7,10,null,null,false),(7,10,1,1,false),(7,10,1,null,true)})
        {
            native[12] = edge;
            Assert.Throws<SqlWriteDependencyException>(() => SqlSystemCopyCommand.CaptureDisplayed(snapshot,7));
        }
        // Already captured layout is detached even if a different snapshot is subsequently published.
        Assert.Equal(new SqlSystemCopyCommand.Position(12,10,1,7), shown.Positions[1]);
    }

    [Fact]
    public void CopyDraftPrecedesSqlPreparationButRemovalKeepsItsExactOwnerThroughAdmission()
    {
        var route = AppResourceSource.ReadSource("EstimateView.ScopedSystemCopy.cs");
        var paint = route.IndexOf("try { display.Begin();",StringComparison.Ordinal);
        Assert.True(paint > route.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal) &&
            paint < route.IndexOf("await SqlSystemCopyCommand.CaptureAsync(",StringComparison.Ordinal));
        Assert.Contains("NotifyPendingCellOutcome(settle, outcome)",route);
        Assert.Contains("next.DisplayedRemoval(snapshot)",route);
        Assert.Contains("displayAccepted: HideOwnCopy, cellOutcome: RestoreOwnCopy",route);
        Assert.Contains("GridRowSequence.SameReferences(shown, kept)",route);
    }

    [Fact]
    public void UndoProvesIncomingLinksWithNativeLeadingIndexesWithoutChangingDatabasePermissions()
    {
        var sql = string.Join(' ', SqlKpCopyUndoSql.SchemaSql(systemOnly: true)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("OR fk.delete_referential_action NOT IN (0,1) OR", sql);
        Assert.Contains("OBJECT_ID(N'dbo.systems'),OBJECT_ID(N'dbo.positions')", sql);
        Assert.DoesNotContain("OBJECT_ID(N'dbo.contracts'),OBJECT_ID(N'dbo.systems')", sql);
        foreach (var column in new[] { "parent_id", "stage_sys_src", "contract_id" })
            Assert.Contains($"(N'systems',N'{column}')", sql);
        foreach (var column in new[] { "parent_id", "stage_src", "system_id" })
            Assert.Contains($"(N'positions',N'{column}')", sql);
        foreach (var table in new[] { "act_lines", "shipment_lines", "procurement", "movements" })
            Assert.Contains($"(N'{table}',N'position_id')", sql);
        Assert.Contains("wanted.tbl<>N'meta' AND c.system_type_id=TYPE_ID(N'bigint')", sql);
        Assert.DoesNotContain("(N'meta',N'key')", sql);
        Assert.Contains("(N'meta',N'key')", SqlKpCopyUndoSql.SchemaSql());
        Assert.DoesNotContain("GRANT ", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE ROLE", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OwnCopyRequiresDenseRootAndPreservesTheOrderOfEveryOtherSection()
    {
        Entry[] original = [new(1, null, 0), new(6, null, 1), new(7, 6, 2)];
        SqlSystemCopyCommand.RequireOriginalOrder(original, 1);
        Assert.Equal(new[]
        {
            original[0], new Entry(9, null, 1), original[1] with { Order = 2 }, original[2] with { Order = 3 }
        }, SqlSystemCopyCommand.OrderWithCopy(original,[new Entry(9,null,1)]));
        SqlSystemCopyCommand.RequireOriginalOrder(original, 6);
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlSystemCopyCommand.RequireOriginalOrder([original[0], original[1] with { Order = 10 }], 1));
    }

    [Fact]
    public void CopyOfSelectedSubsectionStaysUnderItsParentImmediatelyAfterTheSource()
    {
        Entry[] shown = [new(1, null, 0), new(6, 1, 1), new(7, 1, 2), new(4, null, 3)];
        SqlSystemCopyCommand.RequireOriginalOrder(shown, 6);
        Assert.Equal(new[]
        {
            shown[0], shown[1], new Entry(9, 1, 2), shown[2] with { Order = 3 }, shown[3] with { Order = 4 }
        }, SqlSystemCopyCommand.OrderWithCopy(shown,[new Entry(9,1,2)]));
        SqlSystemCopyCommand.RequireOriginalOrder(shown, 1);
        Assert.Throws<SqlWriteDependencyException>(() => SqlSystemCopyCommand.RequireOriginalOrder(
            [shown[0], shown[1], shown[2] with { ParentId = 6 }, shown[3]], 6));
    }

    [Fact]
    public void SubsectionCopyFingerprintPinsParentAndPeersEvenWithTheSameRanks()
    {
        const string nonce = "11111111111111111111111111111111";
        var owner = new SqlSectionIdentity(44, 21, Guid.NewGuid(), "", "kp",
            null, null, null, "", null, null, null, false, true);
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        Entry[] shown = [new(1, null, 0), new(6, 1, 1), new(7, 1, 2), new(4, null, 3)];
        string Fingerprint(Entry[] layout) => SqlSystemCopyCommand.Create(nonce,
            new(owner, 6, layout, [], "digest"), "Копия", operation, session).Intent.RequestFingerprint;
        Assert.NotEqual(Fingerprint(shown), Fingerprint([shown[0], shown[1], shown[2] with { ParentId = null }, shown[3]]));
    }

    [Fact]
    public void DirectComponentsKeepTheirOwnMappedParentsAndNativeSiblingOrder()
    {
        SqlSystemCopyCommand.Position[] before =
            [new(10, null, 0), new(11, 10, 4), new(12, 10, 4), new(15, null, 1), new(20, 15, 2)];
        Assert.True(SqlSystemCopyCommand.IsDirectPositionGraph(before));
        var receipt = new SqlKpCopyReceiptMap(1, 100, [new(1, 100)],
            [new(10, 101), new(11, 103), new(12, 104), new(15, 102), new(20, 105)]);
        Assert.Equal(new SqlSystemCopyCommand.Position[]
            { new(101, null, 0), new(102, null, 1), new(103, 101, 4), new(104, 101, 4), new(105, 102, 2) },
            SqlSystemCopyCommand.RemapPositions(before, receipt));
        Assert.False(SqlSystemCopyCommand.IsDirectPositionGraph([before[0], before[1], before[2] with { ParentId = 11 }]));
        Assert.False(SqlSystemCopyCommand.IsDirectPositionGraph([before[0], before[1] with { ParentId = 999 }]));
        Assert.False(SqlSystemCopyCommand.IsDirectPositionGraph([before[0], before[0]]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlSystemCopyCommand.RemapPositions(before,
            new(1, 100, receipt.Sections, [new(10, 101), new(11, 104), new(12, 103), new(15, 102), new(20, 105)])));
        Assert.Throws<SqlWriteDependencyException>(() => SqlSystemCopyCommand.RemapPositions(before,
            new(1, 100, receipt.Sections, receipt.Positions.Take(4).ToArray())));
    }

    [Fact]
    public void OnlyExactOwnedDirectEdgesAreAllowedBeforeDeletingAndTheEdgeRangeIsCheckedAgain()
    {
        var before = SqlKpCopyUndoSql.SystemDependencySql(removed: false);
        var after = SqlKpCopyUndoSql.SystemDependencySql(removed: true);
        Assert.Contains("own.id=d.id AND own.parent_id=m.id AND own.system_id=d.system_id", before);
        Assert.Contains("own.id=d.id AND own.parent_id=m.id AND d.contract_id=@doc", before);
        Assert.Contains("m2_sys", before);
        Assert.Contains("m2_sys", after);
        Assert.DoesNotContain("own.id=d.id AND own.parent_id=m.id", after);
        Assert.Contains("JOIN @positions m ON d.[parent_id]=m.id", before);
        Assert.Contains("JOIN @positions m ON d.[parent_id]=m.id", after);
        var removal = SqlKpCopyUndoSql.SystemRemovalSql;
        var children = removal.IndexOf("m.parent_id IS NOT NULL", StringComparison.Ordinal);
        var cascadeProbe = removal.IndexOf("JOIN @positions m ON d.[parent_id]=m.id", StringComparison.Ordinal);
        var roots = removal.IndexOf("p.parent_id IS NULL AND m.parent_id IS NULL", StringComparison.Ordinal);
        Assert.True(children >= 0 && children < cascadeProbe && cascadeProbe < roots);
        var subsections = removal.IndexOf("WHERE m.parent_id=@target", StringComparison.Ordinal);
        var system = removal.IndexOf("WHERE m.id=@target", StringComparison.Ordinal);
        Assert.True(roots < subsections && subsections < system);
        Assert.Contains("JOIN @systems m ON d.[parent_id]=m.id", removal[subsections..system]);
        Assert.Contains("@rootCount", removal);
        Assert.Contains("@childCount", removal);
        Assert.Contains("ROWLOCK,HOLDLOCK,FORCESEEK", removal);
    }

    [Fact]
    public void SystemCopyReceiptKeepsSystemAndPositionIdsDistinctAndIsBoundToOwnOperation()
    {
        const string nonce = "11111111111111111111111111111111";
        var basis = new SqlSystemCopyCommand.Basis(new(44, 21, Guid.NewGuid(), "", "kp",
            null, null, null, "", null, null, null, false, true), 1, [new Entry(1, null, 0)], [new(1, null, 0)], "digest");
        var session = Guid.NewGuid();
        var copy = SqlSystemCopyCommand.Create(nonce, basis, "Копия", Guid.NewGuid(), session);
        var map = new SqlKpCopyReceiptMap(1, 10, [new(1, 10)], [new(1, 10)], new('A', 64));
        var payload = map.Encode(copy.Intent, nonce);
        var decoded = SqlKpCopyReceiptMap.Decode(payload, copy.Intent, nonce, 1);
        Assert.Equal(map.Sections, decoded.Sections);
        Assert.Equal(map.Positions, decoded.Positions);
        Assert.Equal(new string('A', 64), decoded.DestinationDigest);
        var foreign = SqlSystemCopyCommand.Create(nonce, basis, "Копия", Guid.NewGuid(), Guid.NewGuid());
        Assert.Throws<InvalidDataException>(() => SqlKpCopyReceiptMap.Decode(payload, foreign.Intent, nonce, 1));
        Assert.Contains(SqlSystemCopyCommand.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(copy.Kind));
        Assert.Equal(nonce, SqlWriteExecutor.Prepare(copy.Intent, copy).FixtureNonce);
    }
    [Fact]
    public void DeleteButtonCanTargetOnlyConfirmedOwnCopyIdNotSourceOrDifferentReceipt()
    {
        const string nonce = "11111111111111111111111111111111";
        var basis = new SqlSystemCopyCommand.Basis(new(44, 21, Guid.NewGuid(), "", "kp",
            null, null, null, "", null, null, null, false, true), 1, [new Entry(1, null, 0)], [], "digest");
        var session = Guid.NewGuid();
        var copy = SqlSystemCopyCommand.Create(nonce, basis, "Копия", Guid.NewGuid(), session);
        var map = new SqlKpCopyReceiptMap(1, 10, [new(1, 10)], [], new('A', 64));
        SqlWriteExecutionResult Result(SqlSystemCopyCommand command, byte[]? payload) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent, command.Intent.Changes
                .Select(change => new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)))
                { GeneratedIdentity = payload });
        var own = Result(copy, map.Encode(copy.Intent, nonce));
        Assert.True(copy.MatchesOwnCreatedCopy(10, session, own));
        Assert.False(copy.MatchesOwnCreatedCopy(1, session, own));
        Assert.False(copy.MatchesOwnCreatedCopy(10, Guid.NewGuid(), own));
        Assert.False(copy.MatchesOwnCreatedCopy(10, session, Result(copy, null)));
        Assert.False(copy.MatchesOwnCreatedCopy(10, session, Result(copy, [1, 2, 3])));
        var other = SqlSystemCopyCommand.Create(nonce, basis, "Копия 2", Guid.NewGuid(), session);
        Assert.False(copy.MatchesOwnCreatedCopy(10, session, Result(other, map.Encode(other.Intent, nonce))));
    }

    [Fact]
    public void DeletingOwnCopyConfirmsNameAndChecksExactInverseBeforeFifoWithoutLegacyFallback()
    {
        var route = AppResourceSource.ReadSource("EstimateView.ScopedSystemCopy.cs");
        Assert.Contains("ScopedHistoryReady(undo: true)", route);
        Assert.Contains("copy.MatchesOwnCreatedCopy(row.Source.SystemId, _scopedSession, previous.Result)", route);
        Assert.Contains("ReferenceEquals(row.Source, source) && row.Name == name", route);
        Assert.Contains("ReferenceEquals(_scopedUndo[^1].Command, previous.Command)", route);
        Assert.Contains("MessageBoxResult.No) != MessageBoxResult.Yes || !TargetCurrent()", route);
        Assert.Contains("TryRunScopedSystemCopyHistoryAsync(undo: true, previous, TargetCurrent, source.SystemId)", route);
        Assert.Contains("commandOwner?.Invoke() != false", route);
        Assert.Contains("!next.RemovesCopyWithId(id)", route);
        Assert.Contains("undo ? -1 : 1, ownerBeforeAdmission: Current", route);
        var menu = AppResourceSource.ReadSource("EstimateView.TemporaryView.cs");
        Assert.Contains("Удалить свою копию системы…", menu);
        var keyboard = AppResourceSource.ReadSource("EstimateView.Undo.cs");
        Assert.Contains("return CanDeleteOwnScopedSystemCopy(anchor);", keyboard);
        var handler = AppResourceSource.ReadSource("EstimateView.Sections.cs").Split("private async void DeleteSection_Click",2)[1]
            .Split("private async void MoveSection_Click",2)[0];
        Assert.Contains("await DeleteOwnScopedSystemCopyAsync(copy);", handler);
        Assert.True(handler.IndexOf("await DeleteOwnScopedSystemCopyAsync(copy);",StringComparison.Ordinal) <
            handler.IndexOf("SqlServerDatabase.DeleteSection",StringComparison.Ordinal));
    }

}
