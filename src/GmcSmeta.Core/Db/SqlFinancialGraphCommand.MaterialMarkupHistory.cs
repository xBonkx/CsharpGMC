using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private SqlPurchasePriceKeyCommand? materialMarkup { get; init; }
    private SqlWriteExpectation? materialHistoryPeer { get; init; }
    internal bool IsMaterialMarkupHistory => materialMarkup is not null;

    internal sealed record MaterialHistoryBasis(SqlFinancialGraphOriginal Original,
        IReadOnlyList<SqlMaterialMarkupOriginal> Operands, SqlWriteExpectation? PlainPeer);

    // Call while capturing the same displayed Snapshot/FIFO owner. Do not
    // adopt a newer unshown basis between confirmation and queue admission.
    internal MaterialHistoryBasis ReadMaterialMarkupHistoryBasis(SqlConnection conn, SqlTransaction tx, string nonce,
        SqlFinancialGraphOriginal retained, SqlWriteFeedCursor displayed, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        IReadOnlySet<string>? displayedKinds, CancellationToken token)
    {
        RequireMaterialSnapshot(conn, tx);
        var current = TryReuseMaterialMarkupHistoryGraph(conn, tx, nonce, retained, displayed, checkpoint, displayedKinds, token)
            ?? SqlFinancialGraphOriginal.Capture(conn, tx, original.Identity.ContractId, nonce, token: token);
        var key = RequireMaterialHistoryOwner(current);
        var peer = IdentifyMaterialHistoryPeer(current.Graph, key);
        return new(current, ReadMaterialHistoryOperands(conn, tx, key),
            peer is long id ? ReadMaterialHistoryPeer(conn, tx, id) : null);
    }

    // Only the exact retained immutable publication can spare the graph
    // scan. An advanced observed floor is not the displayed graph's floor.
    internal bool CanReuseMaterialMarkupHistoryGraph(string nonce, SqlFinancialGraphOriginal retained,
        SqlWriteFeedCursor displayed, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        IReadOnlySet<string>? displayedKinds) =>
        materialMarkup is not null && !checkpoint.HistoryLost &&
        checkpoint.Cursor.IsCompletedContinuationOf(displayed) && checkpoint.Cursor.Version==displayed.Version &&
        displayedKinds is not null && displayedKinds.SetEquals(checkpoint.EnabledKinds) &&
        displayedKinds.Contains(Kind) && nonce==FixtureNonce && retained.FixtureNonce==nonce &&
        SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) &&
        retained.Identity==original.Identity && retained.Identity.ProtocolEpoch==displayed.ProtocolEpoch &&
        retained.Identity is { Kind:"kp", Locked:false, StageOf:null, Schema32Fixture:true,
            AgreementId:null, BaseContractId:null, CompanyId:null } &&
        retained.SummaryLink is null && retained.Graph.OwnerId==retained.Identity.ContractId && !retained.Graph.HasOtherContract;

    private SqlFinancialGraphOriginal? TryReuseMaterialMarkupHistoryGraph(SqlConnection conn, SqlTransaction tx, string nonce,
        SqlFinancialGraphOriginal retained, SqlWriteFeedCursor displayed, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        IReadOnlySet<string>? displayedKinds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanReuseMaterialMarkupHistoryGraph(nonce, retained, displayed, checkpoint, displayedKinds)) return null;
        try
        {
            // Same ordinary financial identity and native terms packet as
            // the unchanged Summary route: the decoder is independent of company.
            using var cmd = new SqlCommand(SqlFinancialGraphOriginal.UnchangedCompanySummaryTermsSql, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = retained.Identity.ContractId;
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            if (!SqlFinancialGraphOriginal.MatchesUnchangedCompanySummaryNative(reader, retained, token)) return null;
            // Keep the original graph provenance. As before, this is a
            // regular markup history original, not an EstimateCells lease.
            return new(nonce, retained.Identity, retained.Graph);
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException or FormatException or OverflowException)
        { return null; } // the same full reader still decides admission
    }

    // The full writer already compared the graph AFTER its provisional journal.
    // Reuse that exact postimage only for a complete own-only event window of
    // this ordinary standalone markup, never after a peer or a silent fence.
    internal bool CanAdvanceMaterialMarkupPublication(string nonce, SqlFinancialGraphOriginal retained,
        SqlWriteFeedCursor floor, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        IReadOnlySet<string>? previousKinds, SqlWriteReceipt own, Guid session)
    {
        if (materialMarkup is not { MaterialMarkupRootMembership:not null } ||
            checkpoint.HistoryLost || previousKinds is null || !previousKinds.SetEquals(checkpoint.EnabledKinds) ||
            !previousKinds.Contains(Kind) || nonce!=FixtureNonce || retained.FixtureNonce!=nonce ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !retained.EstimateCells ||
            retained.SummaryLink is not null || retained.Identity!=original.Identity ||
            retained.Identity is not {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,
                AgreementId:null,BaseContractId:null,CompanyId:null} ||
            retained.Identity.ProtocolEpoch!=floor.ProtocolEpoch || retained.Graph.OwnerId!=retained.Identity.ContractId ||
            !SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(retained.Graph,retained.Identity) ||
            !SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(expected,retained.Identity) ||
            retained.Graph.Cells.Any(p=>(p.Key.Entity,p.Key.Field) is (SqlWriteEntity.Position,"stage_src") or
                (SqlWriteEntity.System,"stage_sys_src") && p.Value.Value is not null) ||
            !SqlLinkedFinancialGraph.Same(retained.Graph,original.Graph) ||
            session==Guid.Empty || Intent.ClientSessionId!=session || own.ClientSessionId!=session ||
            own.OperationId!=Intent.OperationId || own.RequestFingerprint!=Intent.RequestFingerprint || own.GeneratedIdentity is not null ||
            !own.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) ||
            checkpoint.Window is not { } page || !ReferenceEquals(checkpoint.Cursor,page.Cursor) ||
            page.MoreInWindow || page.HasSilentJournalEntries || !page.HasValidContinuationFrom(floor) ||
            page.Notifications is not [var notification] || !page.ContainsNotificationAfter(floor,notification) ||
            notification.OperationId!=own.OperationId || notification.ClientSessionId!=session ||
            notification.RequestFingerprint!=own.RequestFingerprint) return false;
        // A markup may change several rows and their exact stored formula
        // maps. Do not extend the scalar FIFO's paired-map whitelist.
        var changed = own.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray();
        return changed.Length!=0 && changed.All(t=>t.Entity==SqlWriteEntity.Position &&
            t.Field is "price" or "purchase_price" or "formulas") && changed.SequenceEqual(notification.Targets);
    }

    internal SqlFinancialGraphOriginal? TryReadOwnMaterialMarkupPublicationGraph(SqlConnection conn, SqlTransaction tx,
        string nonce, SqlFinancialGraphOriginal retained, SqlWriteFeedCursor floor, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        IReadOnlySet<string>? previousKinds, SqlWriteReceipt own, Guid session, CancellationToken token)
    {
        RequireMaterialSnapshot(conn,tx);
        if (!CanAdvanceMaterialMarkupPublication(nonce,retained,floor,checkpoint,previousKinds,own,session)) return null;
        try
        {
            // Preserve the estimate-cell role's own native identity predicate.
            if (SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,retained.Identity.ContractId,token)!=retained.Identity ||
                !SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,expected,token)) return null;
            var rows = ReadMaterialHistoryOperands(conn,tx,materialMarkup!,includeQuantity:true,token:token);
            if (!MatchesMaterialMarkupTerminalOperands(expected,rows) ||
                materialHistoryPeer is { } peer && ReadMaterialHistoryPeer(conn,tx,peer.Target.Id)!=peer) return null;
            // Do not recertify the detached expected graph as a native
            // transaction-bound image or invent new root admission.
            return new(nonce,retained.Identity,expected) {EstimateCells=true};
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException or FormatException or OverflowException)
        { return null; }
    }

    internal static bool MatchesMaterialMarkupTerminalOperands(SqlLinkedFinancialGraph.Snapshot graph,
        IReadOnlyList<SqlMaterialMarkupOriginal> rows)
    {
        if (rows.Count==0) return false;
        foreach (var row in rows)
        {
            bool Native(string field,SqlWriteValue? value) => value is not null &&
                graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.PositionId,field),out var actual) && actual.Equals(value);
            if (!Native("qty",row.Quantity) || !Native("price",row.Sale.Price) ||
                !Native("purchase_price",row.Plan.Price) || !Native("formulas",row.Sale.Formulas) ||
                !row.Sale.Formulas.Equals(row.Plan.Formulas)) return false;
        }
        return true;
    }

    internal SqlFinancialGraphCommand CreateMaterialMarkupHistoryInverse(Guid session,
        SqlWriteExecutionResult result, Guid operation, MaterialHistoryBasis current)
    {
        var key = RequireMaterialHistoryOwner(current.Original);
        var reverse = SqlWriteUndoStep.FromConfirmed(session, Intent, result).CreateInverse(operation, Kind);
        key.RequireMaterialMarkupDependencies(current.Operands);
        var peer = IdentifyMaterialHistoryPeer(current.Original.Graph, key);
        var plain = current.PlainPeer;
        if ((peer is long id && (plain is null || plain.Target != PeerArea(id) || !PlainArea(plain.Expected))) ||
            (peer is null && plain is not null) ||
            (materialHistoryPeer is not null && materialHistoryPeer != plain))
            throw MaterialHistoryConflict();

        var cells = current.Original.Graph.Cells.ToDictionary(p => p.Key, p => p.Value);
        // Restore the exact physical receipt delta, never today's derived
        // result: an unsigned KS price can differ from its estimate price.
        foreach (var change in reverse.Changes)
        {
            if (!cells[change.Target].Equals(change.Expected) ||
                !original.Graph.Cells[change.Target].Equals(change.Desired))
                throw MaterialHistoryConflict();
            cells[change.Target] = change.Desired;
        }
        var target = new SqlLinkedFinancialGraph.Snapshot(current.Original.Graph.OwnerId, cells);
        void Guard(SqlConnection conn, SqlTransaction tx) => RequireMaterialHistoryChecks(conn, tx, key, plain);
        var dependencies = extraDependencies.Where(d => d != materialHistoryPeer);
        if (plain is not null) dependencies = dependencies.Append(plain);
        return new(current.Original, target, operation, session, null, inverse: true, externalGuard: Guard,
            extraDependencies: dependencies, witnesses: reverse.Changes)
            { materialMarkup = key, materialHistoryPeer = plain };
    }

    // Additional native evidence alongside existing exact MatchesReadback.
    // The caller supplies the graph captured in this same publication Snapshot.
    internal bool MatchesMaterialMarkupHistoryReadback(SqlConnection conn, SqlTransaction tx,
        SqlFinancialGraphOriginal current, SqlWriteReceipt receipt)
    {
        RequireMaterialSnapshot(conn, tx);
        if (materialMarkup is not { } key || !MatchesReadback(current) ||
            receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
            receipt.RequestFingerprint != Intent.RequestFingerprint)
            return false;
        try
        {
            RequireMaterialHistoryChecks(conn, tx, key, materialHistoryPeer);
            return true;
        }
        catch (SqlWriteDependencyException) { return false; }
    }

    private SqlPurchasePriceKeyCommand RequireMaterialHistoryOwner(SqlFinancialGraphOriginal current)
    {
        if (materialMarkup is not { MaterialMarkupRootMembership: not null } key ||
            key.FixtureNonce != FixtureNonce || current.FixtureNonce != FixtureNonce ||
            original.Identity != current.Identity || current.Graph.OwnerId != original.Identity.ContractId ||
            current.Identity is not { Kind: "kp", Locked: false, StageOf: null, Schema32Fixture: true,
                AgreementId: null, BaseContractId: null, CompanyId: null })
            throw MaterialHistoryConflict();
        return key;
    }

    private long? IdentifyMaterialHistoryPeer(SqlLinkedFinancialGraph.Snapshot current, SqlPurchasePriceKeyCommand key)
    {
        var drift = SqlLinkedFinancialGraph.Changes(expected, current);
        if (drift.Count == 0) return materialHistoryPeer?.Target.Id;
        if (drift.Count != 1 || drift[0].Target is not { Entity: SqlWriteEntity.Position, Field: "qty" } field ||
            !IsFiniteQuantity(drift[0].Expected) || !IsFiniteQuantity(drift[0].Desired) ||
            materialHistoryPeer is { } previous && previous.Target.Id != field.Id)
            throw MaterialHistoryConflict();
        var id = field.Id;
        var rows = key.MaterialMarkupOriginals!;
        var cells = current.Cells;
        SqlWriteValue Cell(string field) => cells[new(SqlWriteEntity.Position, id, field)];
        if (!key.MaterialMarkupRootMembership!.Contains(id) || rows.Any(row => row.PositionId == id) ||
            !Cell("parent_id").MatchesNative(null) || !Cell("stage_src").MatchesNative(null) ||
            !Cell("out_of_kp").MatchesNative(false) || Cell("system_id").Value is not long system ||
            !cells[new(SqlWriteEntity.System, system, "contract_id")].MatchesNative(current.OwnerId) ||
            cells.Any(entry => entry.Key.Entity == SqlWriteEntity.Contract && entry.Key.Id != current.OwnerId ||
                (entry.Key.Entity == SqlWriteEntity.ActLine && entry.Key.Field == "position_id" ||
                 entry.Key.Entity == SqlWriteEntity.Position && entry.Key.Field is "parent_id" or "stage_src") &&
                entry.Value.MatchesNative(id)))
            throw MaterialHistoryConflict();
        var peerGroup = MaterialsMerge.IdentityKey(Cell("name").Value as string, Cell("unit").Value as string);
        if (rows.Any(r => MaterialsMerge.IdentityKey(r.Sale.Identity.Name.Value as string, r.Sale.Identity.Unit.Value as string) == peerGroup) ||
            !LocalMaterialHistoryFormulas(current, id) || !LocalMaterialHistoryFormulas(original.Graph, id))
            throw MaterialHistoryConflict();
        return id;
    }

    // Stored Estimate formulas are self-contained arithmetic. Inspect both
    // maps; markup may have removed a reference from the current one.
    private static bool LocalMaterialHistoryFormulas(SqlLinkedFinancialGraph.Snapshot graph, long peer)
    {
        try
        {
            foreach (var cell in graph.Cells.Where(p => p.Key.Entity == SqlWriteEntity.Position && p.Key.Field == "formulas"))
            {
                if (cell.Value.Value is null) continue;
                if (cell.Value.Value is not string raw) return false;
                if (string.IsNullOrWhiteSpace(raw)) continue;
                using var map = JsonDocument.Parse(raw);
                if (map.RootElement.ValueKind != JsonValueKind.Object) return false;
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in map.RootElement.EnumerateObject())
                    if (cell.Key.Id == peer || !keys.Add(item.Name) || item.Value.ValueKind != JsonValueKind.String ||
                        NumberText.Parse(item.Value.GetString()) is null)
                        return false;
            }
            return true;
        }
        catch (JsonException) { return false; }
    }

    // Used both by the exact pre-/post-journal guard and visible publication.
    private void RequireMaterialHistoryChecks(SqlConnection conn, SqlTransaction tx,
        SqlPurchasePriceKeyCommand key, SqlWriteExpectation? peer)
    {
        _ = ReadMaterialHistoryOperands(conn, tx, key);
        if (peer is not null && ReadMaterialHistoryPeer(conn, tx, peer.Target.Id) != peer)
            throw MaterialHistoryConflict();
    }

    private static IReadOnlyList<SqlMaterialMarkupOriginal> ReadMaterialHistoryOperands(SqlConnection conn,
        SqlTransaction tx, SqlPurchasePriceKeyCommand key, bool includeQuantity=false, CancellationToken token=default)
    {
        key.RequireMaterialMarkupMembership(conn, tx);
        var rows = key.MaterialMarkupOriginals!;
        var result = SqlMaterialMarkupOriginal.ReadCurrent(conn, tx, rows[0].Sale.ContractId,
            rows.Select(row => row.PositionId).ToArray(), snapshotRead: tx.IsolationLevel == IsolationLevel.Snapshot,
            token: token, includeQuantity: includeQuantity);
        key.RequireMaterialMarkupDependencies(result);
        return result;
    }

    internal static string MaterialHistoryPeerSql(IsolationLevel isolation)
    {
        // Snapshot publication needs one database version; a lock hint on
        // just this position would change the isolation semantics of its read.
        // On the existing write transaction retain the exact range through COMMIT.
        var hint = isolation switch
        {
            IsolationLevel.Snapshot => "",
            IsolationLevel.ReadCommitted => " WITH(HOLDLOCK)",
            _ => throw new InvalidOperationException("Неверная изоляция проверки наценки Материалов.")
        };
        return $"""
            SELECT p.extra_json FROM dbo.positions p{hint}
            JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE p.id=@position AND sy.contract_id=@owner AND p.parent_id IS NULL
              AND p.stage_src IS NULL AND p.out_of_kp=0
              AND (p.extra_json IS NULL OR DATALENGTH(p.extra_json)<=4);
            """;
    }

    private SqlWriteExpectation ReadMaterialHistoryPeer(SqlConnection conn, SqlTransaction tx, long id)
    {
        using var cmd = new SqlCommand(MaterialHistoryPeerSql(tx.IsolationLevel), conn, tx);
        cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = original.Identity.ContractId;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw MaterialHistoryConflict();
        var raw = SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetString(0));
        if (!PlainArea(raw) || reader.Read() || reader.NextResult()) throw MaterialHistoryConflict();
        return new(PeerArea(id), raw);
    }

    private static void RequireMaterialSnapshot(SqlConnection conn, SqlTransaction tx)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("История наценки требует снимок Материалов.");
    }
    private static SqlWriteTarget PeerArea(long id) => new(SqlWriteEntity.Position, id, "extra_json");
    private static bool PlainArea(SqlWriteValue value) => value.Value is null or "" or "{}";
    private static bool IsFiniteQuantity(SqlWriteValue value) => value.Value is double qty && double.IsFinite(qty);
    private static SqlWriteDependencyException MaterialHistoryConflict() =>
        new("Нельзя отменить наценку: изменились её финансовые зависимости.");
}
