using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One native bulk-markup operand set, captured with the displayed snapshot.</summary>
internal sealed record SqlMaterialMarkupOriginal(SqlPurchasePriceOriginal Sale,
    SqlPurchasePriceOriginal Plan, long? ProcurementId, SqlWriteValue Fact)
{
    // Null reference means quantity was not requested. A captured SQL NULL is a value.
    internal SqlWriteValue? Quantity { get; init; }
    // These optional native planning operands follow the same convention:
    // a present SqlWriteValue can contain SQL NULL, not a missing column.
    internal SqlWriteValue? WorkCost { get; init; }
    internal SqlWriteValue? WorkSell { get; init; }
    // Contractual SMR rate (КП), not either internal Summary work scalar.
    internal SqlWriteValue? WorkPrice { get; init; }
    internal long PositionId => Sale.PositionId;
    internal SqlPurchasePriceOriginal Target(bool priceFromCost) => priceFromCost ? Sale : Plan;

    internal static long[] ReadRootMembership(SqlConnection connection, SqlTransaction transaction, long contractId)
        => ReadRootMembership(connection, transaction, contractId, out _);

    internal static long[] ReadRootMembership(SqlConnection connection, SqlTransaction transaction, long contractId,
        out string selectionDigest)
    {
        using var command = new SqlCommand("""
            SELECT TOP(10002) p.id,p.system_id,p.name,p.unit FROM dbo.positions p
            JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@contract AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0
            ORDER BY p.id
            """, connection, transaction);
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        using var reader = command.ExecuteReader();
        var roots = new List<RootCoordinate>();
        while (reader.Read())
            roots.Add(new(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        return Membership(roots, out selectionDigest);
    }

    /// <summary>One native root coordinate; a SQL NULL name or unit stays null for the digest.</summary>
    internal readonly record struct RootCoordinate(long Id, long SystemId, string? Name, string? Unit);

    // The same bounded selection digest for a native membership query and for roots
    // already read inside the caller's Materials Snapshot batch.
    internal static long[] Membership(IReadOnlyList<RootCoordinate> roots, out string selectionDigest)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true);
        foreach (var root in roots)
        {
            writer.Write(root.Id); writer.Write(root.SystemId);
            writer.Write(root.Name is not null);
            if (root.Name is not null) writer.Write(root.Name);
            writer.Write(root.Unit is not null);
            if (root.Unit is not null) writer.Write(root.Unit);
            if (buffer.Length > SqlWriteBinaryCodec.MaxPayloadBytes)
                throw new SqlWriteDependencyException("Material selection coordinate budget exceeded.");
        }
        if (roots.Count > SqlPurchasePriceKeyCommand.MaxOwnedPositions) throw new SqlWriteDependencyException("Material membership exceeds the atomic budget.");
        writer.Flush();
        selectionDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buffer.ToArray()));
        return roots.Select(root => root.Id).ToArray();
    }

    // Columns 0..OperandColumns-1 of the native operand statement. The shared Materials batch
    // (SqlMaterialsSnapshotRead) starts its positions row with exactly these columns.
    internal const int OperandColumns = 15;

    internal const string OperandFields =
        "p.system_id,c.object_id,p.name,p.unit,p.catalog_item_id,p.price,c.name,sy.name,c.form,p.purchase_price,p.formulas,";
    private const string XmlOperandSelection = """
            FROM @targets.nodes('/targets/t') x(t)
            JOIN dbo.positions p ON p.id=x.t.value('@id','bigint')
            """;
    private const string XmlOperandOrder = "ORDER BY x.t.value('@n','int')";
    private const string MaterialOperandsCommand = "SELECT pm.epoch," + OperandFields + "pr.id,pr.cost_price,p.id " +
        XmlOperandSelection + "\n" + """
            JOIN dbo.systems sy ON sy.id=p.system_id
            JOIN dbo.contracts c ON c.id=sy.contract_id
            JOIN dbo.objects o ON o.id=c.object_id
            CROSS JOIN dbo.gmc_write_protocol pm
            LEFT JOIN dbo.procurement pr WITH (HOLDLOCK) ON pr.position_id=p.id
            WHERE c.id=@contract AND pm.id=1 AND pm.protocol_version=2
              AND EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32')
              AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 AND o.archived=0
              AND NOT EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)
            """ + "\n" + XmlOperandOrder;

    internal static string MaterialOperandSql(bool snapshotRead,bool includeQuantity=false,bool includeWork=false,bool includeWorkPrice=false)
    {
        var sql=snapshotRead ? MaterialOperandsCommand.Replace("LEFT JOIN dbo.procurement pr WITH (HOLDLOCK)",
            "LEFT JOIN dbo.procurement pr", StringComparison.Ordinal) : MaterialOperandsCommand;
        // The ordinary markup/shared prefix is unchanged; only the typed financial-root
        // read requests the existing native qty column as an additional operand.
        return includeQuantity || includeWork || includeWorkPrice ? sql.Replace("pr.id,pr.cost_price,p.id ",
            "pr.id,pr.cost_price,p.id"+(includeQuantity?",p.qty":"")+(includeWork?",p.work_cost,p.work_sell":"")+
                (includeWorkPrice?",p.work_price":"")+" ",StringComparison.Ordinal):sql;
    }

    // One retained-plan financial-root proof already pins an exact @position
    // and @owner. Reuse the same native projection and procurement range lock
    // without materializing an XML selection for that one physical root.
    internal static string PointOperandSql(bool includeQuantity,bool includeWork=false,bool includeWorkPrice=false) =>
        MaterialOperandSql(snapshotRead:false,includeQuantity:includeQuantity,includeWork:includeWork,includeWorkPrice:includeWorkPrice)
            .Replace(XmlOperandSelection,"FROM dbo.positions p",StringComparison.Ordinal)
            .Replace("c.id=@contract","c.id=@owner AND p.id=@position",StringComparison.Ordinal)
            .Replace(XmlOperandOrder,"",StringComparison.Ordinal);

    internal static SqlMaterialMarkupOriginal DecodePointOperand(System.Data.Common.DbDataReader reader,
        long contractId,long position,bool includeQuantity,bool includeWork=false,bool includeWorkPrice=false)
    {
        if(reader.FieldCount!=OperandColumns+(includeQuantity?1:0)+(includeWork?2:0)+(includeWorkPrice?1:0))
            throw new SqlWriteDependencyException("Exact native material operand shape required.");
        return ReadOperands(reader,[position],new OperandReader(contractId),default,includeQuantity,includeWork,includeWorkPrice).Single();
    }

    internal static IReadOnlyList<SqlMaterialMarkupOriginal> ReadCurrent(SqlConnection connection,
        SqlTransaction transaction, long contractId, IReadOnlyList<long> ids, bool snapshotRead = false,
        CancellationToken token = default,bool includeQuantity=false,bool includeWork=false,bool includeWorkPrice=false)
    {
        if (snapshotRead && (!ReferenceEquals(transaction.Connection, connection) || transaction.IsolationLevel != IsolationLevel.Snapshot))
            throw new InvalidOperationException("Снимок исходных закупок требует активный SNAPSHOT.");
        if (contractId <= 0 || ids.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count)
            throw new ArgumentException("Exact bounded material selection required.");
        using var command = CreateOperandCommand(connection,transaction,contractId,ids,snapshotRead,includeQuantity,includeWork,includeWorkPrice);
        using var cancellation=SqlReadCancellation.Register(command,token);
        using var reader=SqlReadCancellation.ExecuteReader(command,token);
        return ReadOperands(reader, ids, new OperandReader(contractId), token,includeQuantity,includeWork,includeWorkPrice);
    }

    private static SqlCommand CreateOperandCommand(SqlConnection connection,SqlTransaction transaction,long contractId,
        IReadOnlyList<long> ids,bool snapshotRead,bool includeQuantity=false,bool includeWork=false,bool includeWorkPrice=false)
    {
        var command=new SqlCommand(MaterialOperandSql(snapshotRead,includeQuantity,includeWork,includeWorkPrice),connection,transaction);
        try { BindOperands(command,contractId,ids); return command; }
        catch { command.Dispose(); throw; }
    }

    private static void BindOperands(SqlCommand command, long contractId, IReadOnlyList<long> ids)
    {
        var xml = new XElement("targets", ids.Select((id, ordinal) =>
            new XElement("t", new XAttribute("id", id), new XAttribute("n", ordinal)))).ToString(SaveOptions.DisableFormatting);
        command.Parameters.Add("@targets", SqlDbType.Xml).Value = xml;
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
    }

    private static IReadOnlyList<SqlMaterialMarkupOriginal> ReadOperands(System.Data.Common.DbDataReader reader,
        IReadOnlyList<long> ids, OperandReader operands, CancellationToken token,bool includeQuantity=false,bool includeWork=false,bool includeWorkPrice=false)
    {
        if((includeQuantity || includeWork || includeWorkPrice) && reader.FieldCount!=OperandColumns+(includeQuantity?1:0)+(includeWork?2:0)+(includeWorkPrice?1:0))
            throw new SqlWriteDependencyException("Exact native material operand columns required.");
        int workOrdinal=OperandColumns+(includeQuantity?1:0);
        var result = new List<SqlMaterialMarkupOriginal>(ids.Count);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (result.Count >= ids.Count) throw new SqlWriteDependencyException("Duplicate material procurement membership.");
            if (SqlInteger.ReadInt64(reader, 14) != ids[result.Count])
                throw new SqlWriteDependencyException("Material selection changed order or membership.");
            result.Add(operands.Read(reader,ids[result.Count],includeQuantity?OperandColumns:null,
                includeWork?workOrdinal:null,includeWork?workOrdinal+1:null,includeWorkPrice?workOrdinal+(includeWork?2:0):null));
        }
        if (result.Count != ids.Count) throw new SqlWriteDependencyException("Material selection changed ownership or membership.");
        return result;
    }

    // Cumulative text/formula budgets of one operand selection. The native operand
    // query above and the shared Materials batch (SqlMaterialsSnapshotRead) expose the
    // same fifteen columns, so both decode a row here with the same identity constructor.
    internal sealed class OperandReader(long contractId)
    {
        private long bytes;
        private readonly SqlFeedProjectionBudget textBudget = new();

        internal SqlMaterialMarkupOriginal Read(IDataRecord reader, long positionId,int? quantityOrdinal=null,int? workCostOrdinal=null,int? workSellOrdinal=null,int? workPriceOrdinal=null)
        {
            if(workCostOrdinal.HasValue!=workSellOrdinal.HasValue)throw new SqlWriteDependencyException("Exact native work pair required.");
            textBudget.ChargeIdentity(reader);
            var formulaLength = reader.IsDBNull(11) ? 0 : reader.GetChars(11, 0, null, 0, 0);
            if (formulaLength > SqlWriteBinaryCodec.MaxTextLength || formulaLength * 2 > SqlWriteBinaryCodec.MaxPayloadBytes - bytes)
                throw new SqlWriteDependencyException("Material formula budget exceeded.");
            bytes += formulaLength * 2;
            textBudget.Charge(formulaLength);
            var identity = new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture: true);
            var formulas = SqlWriteValue.From(reader.IsDBNull(11) ? null : reader.GetString(11));
            SqlWriteValue Number(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal));
            return new(new(identity, Number(6), formulas, SqlPositionNumericField.SalePrice),
                new(identity, Number(10), formulas, SqlPositionNumericField.PurchasePrice),
                reader.IsDBNull(12) ? null : SqlInteger.ReadInt64(reader, 12), Number(13))
                {Quantity=quantityOrdinal is int qty?Number(qty):null,
                    WorkCost=workCostOrdinal is int cost?Number(cost):null,WorkSell=workSellOrdinal is int sell?Number(sell):null,
                    WorkPrice=workPriceOrdinal is int workPrice?Number(workPrice):null};
        }
    }

    // A one-call handoff, never a cross-transaction cache. An unproved or
    // incomplete selection falls back to ReadCurrent for the entire display order.
    internal sealed class SummarySelection(SqlTransaction tx, long contract, long[] ids,
        IReadOnlyDictionary<long, long>? procurements = null,bool includeQuantity=false,bool includeWork=false)
    {
        private readonly long[] purchased = ids.Where(id => procurements?.ContainsKey(id) == true).ToArray();
        private IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? partial;
        private OperandReader? partialOperands;
        private Guid captureEpoch;
        internal HashSet<long> Wanted { get; } = ids.ToHashSet();
        internal bool IncludesIndependent => purchased.Length < ids.Length;
        internal bool IncludeQuantity => includeQuantity;
        internal bool IncludeWork => includeWork;
        internal IReadOnlyList<SqlMaterialMarkupOriginal>? Complete { get; private set; }

        // The handoff can only complete the exact displayed selection that
        // requested it. A changed order, fact or procurement membership must
        // take the existing full read against the current Snapshot instead.
        internal bool MatchesDisplayedSelection(IReadOnlyList<CostSummaryRow> displayed)
        {
            if(displayed.Count!=ids.Length) return false;
            for(var i=0;i<ids.Length;i++)
            {
                var row=displayed[i];
                var expected=procurements is not null && procurements.TryGetValue(row.Id,out var id)?(long?)id:null;
                if(row.Id!=ids[i] || !row.ProcurementIdentityKnown || row.Fact || row.FactPrice.HasValue ||
                    row.NativeProcurementId!=expected) return false;
            }
            return true;
        }
        internal bool Matches(SqlTransaction current, long owner) =>
            owner == contract && ReferenceEquals(current, tx) && current.Connection is not null &&
            current.IsolationLevel == IsolationLevel.Snapshot && ids.Length is > 0 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
            Wanted.Count == ids.Length && ids.All(id => id > 0) && (procurements is null || purchased.Length == procurements.Count &&
                procurements.Values.All(id => id > 0));

        // The independent quantity statement already decodes every eligible row
        // without procurement when the selection includes any. Only its disjoint,
        // displayed procurement IDs need the canonical plan SELECT, as a second
        // result set of the same command. All-purchased selections keep the first
        // statement narrow: no ordinary plan operands to decode there.
        internal void AppendPurchased(SqlCommand command)
        {
            if (purchased.Length == 0) return;
            command.CommandText += "\n" + MaterialOperandSql(snapshotRead:true,includeQuantity:includeQuantity,includeWork:includeWork);
            BindOperands(command, contract, purchased);
        }

        // The independent absence statement appends qty after extra_json so the
        // existing ordinary-area decoder retains its exact operand ordinal.
        internal SqlMaterialMarkupOriginal ReadIndependent(IDataRecord reader,long id,OperandReader operands)
        {
            if(reader.FieldCount!=OperandColumns+1+(includeQuantity?1:0)+(includeWork?2:0))
                throw new SqlWriteDependencyException("Exact independent Summary operand shape required.");
            int workOrdinal=OperandColumns+1+(includeQuantity?1:0);
            return operands.Read(reader,id,includeQuantity?OperandColumns+1:null,includeWork?workOrdinal:null,includeWork?workOrdinal+1:null);
        }

        internal bool ReadPurchased(System.Data.Common.DbDataReader reader, Dictionary<long, SqlMaterialMarkupOriginal>? found,
            OperandReader operands, CancellationToken token)
        {
            if (purchased.Length == 0) return true;
            if (!reader.NextResult() || found is null) return false;
            foreach (var row in ReadOperands(reader,purchased,operands,token,includeQuantity,includeWork))
                if (!found.TryAdd(row.PositionId, row)) return false;
            return true;
        }

        internal void Reset()
        {
            Complete=null; partial=null; partialOperands=null; captureEpoch=Guid.Empty;
        }

        // A successful yet incomplete quantity result may omit roots eligible
        // for the plan editor. Retain only native, exact displayed coordinates;
        // the purchased suffix must already have been decoded completely.
        internal void Finish(IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? found,Guid epoch,OperandReader? operands=null)
        {
            Reset();
            if(found is null || epoch==Guid.Empty || found.Count==0 || found.Count>ids.Length ||
                !found.All(p=>Wanted.Contains(p.Key) && MatchesRow(p.Key,p.Value,procurements) &&
                    (!includeQuantity || p.Value.Quantity is not null) && (!includeWork || p.Value is {WorkCost:not null,WorkSell:not null}) &&
                    p.Value.Sale.ContractId==contract && p.Value.Plan.ContractId==contract &&
                    p.Value.Sale.ProtocolEpoch==epoch && p.Value.Plan.ProtocolEpoch==epoch)) return;
            captureEpoch=epoch;
            Complete=OrderComplete(ids,found,procurements);
            if(Complete is null && operands is not null && found.Count<ids.Length && purchased.All(found.ContainsKey))
            {
                partial=found;
                partialOperands=operands; // retain the SAME cumulative raw byte budget
            }
        }

        internal long[]? MissingPositions(Guid epoch) =>
            epoch==captureEpoch && partial is { } rows && partialOperands is not null
                ? ids.Where(id=>!rows.ContainsKey(id)).ToArray() : null;

        internal IReadOnlyList<SqlMaterialMarkupOriginal>? ReadComplete(SqlConnection connection,SqlTransaction current,
            long owner,Guid epoch,IReadOnlyList<CostSummaryRow> displayed,CancellationToken token)
        {
            if(!Matches(current,owner) || !ReferenceEquals(current.Connection,connection) || captureEpoch!=epoch ||
                !MatchesDisplayedSelection(displayed)) return null;
            if(Complete is not null) return Complete;
            if(MissingPositions(epoch) is not {Length:>0} missing) return null;
            // Do not read the successful original rows again. The exact same
            // canonical operands query reads just the missing positions.
            try
            {
                using var cmd=CreateOperandCommand(connection,current,owner,missing,snapshotRead:true,includeQuantity:includeQuantity,includeWork:includeWork);
                using var cancellation=SqlReadCancellation.Register(cmd,token);
                using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
                return DecodeMissing(reader,missing,epoch,token);
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or OverflowException or FormatException or InvalidDataException)
            { Reset(); return null; } // the caller retains the old complete fallback
        }

        internal IReadOnlyList<SqlMaterialMarkupOriginal>? DecodeMissing(System.Data.Common.DbDataReader reader,long[] missing,Guid epoch,CancellationToken token)
        {
            if(MissingPositions(epoch) is not { } expected || !expected.SequenceEqual(missing)) return null;
            var found=new Dictionary<long,SqlMaterialMarkupOriginal>(partial!);
            var operands=partialOperands!;
            // One-use handoff: a rejected suffix must not lend its budget again.
            partial=null; partialOperands=null;
            foreach(var row in ReadOperands(reader,missing,operands,token,includeQuantity,includeWork))
            {
                if(!MatchesRow(row.PositionId,row,procurements) || row.Sale.ContractId!=contract || row.Plan.ContractId!=contract ||
                    row.Sale.ProtocolEpoch!=epoch || row.Plan.ProtocolEpoch!=epoch || !found.TryAdd(row.PositionId,row)) return null;
            }
            if(reader.NextResult()) return null;
            return Complete=OrderComplete(ids,found,procurements);
        }
    }

    private static bool MatchesRow(long id,SqlMaterialMarkupOriginal row,IReadOnlyDictionary<long,long>? procurements) =>
        row.PositionId==id && row.Plan.PositionId==id && row.ProcurementId==(procurements is not null && procurements.TryGetValue(id,out var expected) ? (long?)expected : null) &&
        row.Fact.Value is null;

    internal static IReadOnlyList<SqlMaterialMarkupOriginal>? OrderComplete(long[] ids,
        IReadOnlyDictionary<long, SqlMaterialMarkupOriginal>? rows, IReadOnlyDictionary<long, long>? procurements = null)
    {
        if (rows is null || rows.Count != ids.Length) return null;
        var ordered = new SqlMaterialMarkupOriginal[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            if (!rows.TryGetValue(ids[i], out var row) || !MatchesRow(ids[i],row,procurements)) return null;
            ordered[i] = row;
        }
        return ordered;
    }

    internal static decimal? SummaryPlanDisplay(SqlWriteValue price) => price.Value switch
    {
        null => null,
        double number when double.IsFinite(number) => Money.FromDouble(number),
        _ => throw new SqlWriteDependencyException("Недоступен исходный плановый закуп Сводной.")
    };

    // Both the completed handoff and a fresh full read must describe the
    // very same displayed native roots. In particular, equal displayed
    // money does not prove that the underlying procurement is unchanged.
    // Ordinary ineligible roots still use the existing graph predicate.
    internal static IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? BindSummaryPlans(
        SqlFinancialGraphOriginal graph,IReadOnlyList<CostSummaryRow> displayed,
        IReadOnlyList<SqlMaterialMarkupOriginal> native,CancellationToken token)
    {
        if(displayed.Count!=native.Count) return null;
        var owner=graph.Identity;
        var supports=SqlFinancialGraphCommand.SummaryPlanSelection(graph,displayed.Count,token);
        var result=new Dictionary<long,SqlMaterialMarkupOriginal>();
        for(var i=0;i<displayed.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var shown=displayed[i];var row=native[i];
            if(row.PositionId!=shown.Id || row.Plan.PositionId!=shown.Id || row.Plan.ContractId!=owner.ContractId ||
                row.Sale.ContractId!=owner.ContractId || row.Plan.ProtocolEpoch!=owner.ProtocolEpoch || row.Sale.ProtocolEpoch!=owner.ProtocolEpoch ||
                row.Plan.Identity.SystemId!=shown.SystemId || row.Plan.Identity.ObjectId!=owner.ObjectId ||
                (row.Plan.Identity.Name.Value as string??"")!=shown.Name || (row.Plan.Identity.Unit.Value as string??"")!=shown.Unit ||
                shown.Fact || shown.FactPrice.HasValue || row.Fact.Value is not null ||
                shown.ProcurementIdentityKnown && shown.NativeProcurementId!=row.ProcurementId ||
                SummaryPlanDisplay(row.Plan.Price)!=shown.Plan) return null;
            if(shown.Plan==shown.UCost && supports(row) &&
                (!SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(graph,row,token) ||
                    shown.ProcurementIdentityKnown && SqlFinancialGraphCommand.MatchesLinkedPlanNative(row,shown.NativeProcurementId,shown.NativeReadValues,shown.NativeCostValues)) &&
                !result.TryAdd(shown.Id,row)) return null;
        }
        return result;
    }

    internal static decimal? Decimal(SqlWriteValue value) => value.Value switch
    {
        null => null,
        double number when double.IsFinite(number) => Convert.ToDecimal(number, CultureInfo.InvariantCulture),
        _ => throw new SqlWriteDependencyException("Finite native material price required.")
    };
}
