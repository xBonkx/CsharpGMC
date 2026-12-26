using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Один SQL-пакет снимка вкладки «Материалы» (S-01): таблица (системы, позиции, закуп,
/// поставщик, транспорт), операнды массовой наценки и связанный финансовый граф читают
/// позиции один раз. Проверки прежних раздельных чтений сохранены: таблица декодируется тем же
/// кодом, наценка получает те же пятнадцать колонок операнда, порядок/состав выбора, бюджеты
/// и предикаты владельца, граф собирается прежним разбором со своими лимитами.
/// </summary>
internal static class SqlMaterialsSnapshotRead
{
    /// <summary>Операнды массовой наценки, захваченные вместе с показанной таблицей.</summary>
    internal sealed class Markup(IReadOnlyDictionary<long, SqlMaterialMarkupOriginal> originals,
        long[] fullRootMembership, string selectionDigest)
    {
        internal IReadOnlyDictionary<long, SqlMaterialMarkupOriginal> Originals { get; } = originals;
        internal IReadOnlyList<long> FullRootMembership { get; } = Array.AsReadOnly(fullRootMembership);
        internal string SelectionDigest { get; } = selectionDigest;

        // Display order follows sections, not native id. Check the same exact membership
        // without sorting the display or copying the decoder's ordered ids a second time.
        internal IReadOnlyList<long>? ConfirmDisplayedRoots(IReadOnlyList<CostMaterialsPosition> positions)
        {
            if (fullRootMembership.Length is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions) return null;
            // Bounded by MaxOwnedPositions (10,001): at most 1,256 bytes on the stack.
            Span<ulong> seen = stackalloc ulong[(fullRootMembership.Length + 63) / 64];
            seen.Clear();
            int count = 0, next = 0;
            for (var i = 0; i < positions.Count; i++)
            {
                var row = positions[i];
                if (row.ParentId is not null) continue;
                if (count == fullRootMembership.Length) return null;
                // Adjacent ids in the native membership cost a single comparison.
                var index = next < fullRootMembership.Length && fullRootMembership[next] == row.Id
                    ? next : Array.BinarySearch(fullRootMembership, row.Id);
                if (index < 0) return null;
                var bit = 1UL << (index & 63);
                ref var word = ref seen[index >> 6];
                if ((word & bit) != 0) return null;
                word |= bit;
                next = index + 1;
                count++;
            }
            return count == fullRootMembership.Length ? FullRootMembership : null;
        }
    }

    internal sealed class Result(CostMaterialsData data)
    {
        internal CostMaterialsData Data { get; } = data;
        /// <summary>null — предикаты или границы выбора наценки не выполнены; наценка недоступна, как прежде.</summary>
        internal Markup? Markup { get; init; }
        /// <summary>Граф входил в пакет. Graph null — он не уложился в прежние лимиты native-данных.</summary>
        internal bool GraphRequested { get; init; }
        internal SqlLinkedFinancialGraph.Snapshot? Graph { get; init; }
        internal PlainRoots? NativeRoots { get; init; }
    }

    internal sealed record RootExtra(SqlWriteValue Quantity, SqlNoteWriteBaseline Note, SqlNoteWriteBaseline Color);

    // One-use transport of originals from this very display read. The narrow
    // eligibility query runs AFTER the passive table offer, not in its SQL.
    internal sealed class PlainRoots
    {
        private readonly SqlTransaction transaction;
        private readonly long contract;
        private readonly CostMaterialsData data;
        private readonly Markup markup;
        private readonly Dictionary<long,RootExtra> extras;
        private bool consumed;

        internal PlainRoots(SqlTransaction transaction,long contract,CostMaterialsData data,Markup markup,Dictionary<long,RootExtra> extras)
            => (this.transaction,this.contract,this.data,this.markup,this.extras)=(transaction,contract,data,markup,extras);

        internal (SqlPositionFeedProjection.Result Projection,SqlFeedProjectionBudget Budget)? Read(
            SqlConnection conn,SqlTransaction tx,long owner,SqlPositionFeedFields fields,Guid epoch,
            long[] candidates,long[] remaining,SqlFeedProjectionBudget budget,CancellationToken token)
        {
            if(consumed || remaining.Length<=SqlNoteWriteBaseline.MaxRefreshPositions ||
                !ReferenceEquals(transaction,tx) || !ReferenceEquals(tx.Connection,conn) ||
                tx.IsolationLevel!=IsolationLevel.Snapshot || owner!=contract ||
                fields!=(data.Locked?SqlPositionFeedFields.PurchasePrice:SqlPositionFeedProjection.MaterialsDraftFields) ||
                candidates.Length!=extras.Count || !Array.TrueForAll(candidates,extras.ContainsKey)) return null;
            consumed=true;
            var known=markup.FullRootMembership.ToHashSet();
            var allowed=remaining.ToHashSet();
            var ids=SqlPlainPositionRead.ReadMaterialsRootProof(conn,tx,owner,fields,epoch,known,token);
            if(ids is null)return null;
            var trial=budget.Fork();
            var numbers=new List<SqlPurchasePriceOriginal>();
            var notes=new List<SqlNoteWriteBaseline>();
            try
            {
                foreach(long id in ids)
                {
                    if(!extras.TryGetValue(id,out var extra))continue; // a known but non-editable display row
                    token.ThrowIfCancellationRequested();
                    if(!allowed.Contains(id) || !markup.Originals.TryGetValue(id,out var root) ||
                        root.Sale.ProtocolEpoch!=epoch || root.Sale.ContractId!=owner || root.ProcurementId is not null ||
                        !ReferenceEquals(root.Sale.Identity,root.Plan.Identity))return null;
                    var identity=root.Sale.Identity;
                    trial.ChargeIdentity(identity);
                    trial.Charge(root.Sale.Formulas);
                    trial.Charge(extra.Note.OriginalNote);trial.Charge(extra.Color.OriginalNote);
                    numbers.Add(root.Plan);
                    if(fields==SqlPositionFeedProjection.MaterialsDraftFields)
                    {
                        numbers.Add(new(identity,extra.Quantity,root.Sale.Formulas,SqlPositionNumericField.Quantity));
                        numbers.Add(root.Sale);
                    }
                    notes.Add(extra.Note);notes.Add(extra.Color);
                }
            }
            catch(SqlWriteDependencyException) { return null; }
            return (new SqlPositionFeedProjection.Result([],numbers.AsReadOnly()) {AdditionalText=notes.AsReadOnly(),ProjectedRows=notes.Count/2},trial);
        }
    }

    private readonly record struct DocumentRow(decimal TransportAmount, decimal? TransportCost,
        string NoteJson, bool Locked, bool MarkupOwner, CostMaterialsData.MaterialRowRounding RowRounding);

    // Private to one reader and one owner system. SQL emits native graph ID order,
    // which is often already the display order within a section, even when systems interleave.
    private sealed class DisplayBand
    {
        private readonly List<CostMaterialsPosition> _rows = [];
        private readonly List<long?> _orders = [];
        private bool _ordered = true;

        internal void Add(CostMaterialsPosition position, long? order)
        {
            if (_ordered && _rows.Count != 0)
            {
                var byOrder = Nullable.Compare(_orders[^1], order);
                _ordered = byOrder < 0 || byOrder == 0 && _rows[^1].Id <= position.Id;
            }
            _rows.Add(position);
            _orders.Add(order);
        }

        // Stable fallback, including SQL NULL first and the original source order on exact ties.
        internal IEnumerable<CostMaterialsPosition> InOrder() => _ordered ? _rows :
            Enumerable.Range(0, _rows.Count).OrderBy(i => _orders[i]).ThenBy(i => _rows[i].Id)
                .Select(i => _rows[i]);
    }

    // locked and transport_amount are already native contract columns. The
    // joined object pair is native graph evidence; the other extras are display-only.
    // Send each native tag LOB only once, even when many stages share it. The owner
    // is its tag's carrier so its bounded display rule is ready with the first header.
    private const string TagRank = "ROW_NUMBER() OVER (PARTITION BY t.id ORDER BY CASE WHEN c.id=@owner THEN 0 ELSE 1 END,c.id)";
    internal const string HeaderColumns = $$"""
        ,CASE WHEN c.id=@owner THEN c.transport_cost END AS material_transport_cost,
         CASE WHEN c.id=@owner THEN c.transport_note END AS material_transport_note,
         mo.id AS material_object_id,mo.archived AS material_object_archived,
         CASE WHEN pm.epoch IS NOT NULL THEN 1 ELSE 0 END AS material_protocol,
         CASE WHEN c.id=@owner AND EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32')
             THEN 1 ELSE 0 END AS material_schema,
         CASE WHEN c.id=@owner AND EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)
             THEN 1 ELSE 0 END AS material_archived,
         t.[key] AS material_rule_key,
         CASE WHEN {{TagRank}}=1 AND DATALENGTH(t.rules)<=32000 THEN t.rules END AS material_rule_json,
         CASE WHEN DATALENGTH(t.rules)>32000 THEN 1 ELSE 0 END AS material_rule_oversized,
         CASE WHEN {{TagRank}}=1 AND DATALENGTH(t.rules)>32000 THEN t.rules END AS material_native_large_rules,
         {{TagRank}} AS material_tag_rank
        """;
    internal const string HeaderJoins = " LEFT JOIN dbo.objects mo ON mo.id=c.object_id" +
        " LEFT JOIN dbo.gmc_write_protocol pm ON c.id=@owner AND pm.id=1 AND pm.protocol_version=2";
    internal const int NativeContractColumns = 15;
    internal sealed class IncompleteHeader() : InvalidOperationException("Не подтверждён заголовок материалов.");
    internal static void RequireHeaderShape(DbDataReader row)
    {
        bool Is(int ordinal,string name) => name.Equals(row.GetName(ordinal),StringComparison.OrdinalIgnoreCase);
        if (row.FieldCount != NativeContractColumns + 12 || !Is(0,"id") || !Is(2,"object_id") || !Is(7,"locked") ||
            !Is(12,"transport_amount") || !Is(14,"material_tag_id") || !Is(15,"material_transport_cost") ||
            !Is(16,"material_transport_note") || !Is(17,"material_object_id") || !Is(18,"material_object_archived") ||
            !Is(19,"material_protocol") || !Is(20,"material_schema") || !Is(21,"material_archived") ||
            !Is(22,"material_rule_key") || !Is(23,"material_rule_json") || !Is(24,"material_rule_oversized") ||
            !Is(25,"material_native_large_rules") || !Is(26,"material_tag_rank"))
            throw new IncompleteHeader();
    }

    // Store only the unique tag columns from the canonical contract/tag join.
    // Header order is by contract id; a stage may precede the carrier. Emit the
    // completed native tags later in id order, preserving the original graph shape.
    internal sealed class HeaderTags
    {
        private readonly SortedDictionary<long,(SqlWriteValue Key, bool Oversized, SqlWriteValue? Rules)> tags = new();
        private long bytes;
        internal void Capture(DbDataReader row, long owner)
        {
            bool oversized = SqlFlag.Read(row,24);
            if (row.IsDBNull(14))
            {
                if (!row.IsDBNull(22) || !row.IsDBNull(23) || !row.IsDBNull(25) || oversized) throw new IncompleteHeader();
                return;
            }
            long id = SqlInteger.ReadInt64(row,14), rank = SqlInteger.ReadInt64(row,26);
            if (row.IsDBNull(22) || rank < 1 || rank != 1 && SqlInteger.ReadInt64(row,0)==owner ||
                !row.IsDBNull(oversized ? 23 : 25)) throw new IncompleteHeader();
            if (!tags.TryGetValue(id,out var prior)) prior = (Text(22),oversized,null);
            else if (prior.Oversized!=oversized || prior.Key.Value is not string key ||
                row.GetChars(22,0,null,0,0)!=key.Length || !prior.Key.MatchesNative(row.GetString(22))) throw new IncompleteHeader();
            int ordinal = oversized ? 25 : 23;
            if (rank == 1)
            {
                if (prior.Rules is not null || oversized && row.IsDBNull(ordinal) ||
                    !row.IsDBNull(ordinal) && (row.GetChars(ordinal,0,null,0,0)>16000)!=oversized) throw new IncompleteHeader();
                prior.Rules = Text(ordinal);
            }
            else if (!row.IsDBNull(ordinal)) throw new IncompleteHeader();
            tags[id] = prior;

            SqlWriteValue Text(int i)
            {
                if (row.IsDBNull(i)) return SqlWriteValue.From(null);
                long length = row.GetChars(i,0,null,0,0);
                if (length > SqlWriteBinaryCodec.MaxTextLength || (bytes += length*2) > SqlWriteBinaryCodec.MaxPayloadBytes)
                    throw new SqlWriteDependencyException("Material native tag exceeds graph budget.");
                return SqlWriteValue.From(row.GetString(i));
            }
        }

        internal void AddToGraph(Action checkRow,Action<SqlWriteTarget,SqlWriteValue> add)
        {
            foreach (var (id, tag) in tags)
            {
                if (tag.Rules is null) throw new IncompleteHeader();
                checkRow();
                add(new(SqlWriteEntity.Tag,id,"key"),tag.Key);
                add(new(SqlWriteEntity.Tag,id,"rules"),tag.Rules);
            }
        }
    }

    // A missing LEFT JOIN row is distinct from an existing object's native NULL archive cell.
    internal static (long? Owner, SqlWriteValue? Archived) HeaderObject(DbDataReader row)
    {
        long? expected = row.IsDBNull(2) ? null : SqlInteger.ReadInt64(row,2);
        if (row.IsDBNull(17))
            return row.IsDBNull(18) ? (expected,null) : throw new IncompleteHeader();
        if (expected != SqlInteger.ReadInt64(row,17)) throw new IncompleteHeader();
        if (row.IsDBNull(18)) return (expected,SqlWriteValue.From(null));
        var type = row.GetFieldType(18);
        if (type != typeof(bool) && type != typeof(byte) && type != typeof(short) &&
            type != typeof(int) && type != typeof(long)) throw new IncompleteHeader();
        return (expected,SqlWriteValue.From(row.GetValue(18)));
    }

    // Позиции всех владельцев графа в порядке p.id. Первые пятнадцать колонок — в точности
    // родной запрос операндов наценки (SqlMaterialMarkupOriginal), затем native-колонки графа
    // и колонки таблицы. Предикаты родного запроса проверяются в Capture.
    internal const string PositionsSql = """
        SELECT pm.epoch,p.system_id,c.object_id,p.name,p.unit,p.catalog_item_id,p.price,c.name,sy.name,c.form,
               p.purchase_price,p.formulas,pr.id,pr.cost_price,p.id,
               p.stage_src,p.parent_id,p.out_of_kp,p.qty,p.work_price,p.work_sell,p.work_cost,
               sup.name,p.cost_color,p.cost_note,p.extra_json,p.[order],sy.contract_id,pr.supplier_id
        FROM dbo.positions p
        JOIN dbo.systems sy ON sy.id=p.system_id
        JOIN @owners o ON o.id=sy.contract_id
        JOIN dbo.contracts c ON c.id=sy.contract_id
        LEFT JOIN dbo.gmc_write_protocol pm ON pm.id=1 AND pm.protocol_version=2
        LEFT JOIN dbo.procurement pr ON pr.position_id=p.id
        LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id
        ORDER BY p.id;
        """;

    internal static readonly string BatchSql = SqlLinkedFinancialGraph.BatchSql(PositionsSql, materialSystems: true);

    private const int OutOfKp = 17;
    private const int PositionOrder = 26;
    private const int ContractId = 27;
    // Native graph cells of a position row, id first, in the order of the plain graph statement.
    internal static readonly int[] PositionGraphOrdinals = [14, 3, 4, 1, 15, 16, 17, 18, 6, 10, 11, 19, 20, 21];
    internal static readonly SqlServerCostSummary.MaterialsPositionOrdinals PositionOrdinals = new(
        Id: 14, SystemId: 1, ParentId: 16, Name: 3, Unit: 4, Qty: 18, Price: 6, Plan: 10, Fact: 13,
        Supplier: 22, CostColor: 23, CostNote: 24, ExtraJson: 25, ProcurementId: 12, SupplierId: 28);

    /// <summary>
    /// Читается в снимке владельца (owned Snapshot). Без <paramref name="graphAndMarkup"/>
    /// (неполный курсор или отключённый адаптер цен) наценка и граф недоступны и вместе, поэтому
    /// остаётся один прежний пакет таблицы.
    /// </summary>
    internal static Result Read(SqlConnection conn, SqlTransaction tx, int contractId, CancellationToken token,
        bool captureProcurementIdentity, bool graphAndMarkup, Action<CostMaterialsData>? displayReady = null, bool captureRootExtras = false,
        SqlOrdinarySaleOpening? openingSales=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        Result DisplayOnly()
        {
            token.ThrowIfCancellationRequested();
            var data = SqlServerCostSummary.MaterialsDataInSnapshot(conn, tx, contractId, token, captureProcurementIdentity);
            displayReady?.Invoke(data);
            return new(data) { GraphRequested = graphAndMarkup };
        }
        if (!graphAndMarkup) return DisplayOnly();
        using var read = new SqlCommand((openingSales?.Prefix("@owner")??"")+BatchSql, conn, tx);
        read.Parameters.Add("@owner", SqlDbType.BigInt).Value = contractId;
        try
        {
            using var cancellation = SqlReadCancellation.Register(read, token);
            using var r = (SqlDataReader)SqlReadCancellation.ExecuteReader(read, token);
            openingSales?.ReadHeader(r,token);
            Action<CostMaterialsData>? ready=displayReady;
            if(openingSales is not null)ready=data=>
            {
                openingSales.Bind(tx,contractId,data,token);
                displayReady?.Invoke(data);
            };
            return Read(r, contractId, captureProcurementIdentity, token, ready, tx,captureRootExtras);
        }
        catch (IncompleteHeader) { return DisplayOnly(); }
        catch (SqlLinkedFinancialGraph.IncompleteMaterialSystems)
        {
            // The first reader has been disposed. Re-read the authoritative table in the
            // same Snapshot; no graph/markup proof from an inconsistent set is published.
            return DisplayOnly();
        }
    }

    /// <summary>Разбор уже выполняющегося пакета приведённой формы; SQL здесь не выполняется.</summary>
    internal static Result Read(DbDataReader r, int contractId, bool captureProcurementIdentity, CancellationToken token,
        Action<CostMaterialsData>? displayReady = null, SqlTransaction? transaction = null, bool captureRootExtras = false)
    {
        var owner = (long)contractId;
        DocumentRow? document = null;
        var systems = new Dictionary<long, (string Name, long? Parent, long? Order)>();
        var bands = new Dictionary<long, DisplayBand>();
        var positionCount = 0;
        static bool Flag(IDataRecord row, int i) => !row.IsDBNull(i) && SqlFlag.Read(row, i);
        static long? Order(IDataRecord row, int ordinal) => row.IsDBNull(ordinal) ? null : SqlInteger.ReadInt64(row, ordinal);
        token.ThrowIfCancellationRequested();
        // A missing/failed selection has no usable partial markup proof. Do not retain
        // origins or decode optional operands for the remainder of an inadmissible table.
        List<SqlMaterialMarkupOriginal.RootCoordinate>? roots = null;
        Dictionary<long, SqlMaterialMarkupOriginal>? operands = null;
        var operandReader = new SqlMaterialMarkupOriginal.OperandReader(owner);
        Dictionary<long,RootExtra>? extras=captureRootExtras && transaction?.Connection is not null &&
            transaction.IsolationLevel==IsolationLevel.Snapshot ? new() : null;
        var extraBudget=new SqlFeedProjectionBudget();
        void DropMarkup() { roots = null; operands = null; extras=null; }
        void CaptureHeader(DbDataReader row, SqlWriteValue? objectArchive)
        {
            token.ThrowIfCancellationRequested();
            if (SqlInteger.ReadInt64(row, 0) != owner) return;
            if (document.HasValue) throw new SqlWriteDependencyException("Неоднозначный договор материалов.");
            document = new(row.IsDBNull(12) ? 0m : Money.FromDouble(Convert.ToDouble(row.GetValue(12), CultureInfo.InvariantCulture)),
                row.IsDBNull(15) ? null : Money.FromDouble(Convert.ToDouble(row.GetValue(15), CultureInfo.InvariantCulture)),
                row.IsDBNull(16) ? "" : row.GetString(16), Flag(row,7), objectArchive?.Value is { } archived &&
                !SqlFlag.Require(archived) && Flag(row,19) && Flag(row,20) && !Flag(row,21),
                SqlServerCostSummary.ReadMaterialsRowRounding(row,8,22));
            if (document.Value.MarkupOwner) { roots = []; operands = []; }
        }

        // The graph reads every owner's systems once in native ID order. Keep the
        // displayed owner's rows, including empty sections; never use linked-stage rows.
        void CaptureSystem(DbDataReader row)
        {
            token.ThrowIfCancellationRequested();
            if (SqlInteger.ReadInt64(row, 2) != owner) return;
            if (!systems.TryAdd(SqlInteger.ReadInt64(row, 0), (row.IsDBNull(1) ? "" : row.GetString(1),
                Order(row, 5), Order(row, 6)))) throw new SqlLinkedFinancialGraph.IncompleteMaterialSystems();
        }

        // Каждая строка позиций пакета: таблица и выбор наценки — только строки открытого
        // документа, входящие в КП; граф получает все строки прежним разбором.
        void Capture(DbDataReader row)
        {
            token.ThrowIfCancellationRequested();
            if (SqlInteger.ReadInt64(row, ContractId) != owner || Flag(row, OutOfKp)) return;
            var position = SqlServerCostSummary.ReadMaterialsPosition(row, PositionOrdinals, captureProcurementIdentity);
            if (!bands.TryGetValue(position.SystemId, out var band))
            {
                if (!systems.ContainsKey(position.SystemId)) throw new SqlLinkedFinancialGraph.IncompleteMaterialSystems();
                bands.Add(position.SystemId, band = new());
            }
            band.Add(position, Order(row, PositionOrder));
            positionCount = checked(positionCount + 1);
            if (position.ParentId is not null || roots is null || operands is null) return;
            if (roots.Count == SqlPurchasePriceKeyCommand.MaxOwnedPositions)
            {
                DropMarkup(); // this extra owner root proves the WHOLE selection is over budget
                return;
            }
            try
            {
                var operand=operandReader.Read(row,position.Id,quantityOrdinal:18,workCostOrdinal:21,workSellOrdinal:20);
                operands.Add(position.Id,operand);
                if(extras is not null && !position.Work && !position.IsAreaSummary)
                {
                    if(extras.Count==SqlFeedSnapshot.MaxLargeRows)extras=null;
                    else try
                    {
                        extraBudget.Charge(row,24);extraBudget.Charge(row,23);
                        extras.Add(position.Id,new(SqlWriteValue.From(row.IsDBNull(18)?null:row.GetDouble(18)),
                            operand.Sale.Identity.WithProjectedText(row,"cost_note",24),
                            operand.Sale.Identity.WithProjectedText(row,"cost_color",23)));
                    }
                    catch(SqlWriteDependencyException) {extras=null;}
                }
                // Reuse the strings from the display decoder, preserving SQL NULL for membership.
                roots.Add(new(position.Id, position.SystemId,
                    row.IsDBNull(3) ? null : position.Name, row.IsDBNull(4) ? null : position.Unit));
            }
            catch (SqlWriteDependencyException) { DropMarkup(); }
        }

        // Position order in the graph is native id. The existing display order and
        // all rows are known before the act/act-line proof, not after it.
        CostMaterialsData? display = null;
        CostMaterialsData BuildDisplay()
        {
            token.ThrowIfCancellationRequested();
            var header = document ?? throw new IncompleteHeader();
            var sections = systems.OrderBy(s => s.Value.Order).ThenBy(s => s.Key)
                .Select(s => (Id: s.Key, s.Value.Name, s.Value.Parent.HasValue, s.Value.Parent)).ToArray();
            // The first two position sort keys are exactly the section order above. Empty
            // sections stay in the display metadata; no foreign system enters the bands.
            List<CostMaterialsPosition> ordered;
            if (bands.Count == 1)
            {
                var band = bands.Values.First().InOrder();
                ordered = band as List<CostMaterialsPosition> ?? band.ToList();
            }
            else
            {
                ordered = new(positionCount);
                foreach (var section in sections)
                {
                    token.ThrowIfCancellationRequested();
                    if (bands.TryGetValue(section.Id, out var band)) ordered.AddRange(band.InOrder());
                }
            }
            token.ThrowIfCancellationRequested();
            return new(sections, ordered.AsReadOnly(), header.TransportAmount, header.TransportCost, header.Locked)
                { TransportNoteJson = header.NoteJson, NativeRowRounding = header.RowRounding };
        }
        var graph = SqlLinkedFinancialGraph.Read(owner, r, new(Capture, PositionGraphOrdinals,
            displayReady is null ? null : () => displayReady(display = BuildDisplay()))
            { MaterialContractRow = CaptureHeader, MaterialSystemRow = CaptureSystem }, transaction);
        token.ThrowIfCancellationRequested();

        var markup = default(Markup);
        // Прежний допуск: от 1 до MaxOwnedPositions корневых строк, точный состав и дайджест.
        if (roots is { Count: >= 1 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions } && operands is not null)
        {
            try
            {
                var membership = SqlMaterialMarkupOriginal.Membership(roots, out var digest);
                // Each retained root and unique operand was added together by Capture.
                // Keep the membership check, but hand off the privately owned dictionary.
                if (membership.Length != operands.Count)
                    throw new SqlWriteDependencyException("Material selection changed ownership or membership.");
                for (var i = 0; i < membership.Length; i++)
                    if (!operands.ContainsKey(membership[i]) || i != 0 && membership[i - 1] >= membership[i])
                        throw new SqlWriteDependencyException("Material selection changed ownership or membership.");
                markup = new(operands, membership, digest);
            }
            catch (SqlWriteDependencyException) { markup = null; }
        }
        var data=display ?? BuildDisplay();
        return new(data)
        { Markup = markup, Graph = graph, GraphRequested = true,
          NativeRoots = markup is not null && extras is not null && transaction is not null
              ? new PlainRoots(transaction,owner,data,markup,extras) : null };
    }
}
