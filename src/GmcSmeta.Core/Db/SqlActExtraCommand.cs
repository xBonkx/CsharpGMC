using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Ordinary draft extra lines. The existing domain writers execute
/// inside the scoped transaction. Shared price edits and ordinary copy-on-write
/// preserve other act lines; unsupported auxiliary references and formulas fail closed.</summary>
internal sealed partial class SqlActExtraCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_act_extra";
    internal enum Action { Add, Edit, Delete, Move, Quantity, UndoClone }
    internal sealed record Position(long Id,int Order,string Name,string Unit,double Qty,double Price,
        bool Extra,bool Root,bool Unsafe,bool CanonicalNew,bool Copyable,string Other,bool Shared,double RemainingQty,
        string? Number,bool CanonicalClone,bool RetainOnDelete=false,long SystemId=0);
    internal sealed record Line(long Id,long PositionId,double Qty,string Formula,double Price,double WorkPrice);
    internal sealed record PeerLine(long ActId,long ContractId,bool Signed,Line Line);
    // Record equality alone treats +0 and -0 as equal. Use the same exact
    // native FLOAT contract as the journal for both direct and graph readback.
    private static bool SameFloat(double left,double right) =>
        BitConverter.DoubleToInt64Bits(left)==BitConverter.DoubleToInt64Bits(right);

    private static bool SameNative(Position? left,Position? right) => left==right &&
        (left is null || right is not null && SameFloat(left.Qty,right.Qty) &&
            SameFloat(left.Price,right.Price) && SameFloat(left.RemainingQty,right.RemainingQty));

    private static bool SameNative(Line? left,Line? right) => left==right &&
        (left is null || right is not null && SameFloat(left.Qty,right.Qty) &&
            SameFloat(left.Price,right.Price) && SameFloat(left.WorkPrice,right.WorkPrice));

    private static bool SameNative(PeerLine left,PeerLine right) =>
        left==right && SameNative(left.Line,right.Line);

    private static bool SameNativeSequence<T>(IEnumerable<T> actual,IEnumerable<T> expected,Func<T,T,bool> equal)
    {
        using var a=actual.GetEnumerator();
        using var b=expected.GetEnumerator();
        while(a.MoveNext())
            if(!b.MoveNext() || !equal(a.Current,b.Current)) return false;
        return !b.MoveNext();
    }

    internal sealed record ProtectedDeletionEvidence(int Count,string Digest,
        [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? HierarchyDigest=null);
    internal sealed record Original(SqlActChargeOriginal Header,long SystemId,string SystemDigest,
        double Smr,double Transport,IReadOnlyList<Position> Positions,IReadOnlyList<Line> Lines,
        IReadOnlyList<PeerLine> PeerLines,long? LinkedDeletionTarget=null,bool RemainingFormulaValuesExact=true,
        ProtectedDeletionEvidence? ProtectedDeletion=null,FormulaDeletionPlan? FormulaDeletion=null,string DeletionInputFormula="",
        long? ProtectedEditTarget=null,long? PositiveQuantityTarget=null)
    {
        internal SqlStageTargetCommand.TagWitness? PayableTag {get;init;}
        internal SqlServerActs.ActInfo? PayableAct {get;init;}
        internal PayableLegalProof? PayableLegal {get;init;}
        internal IReadOnlyDictionary<long,long>? PrivatePayableOwners {get;init;}
        internal IReadOnlySet<long>? PayableSystems {get;init;}
        internal IReadOnlySet<long>? AllocationSystems {get;init;}
        internal IReadOnlyList<AllocationOwner>? AllocationOwners {get;init;}
        internal string PayableDigest=>AllocationOwners is null ? Digest :
            SqlActSignatureCommand.Digest(new {Digest,AllocationOwners});
        internal IReadOnlySet<long>? PayablePositionSystems {get;init;}
        internal IReadOnlyList<(long Id,string Name,long Parent)>? PayableHierarchy {get;init;}
        internal bool MatchesPayableHierarchy(SqlServerActs.ActSheetData sheet)
        {
            if(AllocationSystems is not null && !AllocationSystems.SetEquals(sheet.Systems.Select(s=>s.SystemId))) return false;
            if(AllocationOwners is { } owners)
            {
                var mapped=sheet.Positions.Where(p=>p.LineId.HasValue).ToDictionary(p=>p.PositionId,p=>p.SystemId);
                if(mapped.Count!=owners.Count || owners.Any(o=>!mapped.TryGetValue(o.PositionId,out var system) || system!=o.SystemId)) return false;
            }
            if(PayableHierarchy is not { } tree) return true;
            if(PayablePositionSystems is not { } scopedSystems || !SqlServerActs.ProjectActSystems(tree).SequenceEqual(sheet.Systems) ||
                Positions.Any(p=>!scopedSystems.Contains(p.SystemId))) return false;
            // A selected native section or subsection may become empty.
            // Verify its displayed root membership and the same SQL order,
            // including ordinary KP rows without an act line.
            var ranks=tree.Select((s,i)=>(s.Id,i)).ToDictionary(s=>s.Id,s=>s.i);
            var expected=Positions.Where(p=>p.Root).ToDictionary(p=>p.Id);
            var previousRank=-1; var previousOrder=0; long previousId=0;
            foreach(var row in sheet.Positions)
            {
                if(!scopedSystems.Contains(row.SystemId)) continue;
                if(!expected.Remove(row.PositionId,out var p) || p.SystemId!=row.SystemId || p.Extra!=row.OutOfKp ||
                    !ranks.TryGetValue(row.SystemId,out var rank) || rank<previousRank ||
                    rank==previousRank && (p.Order<previousOrder || p.Order==previousOrder && p.Id<=previousId)) return false;
                previousRank=rank; previousOrder=p.Order; previousId=p.Id;
            }
            return expected.Count==0;
        }
        internal bool FlatPayableSystem {get;init;}
        internal Original? ForPrivatePayable(long id) =>
            LinkedDeletionTarget==id ? this :
            PayableAct is not null && ProtectedDeletion is { } links && (links.Count==0 || PayableLegal is not null) &&
                PrivatePayableOwners?.TryGetValue(id,out var system)==true
                ? this with { LinkedDeletionTarget=id,SystemId=system } : null;
        internal bool HasLinkedExtras {get;init;}
        // Only the native reader can prove the @ values for this exact set of
        // act lines, against ordinary source IDs owned by the same contract.
        internal PayableFormulaProof? PayableFormulas {get;init;}
        internal string? DeletionHierarchyDigest {get;init;}
        internal bool AllowDeletionFinancialMetadata {get;init;}
        internal bool AllowDeletionChildStage {get;init;}
        // Same native DS witness as special positional work. It protects the
        // transaction's real predecessor, not another user's earlier DS edit.
        internal SqlActQuantityCommand.SpecialWorkWitness? SpecialRequisites {get;init;}
        internal string Digest => SqlActSignatureCommand.Digest(new
        { Header.Identity,Header.Value,SystemId,SystemDigest,Smr,Transport,Positions,Lines,PeerLines,ProtectedDeletion,FormulaDeletion,DeletionInputFormula });
    }

    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Original original;
    internal KsFinancialPolicy.Amounts? PayableAfter {get;}
    internal bool MatchesPayableBasis(SqlServerActs.ActInfo act)=>original.PayableAct==act;
    internal bool MatchesPayableAfter(SqlServerActs.ActInfo? current) =>
        original.PayableAct is { } before && PayableAfter is { } a && current==
            (before with {Lines=before.Lines-1,Materials=a.Materials,Vat=a.Vat,Ks3Net=a.Ks3Net,Total=a.Gross});
    internal SqlServerActs.ActSheetData PrivatePayableSheetAfter(SqlServerActs.ActSheetData sheet)
    {
        if(PayableAfter is null || sheet.NativeOwner!=(original.Header.Identity.ContractId,original.Header.ActId))
            throw new SqlWriteDependencyException("Изменился владелец листа КС-2.");
        SqlActQuantityCommand.RequireDisplayedExtraLines(null,sheet,original);
        if(!original.MatchesPayableHierarchy(sheet) ||
            original.Lines is [var only] && LeavesProvedEmptyAct(original,only) &&
            (original.PayableHierarchy is null &&
                !sheet.Systems.Any(s=>s.SystemId==original.SystemId && !s.IsSub && s.ParentId==0) ||
             !sheet.Positions.Any(p=>p.PositionId==positionId && p.SystemId==original.SystemId && p.OutOfKp)))
            throw new SqlWriteDependencyException("Изменился исходный раздел последней доппозиции КС-2.");
        // The native sheet contains ALL estimate roots, including an extra
        // retained by another act or protected links after its own line is
        // deleted. Only private orphan removal hides the physical position.
        var retained=shared || retainProtected;
        var position=original.Positions.Single(p=>p.Id==positionId);
        var rows=sheet.Positions.Where(p=>retained || p.PositionId!=positionId).Select(p=>p.PositionId!=positionId ? p :
            p with {QtyByKp=Money.FromDouble(position.RemainingQty),NumText="",LineId=null,LineQty=0m,
                LinePrice=0m,LineWorkPrice=0m,LineFormula="",NativeLineBits=null}).ToArray();
        if(!rows.Any(p=>p.OutOfKp && p.LineId.HasValue)) return sheet with {Positions=rows};
        if(original.PayableHierarchy is null && sheet.Systems.Any(s=>s.IsSub || s.ParentId!=0) ||
            sheet.Positions.Any(p=>p.OutOfKp && p.LineId.HasValue &&
                (original.PrivatePayableOwners?.TryGetValue(p.PositionId,out var owner)!=true || owner!=p.SystemId)))
            throw new SqlWriteDependencyException("Не подтверждены владельцы и порядок разделов доппозиций.");
        // NumberRows needs the original section names, not the child display label.
        var numbered=KsActSheetProjection.NumberRows(original.PayableHierarchy ??
            sheet.Systems.Select(s=>(s.SystemId,s.Label,s.ParentId)).ToArray(),rows,sheet.NumManual);
        return sheet with { Positions=numbered.Rows,RefNumbers=numbered.RefNumbers,RefDisplay=numbered.RefDisplay };
    }

    internal bool IsMoveInverse { get; }
    private readonly Action action;
    private readonly long positionId;
    private readonly string name,unit,quantityFormula;
    private readonly decimal requestedQty,requestedPrice;
    private readonly double? inverseLinePrice,restoredPrivateAggregate;
    private readonly bool nativeInverseEdit,preservePrice;
    private readonly double qty,price,linePrice;
    private readonly double expectedSmr,expectedPositionQty;
    private readonly bool shared,clone,retainProtected;
    private readonly IReadOnlyDictionary<long,int>? order;
    private readonly FormulaDeletionPlan? formulaDeletion;
    private readonly SqlWriteScopePlan scope;
    private Original? confirmedReadback;
    private sealed record ConfirmedClone(long Id,byte[]? Identity);
    private ConfirmedClone? confirmedClone;
    private readonly SqlActExtraCommand? cloneSource;
    private readonly long cloneId;
    private readonly byte[]? cloneReceiptIdentity;

    private static bool ValidNativePrice(double value) =>
        double.IsFinite(value) && value>=0d && value<=(double)NumberText.MaxNumber;

    // A real positive quantity can be saved before its price is entered.
    // Accept native +0, not a rounded displayed zero or negative zero.
    internal static bool IsPrivateRemovalPrice(double value) =>
        ValidNativePrice(value) && (value>0d || SameFloat(value,0d));

    // Metadata-only edits retain the exact SQL FLOAT, not the rounded dialog text.
    internal static (double Price,double? LinePrice) RetainedEditPrices(Position position,Line line)
    {
        var desired=position.Shared?line.Price:position.Price;
        if(line.PositionId!=position.Id || !ValidNativePrice(desired) || !ValidNativePrice(line.Price))
            throw new SqlWriteDependencyException("Исходные цены доппозиции не подтверждены.");
        return (desired,position.Shared?null:line.Price);
    }

    private SqlActExtraCommand(string nonce,Original original,Action action,long positionId,
        string name,string unit,decimal qty,decimal price,Guid operation,Guid session,
        int direction=0,long? anchorId=null,bool before=false,IReadOnlyDictionary<long,int>? inverseOrder=null,
        string quantityFormula="",(double Price,double? LinePrice)? nativeInverse=null,bool recalculateDeletion=false,
        double? nativeInverseAggregate=null,SqlActExtraCommand? reverseClone=null,byte[]? reverseCloneIdentity=null,
        bool preservePrice=false)
    {
        if(!Guid.TryParseExact(nonce,"N",out _)) throw new ArgumentException("Exact owned fixture nonce required.");
        if(original.LinkedDeletionTarget is long deletionTarget &&
            (action!=Action.Delete || deletionTarget!=positionId))
            throw new SqlWriteDependencyException("Оригинал связан с удалением другой доппозиции.");
        if(original.ProtectedEditTarget is long editTarget && (action is not (Action.Edit or Action.Move or Action.UndoClone) || editTarget!=positionId))
            throw new SqlWriteDependencyException("Оригинал связан с редактированием другой доппозиции.");
        // A narrow positive quantity original is bound to exactly one extra.
        // It must not grant metadata, deletion or a different target's capability.
        if(original.PositiveQuantityTarget is long quantityTarget &&
            (action!=Action.Quantity || quantityTarget!=positionId || original.ProtectedDeletion is null ||
                original.LinkedDeletionTarget.HasValue || original.ProtectedEditTarget.HasValue))
            throw new SqlWriteDependencyException("Оригинал связан с положительным объёмом другой доппозиции.");
        // Selected deletion reuses the exact gross/tag witness. Only pos
        // recalculates stored SMR; supported manual modes keep native amounts.
        var reviewedDeletion=action==Action.Delete && original.LinkedDeletionTarget==positionId &&
            (original.Header.Identity.GrossAdjustmentCents==0 || original.Header.Identity.SpecialForm is not null) &&
            (original.Header.Identity.SmrMode=="pos" ||
                SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,original.Header.Identity.SmrMode)) &&
            (original.Header.ExtraFinancialStorageDigest is null || original.AllowDeletionFinancialMetadata);
        if((original.AllowDeletionFinancialMetadata || original.AllowDeletionChildStage) && !reviewedDeletion)
            throw new SqlWriteDependencyException("Расширенный оригинал допустим только для выбранного удаления.");
        if((original.Header.Identity.GrossAdjustmentCents!=0 || original.Header.Identity.SectionJson.Length!=0 ||
            original.Header.Identity.SmrBySystem || original.Header.Identity.ManualTotalCents!=-1 ||
            original.Header.ExtraFinancialStorageDigest is not null) && !reviewedDeletion &&
            (original.ProtectedEditTarget!=positionId || action is not (Action.Edit or Action.Move or Action.UndoClone)))
            throw new SqlWriteDependencyException("Финансовая форма требует точного оригинала редактирования доппозиции.");
        if(original.Header.Identity.Form.Length!=0 &&
            (original.Header.Identity.SpecialForm is null || original.SpecialRequisites is null ||
                (original.ProtectedEditTarget!=positionId || action is not (Action.Edit or Action.Move or Action.UndoClone)) &&
                (original.LinkedDeletionTarget!=positionId || action!=Action.Delete)))
            throw new SqlWriteDependencyException("Особая форма доппозиции требует точного оригинала операции.");
        if(recalculateDeletion && (original.Header.Identity.ManualTotalCents>=0 || original.Header.Identity.SmrBySystem ||
            original.Header.Identity.SectionJson.Length!=0))
            throw new SqlWriteDependencyException("Нулевой ввод в финансовой форме требует полного графа КС-2.");
        if(original.PayableAct is not null)
        {
            if(action!=Action.Delete || recalculateDeletion ||
                (PayableAfter=PrivatePayableAfter(original,positionId)) is null)
                throw new SqlWriteDependencyException("Не подтверждён состав ручного итога удаляемой доппозиции.");
        }
        if(original.AllowDeletionFinancialMetadata && original.Header.NativeRequisites is not null &&
            (action!=Action.Delete || recalculateDeletion || PayableAfter is null && !CanDeleteSavedManualEmpty(original,positionId)))
            throw new SqlWriteDependencyException("Ручной итог требует отдельного оригинала пустой личной доппозиции.");
        FixtureNonce=nonce; this.original=original; this.action=action; this.positionId=positionId;
        this.name=nativeInverse.HasValue?name:name.Trim(); this.unit=nativeInverse.HasValue?unit:unit.Trim();
        this.quantityFormula=quantityFormula;
        requestedQty=qty; requestedPrice=price; this.qty=(double)qty; this.price=nativeInverse?.Price??(double)price;
        if(preservePrice && (action!=Action.Edit || nativeInverse.HasValue))
            throw new ArgumentException("Сохранение исходной цены допустимо только при прямом редактировании.");
        this.preservePrice=preservePrice;
        nativeInverseEdit=nativeInverse.HasValue || preservePrice;
        if(nativeInverseAggregate.HasValue && action!=Action.Quantity)
            throw new ArgumentException("Нативный агрегат допустим только при обратном изменении количества.");
        inverseLinePrice=nativeInverse?.LinePrice; linePrice=inverseLinePrice??this.price;
        if(nativeInverse.HasValue && (action!=Action.Edit ||
            !ValidNativePrice(this.price) || !ValidNativePrice(linePrice)))
            throw new ArgumentException("Недопустимая обратная цена строки КС.");
        if(original.DeletionInputFormula.Length!=0 && !recalculateDeletion)
            throw new SqlWriteDependencyException("Формульный оригинал требует подтверждённого нулевого ввода.");
        formulaDeletion=recalculateDeletion?original.FormulaDeletion:null;
        var h=original.Header; var changes=new List<SqlWriteChange>();
        var emptyDeletion=false;
        if((action is Action.Add or Action.Edit) && (this.name.Length==0 || this.name.Length>SqlWriteBinaryCodec.MaxTextLength ||
            this.unit.Length is <1 or >32 || price is <0m or >NumberText.MaxNumber ||
            action==Action.Add && (qty<=0.000001m || qty>NumberText.MaxNumber)))
            throw new ArgumentException("Недопустимые реквизиты доппозиции.");
        if(action==Action.UndoClone)
        {
            // Generated identities cannot be recreated with IDENTITY_INSERT by
            // the application role. Undo removes only the proven private copy;
            // Redo is the same forward operation with its own fresh identity.
            if(reverseClone is not {clone:true} || reverseClone.positionId!=positionId ||
                !ReferenceEquals(reverseClone.confirmedReadback,original))
                throw new SqlWriteDependencyException("Нет точного подтверждённого оригинала копирования.");
            cloneSource=reverseClone;
            cloneReceiptIdentity=reverseCloneIdentity?.ToArray();
            var old=reverseClone.original.Positions.Single(p=>p.Id==positionId);
            var source=original.Positions.Single(p=>p.Id==positionId);
            var oldLine=reverseClone.original.Lines.Single(l=>l.PositionId==positionId);
            var own=original.Lines.Single(l=>l.Id==oldLine.Id);
            cloneId=own.PositionId;
            var copy=RequirePosition(original,cloneId);
            if(cloneId==positionId || copy.Shared || copy.Unsafe || copy.RetainOnDelete ||
                !source.Shared || original.Lines.Any(l=>l.PositionId==positionId) ||
                !SameNative(source,old with {Qty=old.RemainingQty}) ||
                !SameNative(own,oldLine with {PositionId=cloneId,Price=reverseClone.linePrice}))
                throw new SqlWriteDependencyException("Копия или исходная доппозиция не совпадает с собственной правкой.");
            order=reverseClone.original.Positions.Where(p=>reverseClone.order!.ContainsKey(p.Id))
                .ToDictionary(p=>p.Id,p=>p.Order);
            changes.Add(new(Pos("qty"),SqlWriteValue.From(source.Qty),SqlWriteValue.From(old.Qty)));
            changes.Add(new(new(SqlWriteEntity.Position,cloneId,"extra_exists"),SqlWriteValue.From(true),SqlWriteValue.From(false)));
            changes.Add(new(new(SqlWriteEntity.ActLine,own.Id,"position_id"),SqlWriteValue.From(cloneId),SqlWriteValue.From(positionId)));
            changes.Add(new(new(SqlWriteEntity.ActLine,own.Id,"price"),SqlWriteValue.From(own.Price),SqlWriteValue.From(oldLine.Price)));
            foreach(var p in original.Positions.Where(p=>order.ContainsKey(p.Id)))
                changes.Add(new(new(SqlWriteEntity.Position,p.Id,"order"),SqlWriteValue.From(p.Order),SqlWriteValue.From(order[p.Id])));
        }
        else if(action==Action.Add)
        {
            changes.Add(new(new(SqlWriteEntity.Act,h.ActId,"extra_create"),SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N"))));
            foreach(var (field,value) in new (string,object)[]
                {("extra_name",this.name),("extra_unit",this.unit),("extra_qty",this.qty),("extra_price",this.price)})
                changes.Add(new(new(SqlWriteEntity.Act,h.ActId,field),SqlWriteValue.From(null),SqlWriteValue.From(value)));
        }
        else
        {
            var p=RequirePosition(original,positionId,allowProtectedLinks:action is Action.Delete or Action.Edit or Action.Move or Action.Quantity);
            var line=original.Lines.Single(l=>l.PositionId==positionId);
            shared=p.Shared;
            retainProtected=action==Action.Delete && p.RetainOnDelete;
            clone=action==Action.Edit && shared && (p.Name!=this.name || p.Unit!=this.unit);
            if(action==Action.Edit)
            {
                if(preservePrice)
                {
                    var retained=RetainedEditPrices(p,line);
                    this.price=retained.Price;
                    inverseLinePrice=retained.LinePrice;
                    linePrice=inverseLinePrice??this.price;
                }
                if(inverseLinePrice.HasValue && shared)
                    throw new ArgumentException("Раздельная обратная цена допустима только для собственной доппозиции.");
                if(clone)
                {
                    if(!p.Copyable)
                        throw new SqlWriteDependencyException("Метаданные общей доппозиции превышают допустимый пакет.");
                    // Position formulas are retained metadata on an out-of-KP
                    // row. The act owns its historical qty/price and qty_formula;
                    // legacy copy-on-write copies positions.formulas verbatim,
                    // while splitting native qty and assigning the new price.
                    // Never recalculate either act or rewrite formula text here.
                    // Detaching this line changes the old aggregate, just as a shared deletion does.
                    RequireExactDeletionQuantity(p,line,original.PeerLines,linkedReferencesVerified:true,
                        retainProtectedReferences:p.RetainOnDelete);
                    changes.Add(new(Pos("qty"),SqlWriteValue.From(p.Qty),SqlWriteValue.From(p.RemainingQty)));
                    changes.Add(new(new(SqlWriteEntity.ActLine,line.Id,"extra_clone"),SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N"))));
                    foreach(var (field,value) in new (string,object)[]
                        {("extra_name",this.name),("extra_unit",this.unit),("extra_qty",line.Qty),("extra_price",this.price),
                            ("extra_number","")})
                        changes.Add(new(new(SqlWriteEntity.Act,h.ActId,field),SqlWriteValue.From(null),SqlWriteValue.From(value)));
                    // Only roots share this order. Child orders belong to their parent.
                    order=original.Positions.Where(q=>q.Root && q.Order>p.Order).ToDictionary(q=>q.Id,q=>checked(q.Order+1));
                    if(order.Count>SqlWriteScopeLocks.MaxRequests-64)
                        throw new SqlWriteDependencyException("Состав сдвига порядка превышает допустимый пакет.");
                    foreach(var row in original.Positions.Where(q=>order.ContainsKey(q.Id)))
                        changes.Add(new(new(SqlWriteEntity.Position,row.Id,"order"),SqlWriteValue.From(row.Order),SqlWriteValue.From(order[row.Id])));
                }
                else if(!shared)
                {
                    changes.Add(new(Pos("name"),SqlWriteValue.From(p.Name),SqlWriteValue.From(this.name)));
                    changes.Add(new(Pos("unit"),SqlWriteValue.From(p.Unit),SqlWriteValue.From(this.unit)));
                    changes.Add(new(Pos("price"),SqlWriteValue.From(p.Price),SqlWriteValue.From(this.price)));
                }
                changes.Add(new(new(SqlWriteEntity.ActLine,line.Id,"price"),SqlWriteValue.From(line.Price),SqlWriteValue.From(linePrice)));
            }
            else if(action==Action.Move)
            {
                if(shared) throw new SqlWriteDependencyException("Общую доппозицию нельзя перемещать.");
                var roots=original.Positions.Where(p=>p.Root).OrderBy(p=>p.Order).ThenBy(p=>p.Id).ToArray();
                var inAct=original.Lines.Select(l=>l.PositionId).ToHashSet();
                var rows=roots.Select(p=>new KsExtraOrdering.Row(p.Id,p.Extra,inAct.Contains(p.Id))).ToArray();
                var ids=inverseOrder is null ? KsExtraOrdering.Plan(rows,positionId,direction,anchorId,before) : null;
                if(ids is not null && roots.Select(p=>p.Id).SequenceEqual(ids))
                    throw new ArgumentException("Порядок не изменился.");
                IsMoveInverse=inverseOrder is not null;
                var planned=inverseOrder ?? ids!.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>x.i);
                var rootIds=roots.Select(p=>p.Id).ToHashSet();
                if(planned.Keys.Any(id=>!rootIds.Contains(id)))
                    throw new ArgumentException("Порядок вне исходного раздела.");
                order=roots.Where(p=>planned.TryGetValue(p.Id,out var n) && p.Order!=n)
                    .ToDictionary(p=>p.Id,p=>planned[p.Id]);
                // Legacy order DML updates every affected root, not just the dragged row.
                // A shared root may move indirectly during a private row reorder.
                if(roots.Any(root=>root.Shared && order.ContainsKey(root.Id)))
                    throw new SqlWriteDependencyException("Перемещение изменит порядок доппозиции другого акта.");
                if(order.Count==0 || order.Count>SqlWriteScopeLocks.MaxRequests-64)
                    throw new ArgumentException("Порядок вне допустимого пакета.");
                foreach(var root in roots.Where(p=>order.ContainsKey(p.Id)))
                    changes.Add(new(new(SqlWriteEntity.Position,root.Id,"order"),SqlWriteValue.From(root.Order),SqlWriteValue.From(order[root.Id])));
            }
            else if(action==Action.Quantity)
            {
                // Positive in-place quantities keep both identities and can
                // be undone exactly. Zero uses the existing deletion command.
                if(original.HasLinkedExtras || !original.RemainingFormulaValuesExact ||
                    !ActQuantityInput.MatchesIndependentFormula(line.Formula,line.Qty) ||
                    !ActQuantityInput.MatchesIndependentFormula(quantityFormula,this.qty) ||
                    qty<=0.000001m || qty>NumberText.MaxNumber)
                    throw new SqlWriteDependencyException("Объём доппозиции требует полного графа или точного исходного значения.");
                _=SqlActQuantityCommand.NativeAmount(SqlWriteValue.From(this.qty));
                _=SqlActQuantityCommand.NativeAmount(SqlWriteValue.From(line.Qty));
                // Reuse the complete graph's native aggregate and peer
                // checks; no six-decimal conversion of the actual act line.
                var peers=original.PeerLines.Where(peer=>peer.Line.PositionId==positionId).ToArray();
                RequireExactDeletionQuantity(p,line,peers,linkedReferencesVerified:true,
                    retainProtectedReferences:p.RetainOnDelete);
                var newTotal=RoundNativeTotal(peers.Select(peer=>peer.Line.Qty).Append(this.qty));
                if(newTotal>NumberText.MaxNumber)
                    throw new SqlWriteDependencyException("Общий объём доппозиции превышает предел.");
                expectedPositionQty=(double)newTotal;
                if(nativeInverseAggregate is double native && native!=expectedPositionQty)
                {
                    if(shared || peers.Length!=0 || native!=this.qty)
                        throw new SqlWriteDependencyException("Исходный частный агрегат не подтверждён.");
                    restoredPrivateAggregate=native;
                    expectedPositionQty=native;
                }
                changes.Add(new(Pos("qty"),SqlWriteValue.From(p.Qty),SqlWriteValue.From(expectedPositionQty)));
                changes.Add(new(new(SqlWriteEntity.ActLine,line.Id,"qty"),SqlWriteValue.From(line.Qty),SqlWriteValue.From(this.qty)));
                changes.Add(new(new(SqlWriteEntity.ActLine,line.Id,"qty_formula"),SqlWriteValue.From(line.Formula),SqlWriteValue.From(quantityFormula)));
            }
            else
            {
                emptyDeletion=!recalculateDeletion && SameFloat(line.Qty,0d);
                if(emptyDeletion)
                {
                    // The full manual-money proof already ran the same exact zero and sibling guards.
                    if(PayableAfter is null) RequireExactEmptyPrivateDeletion(original,p,line);
                }
                else RequireExactDeletionQuantity(p,line,original.PeerLines,original.LinkedDeletionTarget==positionId,
                    retainProtectedReferences:retainProtected);
                if(shared || retainProtected) changes.Add(new(Pos("qty"),SqlWriteValue.From(p.Qty),SqlWriteValue.From(p.RemainingQty)));
                else changes.Add(new(Pos("extra_exists"),SqlWriteValue.From(true),SqlWriteValue.From(false)));
                changes.Add(new(new(SqlWriteEntity.ActLine,line.Id,"extra_exists"),SqlWriteValue.From(true),SqlWriteValue.From(false)));
                if(formulaDeletion is not null) changes.AddRange(formulaDeletion.Changes());
            }
        }
        expectedSmr= h.Identity.SmrMode=="pos" && (action is Action.Add or Action.Delete or Action.Quantity)
            ? SqlServerDatabase.CalculateActWork(original.Lines.Where(l=>action!=Action.Delete || l.PositionId!=positionId)
                .Select(l=>formulaDeletion is null?l:formulaDeletion.ExpectedLine(l)).OfType<Line>()
                .Select(l=>(action==Action.Quantity && l.PositionId==positionId ? this.qty : l.Qty,l.WorkPrice))) : original.Smr;
        if(emptyDeletion && !SameFloat(expectedSmr,original.Smr))
            throw new SqlWriteDependencyException("Удаление пустой доппозиции не должно исправлять начисления КС-2.");
        if(h.Identity.SmrMode=="pos" && (action is Action.Add or Action.Delete or Action.Quantity))
            changes.Add(new(new(SqlWriteEntity.Act,h.ActId,"smr_amount"),SqlWriteValue.From(original.Smr),SqlWriteValue.From(expectedSmr)));
        Intent=new(operation,session,FixtureKind,changes,h.Dependencies(bindGrossAdjustment:true)
            .Append(new(new(SqlWriteEntity.Act,h.ActId,"extra_original"),SqlWriteValue.From(
                original.PayableAct is not null ? SqlActSignatureCommand.Digest(new {
                    Digest=original.PayableDigest,original.PayableTag,h.SignatureFinancialSettings!.Value.VatRateBits,
                    h.SignatureFinancialSettings!.Value.RowsExact,h.NativeRequisites,PayableAfter,
                    Legal=original.PayableLegal?.Digest }) :
                original.AllowDeletionFinancialMetadata && h.SignatureFinancialSettings is { } settings
                    ? SqlActSignatureCommand.Digest(new { original.Digest,settings.VatRateBits,settings.RowsExact,h.NativeRequisites })
                    : original.Digest))),
            protocolEpoch:h.Identity.Epoch);
        // The large dependent cascade already owns the same contract-local
        // legal fence as the complete quantity graph. Keep the exact intent
        // and native readback, not thousands of duplicate descendant locks.
        var largeDeletion=formulaDeletion?.Edits.Count>InlineFormulaEvidenceRows;
        scope=new(SqlActChargeCommand.SharedScopeRequests(h)
            .Append(new(new(SqlWriteEntity.Contract,h.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
            .Append(new(new(SqlWriteEntity.Act,h.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
            .Concat(largeDeletion
                ? new[]{SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership}
                    .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,h.Identity.ContractId,role),SqlWriteLockMode.Exclusive))
                : new[]{new SqlWriteScopeRequest(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive)}
                    .Concat(formulaDeletion?.Scopes()??Enumerable.Empty<SqlWriteScopeRequest>()))
            .Concat(original.PayableLegal is null ? [] : new[]{new SqlWriteScopeRequest(
                new(SqlWriteEntity.Agreement,h.Identity.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)})
            .Concat(original.PayableSystems is null && original.AllocationSystems is null ? [] : new[]{SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership}
                .Select(role=>new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,h.Identity.ContractId,role),SqlWriteLockMode.Exclusive)))
            .Concat(Intent.Changes.Where(c=>!largeDeletion || c.Target.Entity is not (SqlWriteEntity.Position or SqlWriteEntity.ActLine))
                .Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
        SqlWriteScopeLocks.RequireDomainBudget(scope);
        SqlWriteTarget Pos(string field)=>new(SqlWriteEntity.Position,positionId,field);
    }

    internal decimal? PreviewMaterials(SqlServerActs.ActInfo act)
    {
        if(act.Signed || act.Id!=original.Header.ActId || act.ContractId!=original.Header.Identity.ContractId ||
            action==Action.Move) return null;
        var desired=Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.ActLine).ToDictionary(c=>c.Target,c=>c.Desired);
        IEnumerable<(double Qty,double Price)> After()
        {
            foreach(var line in original.Lines)
            {
                SqlWriteValue? Field(string key)=>desired.GetValueOrDefault(new(SqlWriteEntity.ActLine,line.Id,key));
                if(Field("extra_exists")?.Value is false || Field("line_exists")?.Value is false) continue;
                yield return (Field("qty")?.Value as double? ?? line.Qty,Field("price")?.Value as double? ?? line.Price);
            }
            if(action==Action.Add) yield return (qty,price);
        }
        return KsQuantityPreview.ReplaceMaterials(act,original.Lines.Select(l=>(l.Qty,l.Price)),After(),true);
    }

    // Display what was prepared, never the temporary nonce or an invented generated ID.
    internal (string Name,string Unit,double Qty,double Price)? CreationDraft
    {
        get
        {
            if(!IsCreation) return null;
            object? Desired(string key)
            {
                var i=SqlWriteReceipt.FindTarget(Intent,new(SqlWriteEntity.Act,original.Header.ActId,key));
                return i<0 ? null : Intent.Changes[i].Desired.Value;
            }
            return Desired("extra_name") is string n && Desired("extra_unit") is string u &&
                Desired("extra_qty") is double q && Desired("extra_price") is double p ? (n,u,q,p) : null;
        }
    }

    internal bool IsCreation => action==Action.Add || clone;
    internal bool IsDeletion => action==Action.Delete;
    internal long? SpecialEmptyDeletionPositionId => IsDeletion && original.Header.NativeRequisites is not null ? positionId : null;
    internal bool RequiresTerminalClone => clone;
    // Reuse the reversible edit's existing terminal dispatch for a selected
    // positive-quantity proof. The postimage must survive journal DML too.
    internal bool RequiresTerminalEditMove => action is Action.Move or Action.UndoClone || action==Action.Edit && !clone ||
        action==Action.Quantity && original.PositiveQuantityTarget.HasValue;
    internal bool IsCloneUndo => action==Action.UndoClone;
    internal bool IsMetadataEdit => action is Action.Edit or Action.Move or Action.UndoClone;
    internal long ReceiptGrossAdjustmentCents => original.Header.Identity.GrossAdjustmentCents;
    internal bool IsStructural => action is Action.Add or Action.Delete or Action.UndoClone || clone;
    internal bool SupportsStructuralHistory => clone || IsCloneUndo;
    internal long SelectionId => action==Action.Delete ? 0 : positionId;

    private static bool ValidQuantity(double value) =>
        double.IsFinite(value) && value>=0d && value<=(double)NumberText.MaxNumber;

    private static bool ExactQuantity(double value) =>
        ValidQuantity(value) && (double)Money.FromDouble(value)==value;

    // Existing linked formulas may retain more than six decimal places in
    // act_lines. The legacy extra aggregate is rounded only after summing
    // the native quantities, not after rounding each line separately.
    private static decimal RoundNativeTotal(IEnumerable<double> quantities) =>
        decimal.Round(quantities.Sum(value=>(decimal)value),6,MidpointRounding.AwayFromZero);

    // Deletion may publish a new position quantity even though every peer
    // act line is left intact. Do not silently use the deletion to repair an
    // inconsistent total or discard an unsupported formula/native quantity.
    internal static void RequireExactDeletionQuantity(Position position,Line own,IReadOnlyList<PeerLine> peerLines,
        bool linkedReferencesVerified=false,bool retainProtectedReferences=false,bool allowSavedZero=false)
    {
        bool ValidOriginal(double value)=>linkedReferencesVerified?ValidQuantity(value):ExactQuantity(value);
        if((position.Unsafe && !(retainProtectedReferences && position.RetainOnDelete)) ||
            position.RetainOnDelete!=retainProtectedReferences || own.PositionId!=position.Id ||
            own.Qty<=0.000001d && !(allowSavedZero && linkedReferencesVerified && SameFloat(own.Qty,0d)) ||
            !ValidOriginal(own.Qty) || !DeletionFormulaAllowed(own,linkedReferencesVerified))
            throw new SqlWriteDependencyException("Исходный объём удаляемой доппозиции не подтверждён.");
        var peers=peerLines.Where(p=>p.Line.PositionId==position.Id).ToArray();
        if(position.Shared!=(peers.Length!=0) ||
            peers.Select(p=>p.ActId).Distinct().Count()!=peers.Length ||
            peers.Any(p=>p.Line.Id==own.Id || !ValidOriginal(p.Line.Qty) ||
                !DeletionFormulaAllowed(p.Line,linkedReferencesVerified)))
            throw new SqlWriteDependencyException("Состав или объём чужих строк доппозиции не подтверждён.");
        var remaining=linkedReferencesVerified
            ? RoundNativeTotal(peers.Select(p=>p.Line.Qty))
            : peers.Sum(p=>Money.FromDouble(p.Line.Qty));
        var before=linkedReferencesVerified
            ? RoundNativeTotal(peers.Select(p=>p.Line.Qty).Append(own.Qty))
            : remaining+Money.FromDouble(own.Qty);
        // AddExtraLine may have written a single native quantity before
        // any aggregate synchronization. For an unshared row that exact
        // physical quantity is also valid evidence, not a rounded repair.
        var totalMatches=SqlWriteValue.From((double)before).Equals(SqlWriteValue.From(position.Qty)) ||
            linkedReferencesVerified && peers.Length==0 &&
            SqlWriteValue.From(own.Qty).Equals(SqlWriteValue.From(position.Qty));
        if(before>NumberText.MaxNumber || !totalMatches ||
            !SqlWriteValue.From((double)remaining).Equals(SqlWriteValue.From(position.RemainingQty)))
            throw new SqlWriteDependencyException("Общий объём доппозиции не равен составу актов.");
    }

    private static bool ValidUnchangedCharge(SqlWriteValue value) =>
        value.MatchesNative(0d) || (value.Value is double amount && amount is >0d and <=(double)NumberText.MaxNumber);

    // SyncActWork only writes positional SMR. PNR, transport and manual SMR
    // stay bit-exact through the displayed, transaction and post-journal checks.
    // A saved manual total has its own native representation. Do not treat
    // inherited discounts, allocated charges, initial balances or a linked
    // group as equivalent to an unchanged explicit amount in kopecks.
    private static bool LegacyManualEmptyOwner(SqlActChargeOriginal.Scope h,bool payable=false) =>
        h is { Signed:false, DocumentKind:"main", BaseContractId:null, SmrMode:"sum",
            GrossAdjustmentCents:0, LinkedInitialNet:null, ExplicitGroup:null, GroupFingerprint:null,
            DiscountOverride:true, ManualTotalCents:>=0 and <=100000000000000 } &&
        (!h.SmrBySystem && h.SectionJson.Length==0 || payable && h.ManualTotalCents>0) &&
        SameFloat(h.Discount,0d) && (h.Form.Length==0 ? h.SpecialForm is null : h.SpecialForm?.Key==h.Form);

    private static bool IsManualEmptyOwner(SqlActChargeOriginal.Scope h,bool payable=false) =>
        LegacyManualEmptyOwner(h,payable) || payable && h is {
            Signed:false,SmrMode:"sum" or "percent" or "systems" or "pos",
            ManualTotalCents:>=-1 and <=100000000000000 } &&
        (h.ManualTotalCents>=0 || h.SmrBySystem || h.SectionJson.Length!=0) &&
        (h.GrossAdjustmentCents==0 || h.SpecialForm is not null) &&
        (h.Form.Length==0 ? h.SpecialForm is null : h.SpecialForm?.Key==h.Form);

    private static bool ReviewedPayableOwner(Original o) => o.PayableLegal is not null ||
        LegacyManualEmptyOwner(o.Header.Identity,true) && o.Header.ExtraFinancialStorageDigest is null;

    internal static bool CanDeleteSpecialEmpty(SqlActChargeOriginal header,bool payable=false) =>
        (header.Identity is { SpecialForm:not null, ManualTotalCents:-1,SmrBySystem:false,SectionJson.Length:0 } ||
            IsManualEmptyOwner(header.Identity,payable) &&
            header.SignatureFinancialSettings is { VatRateBits:not null, RowsExact:not null }) &&
        header.Identity is { Signed:false,
            Discount:>=0d and <=100d, ContractDiscount:>=0d and <=100d } &&
        (header.Identity.GrossAdjustmentCents==0 || payable && header.Identity.SpecialForm is not null) &&
        // Keep the act's saved rate, whether explicit or inherited.
        (payable || header.Identity.DiscountOverride || header.Identity is { Discount:0d, ContractDiscount:0d } ||
            SameFloat(header.Identity.Discount,header.Identity.ContractDiscount)) &&
        header.Field==SqlActChargeField.Pnr && (payable || header.ExtraFinancialStorageDigest is null) &&
        header.NativeRequisites is {Length:3} &&
        ValidUnchangedCharge(header.Value) &&
        header.UnselectedAmounts is [var transport, var smr] && ValidUnchangedCharge(transport) &&
        (header.Identity.SmrMode=="pos" ||
            SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,header.Identity.SmrMode) && ValidUnchangedCharge(smr));

    internal static bool SameSpecialEmptyHeader(SqlActChargeOriginal expected,SqlActChargeOriginal actual,bool payable=false) =>
        CanDeleteSpecialEmpty(expected,payable) && CanDeleteSpecialEmpty(actual,payable) && expected.ActId==actual.ActId &&
        expected.Identity.SameNative(actual.Identity) && expected.Value.Equals(actual.Value) &&
        expected.SignatureFinancialSettings==actual.SignatureFinancialSettings &&
        expected.UnselectedAmounts.SequenceEqual(actual.UnselectedAmounts) &&
        SqlActChargeOriginal.SameRequisites(expected.NativeRequisites!,actual.NativeRequisites);

    internal static bool CanDeleteSavedManualEmpty(Original original,long positionId) =>
        CanDeleteSavedManualPrivate(original,positionId,payable:false);

    private static SqlServerActs.ActInfo? VerifiedPayableAct(Original o)
    {
        if(o.PayableAct is not { Signed:false } act ||
            o.PayableLegal is { } legal && !legal.MatchesBasis(act) ||
            !ReviewedPayableOwner(o) || !IsManualEmptyOwner(o.Header.Identity,true) ||
            o.PayableTag is not {Oversized:false} tag ||
            o.Header.SignatureFinancialSettings is not { VatRateBits:long bits, RowsExact:bool exact } ||
            o.Header.Value.Value is not double pnr) return null;
        var h=o.Header.Identity;
        // The act list looks up even the blank form key. Its absence must
        // be proven under the same native range fence, not guessed from UI.
        if(act.Id!=o.Header.ActId || act.ContractId!=h.ContractId || tag.ContractId!=h.ContractId || tag.Form!=h.Form ||
            (h.SpecialForm is { } form ? tag.Id!=form.Id || tag.Key!=form.Key || tag.Rules!=form.Rules ||
                form.VatRateBits!=bits || form.RowsExact!=exact : tag.Id.HasValue || tag.Key is not null || tag.Rules is not null) ||
            act.Number!=h.ActNumber || act.Date!=h.Date || act.PeriodFrom!=h.From || act.PeriodTo!=h.To ||
            act.SmrBySystem!=h.SmrBySystem || act.SectionAmountsJson!=h.SectionJson ||
            act.ManualTotalCents!=h.ManualTotalCents || act.GrossAdjustmentCents!=h.GrossAdjustmentCents || act.DiscountOverride!=h.DiscountOverride ||
            act.DiscountPercent!=SavedDiscount(h.Discount) || act.RowsExact!=exact || act.Lines!=o.Lines.Count ||
            act.RoundRows!=KsFinancialPolicy.HasRule(tag.Rules,"round_rows") ||
            act.VatOnTop!=(h.Form=="dns" || KsFinancialPolicy.HasRule(tag.Rules,"vat_top")) ||
            act.VatRate!=Money.FromDouble(BitConverter.Int64BitsToDouble(bits)) || act.VatRate is <0m or >100m ||
            act.Smr!=Money.FromDouble(o.Smr) || act.Transport!=Money.FromDouble(o.Transport) || act.Pnr!=Money.FromDouble(pnr))
            return null;
        if(h.SmrMode=="pos" && (!SameFloat(o.Smr,SqlServerDatabase.CalculateActWork(o.Lines
                .Select(l=>(l.Qty,l.WorkPrice)))) || o.Lines.Any(l=>!ValidNativePrice(l.WorkPrice)))) return null;
        if((h.SmrBySystem || h.SectionJson.Length!=0) &&
            (KsFinancialPolicy.NativeDecimal(o.Smr)!=act.Smr || KsFinancialPolicy.NativeDecimal(o.Transport)!=act.Transport) ||
            !ExactPayableAllocation(h,o.AllocationSystems,act.Smr,act.Transport) ||
            !AgreeOnAutomaticShares(o.Lines,o.AllocationOwners,o.AllocationSystems,act,null,h.SmrMode=="pos")) return null;
        var before=PayableAmounts(act,act.Materials);
        return before.Gross==act.Total && before.Vat==act.Vat && before.Ks3Net==act.Ks3Net ? act : null;
    }

    private static KsFinancialPolicy.Amounts PayableAmounts(SqlServerActs.ActInfo act,decimal material) =>
        KsFinancialPolicy.Calculate(material,act.Smr,act.Transport,act.Pnr,act.VatRate,act.VatOnTop,
            act.GrossAdjustmentCents,act.DiscountPercent,act.ManualTotalCents);

    private static decimal SavedDiscount(double value) => decimal.Parse(value.ToString("R",System.Globalization.CultureInfo.InvariantCulture),
        System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture);

    internal static bool IsExactZeroMaterialValue(double qty,double price) =>
        SameFloat(qty,0d) || ValidQuantity(qty) && qty>0.000001d && SameFloat(price,0d);

    private static bool IsPositiveNativeMaterialValue(double qty,double price) =>
        ValidQuantity(qty) && qty>0.000001d && ValidNativePrice(price) && price>0d;

    // A positive native line can have zero rounded materials. The complete
    // native aggregate must still match the displayed sum before deletion.
    internal static bool IsLastPrivateMaterialValue(double qty,double price,decimal materials) =>
        IsExactZeroMaterialValue(qty,price) ? materials==0m :
            materials>=0m && IsPositiveNativeMaterialValue(qty,price);

    // Both callers calculate the complete old/new native aggregate through
    // KsQuantityPreview. A positive term may round away; its removal cannot
    // increase materials. Native zero remains a separate exact-value case.
    private static bool MatchesRemovalDelta(Line own,SqlServerActs.ActInfo act,decimal after) =>
        (act.Lines!=1 || after==0m) &&
        (IsExactZeroMaterialValue(own.Qty,own.Price) ? after==act.Materials :
            IsPositiveNativeMaterialValue(own.Qty,own.Price) && after<=act.Materials);

    internal static KsFinancialPolicy.Amounts? PrivatePayableAfter(Original o,long id)
    {
        if(VerifiedPayableAct(o) is not { } act || !CanDeleteSavedManualPrivate(o,id,payable:true) ||
            KsQuantityPreview.ReplaceMaterials(act,o.Lines.Select(l=>(l.Qty,l.Price)),
                o.Lines.Where(l=>l.PositionId!=id).Select(l=>(l.Qty,l.Price)),true) is not decimal next ||
            !MatchesRemovalDelta(o.Lines.Single(l=>l.PositionId==id),act,next) ||
            !AgreeOnAutomaticShares(o.Lines,o.AllocationOwners,o.AllocationSystems,act,id,o.Header.Identity.SmrMode=="pos")) return null;
        var after=PayableAmounts(act,next);
        // Legacy quantity removal never changes the saved manual gross. VAT
        // and KS-3 net are recalculated by the normal act financial policy.
        return (act.ManualTotalCents<0 || after.Gross==act.Total) &&
            (o.PayableLegal is null || o.PayableLegal.CanProject(act,id,after)) ? after : null;
    }

    // Every native parent must precede its child. Strict (order,id) avoids
    // accepting a cycle or rebasing a damaged tree into a new valid order.
    internal static bool NativeParentBeforeChild(long parentId,int parentOrder,long childId,int childOrder) =>
        parentId>0 && childId>0 && parentId!=childId &&
        (parentOrder<childOrder || parentOrder==childOrder && parentId<childId);

    private static bool ValidOrderedParents(IEnumerable<(long Id,long Parent)> rows,
        IReadOnlySet<long> selected,IReadOnlySet<long>? expected=null)
    {
        var ids=new HashSet<long>();
        foreach(var row in rows)
            if(ids.Count==MaxOriginalRows || row.Id<=0 || row.Parent!=0 && !ids.Contains(row.Parent) ||
                !ids.Add(row.Id)) return false;
        return ids.Count>0 && selected.IsSubsetOf(ids) && (expected is null || expected.SetEquals(ids));
    }

    internal static bool ValidPayableHierarchy(IReadOnlyList<(long Id,string Name,long Parent)> hierarchy,
        IReadOnlySet<long> expected,IReadOnlySet<long> selected) =>
        hierarchy.Count>=2 && hierarchy.Any(row=>row.Parent!=0) && selected.Count>0 &&
        ValidOrderedParents(hierarchy.Select(row=>(row.Id,row.Parent)),selected,expected);

    // Every selected, dependent and full-act deletion uses the same native
    // tree. Use raw section IDs, parent NULL/zero and native ranks; never
    // infer a parent from names or a guessed display label. Multiple
    // well-ordered roots and arbitrary valid depth remain.
    internal readonly record struct DeletionSection(long Id,long? Parent,int? Order);
    private const string DeletionHierarchyQuery="""
        SELECT TOP(@maxOriginalRowsPlusOne) id,parent_id,[order] FROM dbo.systems
        WHERE contract_id=@cid ORDER BY [order],id;
        """;

    internal static string NativeDeletionHierarchyEvidence(IReadOnlyList<DeletionSection> rows,IReadOnlySet<long> selected)
    {
        if (rows.Count is <1 or >MaxOriginalRows ||
            !ValidOrderedParents(rows.Select(row=>(row.Id,row.Parent??0L)),selected))
            throw new SqlWriteDependencyException("Нарушена вложенность разделов КС-2.");
        return SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(rows.Count);
            DeletionSection? previous=null;
            foreach(var row in rows)
            {
                if(row.Order is not int order || previous is { } p &&
                    !NativeParentBeforeChild(p.Id,p.Order!.Value,row.Id,order))
                    throw new SqlWriteDependencyException("Нарушен исходный порядок разделов КС-2.");
                writer.Write(row.Id);
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(row.Parent));
                writer.Write(order);
                previous=row;
            }
        });
    }

    private static string ReadNativeDeletionHierarchy(DbDataReader reader,IReadOnlySet<long> selected,CancellationToken token,HashSet<long>? capture=null,List<DeletionSection>? sectionRows=null)
    {
        if(!reader.NextResult()) throw new SqlWriteDependencyException("Нет состава разделов удаления КС-2.");
        var rows=new List<DeletionSection>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(rows.Count==MaxOriginalRows) throw new SqlWriteDependencyException("Состав разделов КС-2 вне проверенного пакета.");
            rows.Add(new(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(1)?null:SqlInteger.ReadInt64(reader,1),
                reader.IsDBNull(2)?null:SqlInteger.ReadInt32(reader,2)));
        }
        var digest=NativeDeletionHierarchyEvidence(rows,selected);
        capture?.UnionWith(rows.Select(s=>s.Id));
        sectionRows?.AddRange(rows);
        return digest;
    }

    // Explicit deletion does not run the formula editor. A stored literal
    // expression is harmless (on the selected line or any survivor) only when
    // the old editor's parser proves its exact native quantity. All references,
    // stale values and malformed maps fail.
    internal static bool IsUnchangedIndependentPayableFormula(string? formula,double quantity) =>
        ActQuantityInput.MatchesIndependentFormula(formula,quantity) &&
        (formula=="" || quantity!=0d || SameFloat(quantity,0d));

    internal sealed class PayableFormulaProof
    {
        private readonly IReadOnlyList<Line> verified;
        private PayableFormulaProof(IReadOnlyList<Line> lines) => verified=lines;
        internal bool Covers(IReadOnlyList<Line> lines)=>ReferenceEquals(verified,lines);

        // 'calculated' is the existing whole-act result of Calculate with ALL
        // rows submitted as edits and only native ordinary roots as sources.
        // Explicit deletion never recalculates a stale line, even by one ULP.
        internal static PayableFormulaProof? FromCalculated(IReadOnlyList<Line> lines,
            IReadOnlyDictionary<long,decimal> calculated) =>
            calculated.Count>0 && lines.All(l=>l.Formula.Contains('@') ?
                calculated.TryGetValue(l.PositionId,out var value) && SameFloat(l.Qty,(double)value) :
                IsUnchangedIndependentPayableFormula(l.Formula,l.Qty)) ? new(lines) : null;
    }

    private static bool HasUnprovedPayableFormula(Original original) =>
        original.PayableFormulas?.Covers(original.Lines)!=true &&
            (original.HasLinkedExtras || original.Lines.Any(l=>!IsUnchangedIndependentPayableFormula(l.Formula,l.Qty)));

    private sealed class PayableIndex
    {
        internal readonly Dictionary<long,Position> Positions;
        internal readonly Dictionary<long,Line> Lines;
        internal readonly bool HasUnprovedFormula,CompletePrivateGroup;
        internal readonly ILookup<long,PeerLine> Peers;
        internal readonly HashSet<long> PaidOrdinarySystems;

        internal PayableIndex(Original o)
        {
            Positions=o.Positions.ToDictionary(p=>p.Id);
            Lines=o.Lines.ToDictionary(l=>l.PositionId);
            HasUnprovedFormula=HasUnprovedPayableFormula(o);
            Peers=o.PeerLines.ToLookup(p=>p.Line.PositionId);
            PaidOrdinarySystems=o.Positions.Where(p=>p.Root && !p.Extra &&
                Lines.TryGetValue(p.Id,out var own) && own.Qty>0d && own.Price>0d).Select(p=>p.SystemId).ToHashSet();
            // One bounded group covers all selected native extra owners,
            // including shared/retained roots when the same legal financial
            // witness proves their unchanged peers and all protected links.
            if(o.PrivatePayableOwners is not {Count:>1} owners || o.ProtectedDeletion is null || HasUnprovedFormula) return;
            if(o.PayableHierarchy is { } tree && (o.PayableSystems is null || o.PayablePositionSystems is not { } scopedSystems ||
                !scopedSystems.Contains(o.SystemId) || !scopedSystems.SetEquals(owners.Values) ||
                !ValidPayableHierarchy(tree,o.PayableSystems,scopedSystems))) return;
            foreach(var (id,system) in owners)
            {
                if(!Positions.TryGetValue(id,out var p) || !Lines.TryGetValue(id,out var l) || p.SystemId!=system ||
                    !ExactPayableTarget(o,p,l,Peers[id].ToArray())) return;
            }
            CompletePrivateGroup=true;
        }
    }

    private static bool ExactPayableTarget(Original original,Position position,Line own,IReadOnlyList<PeerLine> peers)
    {
        var retained=position.Shared || position.RetainOnDelete;
        if(original.ProtectedDeletion is not { } links ||
            !retained && !position.CanonicalNew || retained && original.PayableLegal is null ||
            links.Count!=0 && original.PayableLegal is null || position.RetainOnDelete && links.Count<=0 ||
            !position.Extra || !position.Root || position.Unsafe && !position.RetainOnDelete ||
            own.Id<=0 || !SameFloat(own.WorkPrice,0d) || !IsPrivateRemovalPrice(own.Price) || !ValidNativePrice(position.Price) ||
            peers.Any(p=>p.ContractId!=original.Header.Identity.ContractId || !ValidNativePrice(p.Line.Price) || !ValidNativePrice(p.Line.WorkPrice))) return false;
        try
        {
            RequireExactDeletionQuantity(position,own,peers,linkedReferencesVerified:true,
                retainProtectedReferences:position.RetainOnDelete,allowSavedZero:true);
            return true;
        }
        catch(SqlWriteDependencyException) { return false; }
    }

    internal static Dictionary<long,Original> AdmitPrivatePayables(Original native,IEnumerable<long> ids,CancellationToken token)
    {
        var admitted=new Dictionary<long,Original>();
        if(VerifiedPayableAct(native) is not { } act ||
            KsQuantityPreview.PrivateRemovalMaterials(act,native.Lines,token) is not { } totals) return admitted;
        var index=new PayableIndex(native);
        foreach(var id in ids)
        {
            token.ThrowIfCancellationRequested();
            if(totals.TryGetValue(id,out var next) && MatchesRemovalDelta(index.Lines[id],act,next) &&
                native.ForPrivatePayable(id) is { } own && CanDeleteSavedManualPrivate(own,id,true,index) &&
                (native.PayableLegal is null || native.PayableLegal.CanProject(act,id,PayableAmounts(act,next))))
                admitted.Add(id,own);
        }
        return admitted;
    }

    // Only the whole native act, not an empty visible filter, can stand in for
    // the absent sibling. Both the exact native material preimage and empty
    // postimage are subsequently checked against the unchanged manual gross.
    private static bool LeavesProvedEmptyAct(Original o,Line own) =>
        o.PrivatePayableOwners is null &&
        (o.FlatPayableSystem && o.PayableHierarchy is null && o.PayableSystems is null && o.PayablePositionSystems is null ||
         o.PayableHierarchy is { } tree && o.PayableSystems is { } systems && o.PayablePositionSystems is {Count:1} section &&
            section.Contains(o.SystemId) && ValidPayableHierarchy(tree,systems,section)) &&
        o.PayableAct is {Signed:false,Lines:1} act &&
        o.Lines is [var only] && SameNative(only,own) && o.LinkedDeletionTarget==own.PositionId &&
        IsLastPrivateMaterialValue(own.Qty,own.Price,act.Materials);

    private static bool CanDeleteSavedManualPrivate(Original original,long positionId,bool payable,PayableIndex? index=null)
    {
        if(!original.AllowDeletionFinancialMetadata || !IsManualEmptyOwner(original.Header.Identity,payable) ||
            payable && !ReviewedPayableOwner(original) ||
            (payable ? index?.HasUnprovedFormula ?? HasUnprovedPayableFormula(original) :
                original.Lines.Any(line=>line.Formula.Length!=0)) ||
            original.PayableHierarchy is not null && original.PrivatePayableOwners is not {Count:>1} &&
                !(original.Lines is [var only] && LeavesProvedEmptyAct(original,only)) ||
            original.Header.NativeRequisites is not {Length:3} ds || ds.Any(v=>v?.Length>SqlWriteBinaryCodec.MaxTextLength*sizeof(char)) ||
            !CanDeleteSpecialEmpty(original.Header,payable) || original.LinkedDeletionTarget!=positionId ||
            original.DeletionInputFormula.Length!=0 || original.ProtectedEditTarget.HasValue || original.PositiveQuantityTarget.HasValue)
            return false;
        try
        {
            if(payable && original.PrivatePayableOwners is not null)
            {
                index??=new PayableIndex(original);
                if(!index.CompletePrivateGroup || !original.PrivatePayableOwners.ContainsKey(positionId)) return false;
            }
            var position=RequirePosition(original,positionId,allowProtectedLinks:payable && original.PayableLegal is not null,index:index);
            var own=index?.Lines[positionId] ?? original.Lines.Single(l=>l.PositionId==positionId);
            if(payable)
            {
                if(position.SystemId!=original.SystemId) return false;
                if(index?.CompletePrivateGroup!=true && !ExactPayableTarget(original,position,own,
                    original.PeerLines.Where(p=>p.Line.PositionId==positionId).ToArray())) return false;
            }
            else if(!SameFloat(own.Qty,0d)) return false;
            RequireExactEmptyPrivateDeletion(original,position,own,payable,index);
            return true;
        }
        catch(SqlWriteDependencyException) { return false; }
    }

    // Explicit deletion of an already saved empty row, not a zero quantity
    // edit or a relaxation of the shared/cascade aggregate check.
    private static void RequireExactEmptyPrivateDeletion(Original original,Position position,Line own,bool payable=false,PayableIndex? index=null)
    {
        var manual=original.AllowDeletionFinancialMetadata && IsManualEmptyOwner(original.Header.Identity,payable);
        if(original.LinkedDeletionTarget!=position.Id || original.ProtectedDeletion is null ||
            original.AllowDeletionChildStage || original.AllowDeletionFinancialMetadata && !manual ||
            original.Header.ExtraFinancialStorageDigest is not null && !(payable && original.PayableLegal is not null) ||
            original.Header.Identity.Signed || original.Header.Identity.GrossAdjustmentCents!=0 &&
                !(payable && original.PayableLegal is not null && original.Header.Identity.SpecialForm is not null) ||
            !manual && (original.Header.Identity.SmrBySystem || original.Header.Identity.SectionJson.Length!=0) || !manual && original.Header.Identity.ManualTotalCents!=-1 ||
            !payable && (original.ProtectedDeletion.Count!=0 || !position.CanonicalNew || position.Unsafe || position.Shared || position.RetainOnDelete ||
                own.Id<=0 || own.Formula.Length!=0 || !SameFloat(own.WorkPrice,0d) || !SameFloat(position.Qty,0d) || !SameFloat(position.RemainingQty,0d) ||
                !ValidNativePrice(position.Price) || !ValidNativePrice(own.Price) || original.PeerLines.Any(p=>p.Line.PositionId==position.Id)) ||
            !original.RemainingFormulaValuesExact || original.FormulaDeletion is not null ||
            (payable ? index?.HasUnprovedFormula ?? HasUnprovedPayableFormula(original) :
                original.Lines.Any(line=>line.Formula.Contains('@'))))
            throw new SqlWriteDependencyException("Нулевая доппозиция не подтверждена как своя строка без зависимостей.");
        bool ProvesRemainingAct()
        {
            if(payable && LeavesProvedEmptyAct(original,own)) return true;
            if(payable && original.PayableLegal is not null && original.Lines.Count>1) return true;
            if(payable && original.PrivatePayableOwners?.ContainsKey(position.Id)==true &&
                (index ?? new PayableIndex(original)).CompletePrivateGroup) return true;
            return index?.PaidOrdinarySystems.Contains(position.SystemId) ?? original.Positions.Any(p=>p.Root && !p.Extra &&
                p.SystemId==position.SystemId && original.Lines.Any(line=>line.PositionId==p.Id && line.Qty>0d && line.Price>0d));
        }
        if((original.Header.Identity.Form.Length!=0 || manual) &&
            (!CanDeleteSpecialEmpty(original.Header,payable) || !original.Header.UnselectedAmounts[0].MatchesNative(original.Transport) ||
                !original.Header.UnselectedAmounts[1].MatchesNative(original.Smr) ||
                original.Header.Identity.Form.Length!=0 && original.SpecialRequisites is null || !ProvesRemainingAct()))
            throw new SqlWriteDependencyException("Не подтверждены реквизиты или неизменная оплачиваемая часть особой формы.");
    }

    private static bool DeletionFormulaAllowed(Line line,bool linkedReferencesVerified) =>
        ActQuantityInput.MatchesIndependentFormula(line.Formula,line.Qty) ||
        linkedReferencesVerified && line.Formula.Length<=1024 && line.Formula.Contains('@');

    private static Position RequirePosition(Original original,long positionId,bool allowProtectedLinks=false,PayableIndex? index=null)
    {
        var p=index is null ? original.Positions.SingleOrDefault(p=>p.Id==positionId) : index.Positions.GetValueOrDefault(positionId);
        var retained=allowProtectedLinks && (original.LinkedDeletionTarget??original.ProtectedEditTarget??original.PositiveQuantityTarget)==positionId &&
            p?.RetainOnDelete==true && original.ProtectedDeletion is {Count:>0};
        if(p is null || !p.Extra || !p.Root || p.Unsafe && !retained ||
            !(index?.Lines.ContainsKey(positionId) ?? (original.Lines.Count(l=>l.PositionId==positionId)==1)))
            throw new SqlWriteDependencyException("Доппозиция имеет общие или защищённые зависимости.");
        return p;
    }

    private const string UnknownLinksSql="""
            DECLARE @unknownLinks bit=CASE WHEN EXISTS(
                SELECT 1 FROM sys.foreign_key_columns fk
                JOIN sys.foreign_keys f ON f.object_id=fk.constraint_object_id
                JOIN sys.columns col ON col.object_id=fk.parent_object_id AND col.column_id=fk.parent_column_id
                WHERE fk.referenced_object_id=OBJECT_ID(N'dbo.act_lines')
                    OR fk.referenced_object_id=OBJECT_ID(N'dbo.positions') AND (
                        f.delete_referential_action<>0 OR NOT (
                        (fk.parent_object_id=OBJECT_ID(N'dbo.positions') AND col.name IN(N'parent_id',N'stage_src'))
                        OR (fk.parent_object_id IN(OBJECT_ID(N'dbo.act_lines'),OBJECT_ID(N'dbo.procurement'),
                            OBJECT_ID(N'dbo.movements'),OBJECT_ID(N'dbo.shipment_lines')) AND col.name=N'position_id'))))
                THEN 1 ELSE 0 END;
            """;
    // Read one overflow row so the existing 10000-row guard rejects, rather
    // than accepting a truncated original or draining an unbounded result.
    internal const int MaxOriginalRows=10000;
    private const string PositionProjection="""
            SELECT TOP(@maxOriginalRowsPlusOne) p.*,
                CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement l WHERE l.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.movements l WHERE l.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.shipment_lines l WHERE l.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=p.id)
                    THEN 1 ELSE 0 END AS retained_extra,
                CASE WHEN EXISTS(SELECT 1 FROM dbo.positions q WHERE q.stage_src=p.id)
                    OR p.stage_src IS NOT NULL OR @unknownLinks=1 THEN 1 ELSE 0 END AS unsafe_extra,
                CASE WHEN p.parent_id IS NULL AND p.catalog_item_id IS NULL AND p.source_row IS NULL
                    AND p.stage_src IS NULL AND p.purchase_price IS NULL AND p.area_manual IS NULL
                    AND p.work_price IS NULL AND p.work_sell IS NULL AND p.work_cost IS NULL
                    AND DATALENGTH(p.basis)=0 AND DATALENGTH(p.note)=0
                    AND DATALENGTH(p.extra_json)=0 AND DATALENGTH(p.formulas)=0
                    AND DATALENGTH(p.cost_note)=0 AND DATALENGTH(p.cost_color)=0
                    THEN 1 ELSE 0 END AS canonical_extra,
                CASE WHEN DATALENGTH(p.extra_json)=0 AND DATALENGTH(p.formulas)=0
                    THEN 1 ELSE 0 END AS copyable_extra,
                CASE WHEN peers.count IS NULL THEN 0 ELSE 1 END AS shared_extra,
                ISNULL(peers.qty,CONVERT(float,0)) AS remaining_qty
            """;

    private static string DigestFields(DbDataReader r,IReadOnlyList<int> ordinals)
    {
        var fields=new List<object?>(ordinals.Count);
        foreach(var i in ordinals) fields.Add(r.IsDBNull(i)?null:r.GetValue(i));
        return SqlActSignatureCommand.Digest(fields);
    }

    // The existing shared clone INSERT...SELECT copies these columns as
    // raw data, including historical import/area metadata and position
    // formulas. S-01 must not introduce a second metadata/formula policy.
    // Position.Other includes the exact native fields in the before/after
    // digest; line formulas, aggregate, physical links and peers retain
    // their existing independent validation. Only keep the protocol budget.
    internal static bool CopyableMetadata(string? extraJson,string? formulas) =>
        (extraJson?.Length??0)<=SqlWriteBinaryCodec.MaxTextLength &&
        (formulas?.Length??0)<=SqlWriteBinaryCodec.MaxTextLength;

    private static IReadOnlyList<Position> ReadPositions(DbDataReader r,CancellationToken token)
    {
        var positions=new List<Position>();
        // Resolve native column ordinals and digest membership once per result,
        // keeping the exact field order used by the original evidence.
        var id=r.GetOrdinal("id"); var order=r.GetOrdinal("order"); var systemId=r.GetOrdinal("system_id");
        var name=r.GetOrdinal("name"); var unit=r.GetOrdinal("unit");
        var qty=r.GetOrdinal("qty"); var price=r.GetOrdinal("price");
        var extra=r.GetOrdinal("out_of_kp"); var parent=r.GetOrdinal("parent_id");
        var unsafeExtra=r.GetOrdinal("unsafe_extra"); var retainedExtra=r.GetOrdinal("retained_extra");
        var canonical=r.GetOrdinal("canonical_extra");
        var number=r.GetOrdinal("num"); var copyable=r.GetOrdinal("copyable_extra");
        var shared=r.GetOrdinal("shared_extra"); var remaining=r.GetOrdinal("remaining_qty");
        var metadata=r.GetOrdinal("extra_json"); var formulas=r.GetOrdinal("formulas");
        var digestOrdinals=Enumerable.Range(0,r.FieldCount).Where(i=>r.GetName(i) is not
            ("id" or "order" or "name" or "unit" or "qty" or "price" or "num" or "unsafe_extra" or "retained_extra" or
             "canonical_extra" or "copyable_extra" or "shared_extra" or "remaining_qty")).ToArray();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            if(positions.Count>=MaxOriginalRows) throw new SqlWriteDependencyException("Состав раздела превышает проверенный пакет.");
            var isExtra=SqlFlag.Read(r,extra);
            var nativeQty=r.GetDouble(qty); var nativePrice=r.GetDouble(price);
            var canCopy=r.GetInt32(copyable)==1;
            if(!canCopy && isExtra && CopyableMetadata(
                r.IsDBNull(metadata)?null:r.GetString(metadata),r.IsDBNull(formulas)?null:r.GetString(formulas)))
                canCopy=true;
            var positionId=SqlInteger.ReadInt64(r,id);
            positions.Add(new(positionId,SqlInteger.ReadInt32(r,order),
                r.GetString(name),r.GetString(unit),nativeQty,nativePrice,
                isExtra,r.IsDBNull(parent),r.GetInt32(unsafeExtra)!=0 || r.GetInt32(retainedExtra)!=0,
                r.GetInt32(canonical)==1 && !r.IsDBNull(number) && r.GetString(number).Length==0,
                canCopy,
                DigestFields(r,digestOrdinals),
                r.GetInt32(shared)==1,r.GetDouble(remaining),
                r.IsDBNull(number)?null:r.GetString(number),
                r.GetInt32(canonical)==1,r.GetInt32(retainedExtra)==1 && r.GetInt32(unsafeExtra)==0,
                SqlInteger.ReadInt64(r,systemId)));
        }
        return positions.AsReadOnly();
    }

    private static IReadOnlyList<PeerLine> ReadPeers(DbDataReader r,long contractId,CancellationToken token,
        bool allowLinkedFormulas=false)
    {
        var peerLines=new List<PeerLine>();
        var peerMembership=new HashSet<(long Act,long Position)>();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            if(peerLines.Count>=MaxOriginalRows || r.IsDBNull(0) || r.IsDBNull(1) ||
                SqlInteger.ReadInt64(r,1)!=contractId ||
                !peerMembership.Add((SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,4))) ||
                r.IsDBNull(5) || r.IsDBNull(6) ||
                (!ActQuantityInput.MatchesIndependentFormula(r.GetString(6),r.GetDouble(5)) &&
                    !(allowLinkedFormulas && r.GetString(6).Length<=1024 && r.GetString(6).Contains('@'))))
                throw new SqlWriteDependencyException("Общая доппозиция имеет неподтверждённые ссылки или формулы.");
            peerLines.Add(new(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),SqlFlag.Read(r,2),
                new(SqlInteger.ReadInt64(r,3),SqlInteger.ReadInt64(r,4),r.GetDouble(5),r.GetString(6),r.GetDouble(7),r.GetDouble(8))));
        }
        return peerLines.AsReadOnly();
    }

    // The full-act deletion reads only affected extras, not every section
    // or an additional copy of the complete act sheet. The same native
    // position/peer projections and reference guards are used as single-row deletion.
    internal sealed record DeletionCascade(IReadOnlyList<long> Ids,IReadOnlyList<Position> Positions,
        IReadOnlyList<PeerLine> PeerLines,IReadOnlyList<Line>? OwnDeletedLines=null,
        ProtectedDeletionEvidence? ProtectedLinks=null)
    {
        internal string Digest=>SqlActSignatureCommand.Digest(new {Ids,Positions,PeerLines,OwnDeletedLines,ProtectedLinks});
        internal void VerifyAfter(DeletionCascade after)
        {
            if(!after.Ids.SequenceEqual(Ids) ||
                !SameNativeSequence(after.Positions,Positions.Where(p=>p.Shared || p.RetainOnDelete)
                    .Select(p=>p with {Qty=p.RemainingQty}),SameNative) ||
                !SameNativeSequence(after.PeerLines,PeerLines,SameNative) || after.ProtectedLinks!=ProtectedLinks)
                throw new InvalidDataException("Удаление КС изменило связанные доппозиции или чужие строки.");
        }
    }

    private const int MaxDeletionExtras=256;
    internal static DeletionCascade ReadDeletionCascade(SqlConnection conn,SqlTransaction tx,long contractId,long actId,
        IReadOnlyList<long>? confirmedIds=null,CancellationToken token=default)
    {
        var before=confirmedIds is null;
        var ids=confirmedIds?.ToList()??new List<long>();
        var own=new List<Line>();
        if(before)
        {
            using var idCommand=new SqlCommand("""
                SELECT TOP(257) p.id,al.id,al.qty,al.qty_formula,al.price,al.work_price
                FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id
                WHERE al.act_id=@act AND p.out_of_kp=1 ORDER BY p.id
                """,conn,tx);
            idCommand.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
            using var cancel=SqlReadCancellation.Register(idCommand,token);
            using var reader=SqlReadCancellation.ExecuteReader(idCommand,token);
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if(Enumerable.Range(1,5).Any(reader.IsDBNull))
                    throw new SqlWriteDependencyException("Нет полного исходного объёма удаляемой доппозиции.");
                var id=SqlInteger.ReadInt64(reader,0);
                ids.Add(id);
                own.Add(new(SqlInteger.ReadInt64(reader,1),id,reader.GetDouble(2),reader.GetString(3),
                    reader.GetDouble(4),reader.GetDouble(5)));
            }
        }
        if(ids.Count is <1 or >MaxDeletionExtras || ids.Distinct().Count()!=ids.Count)
            throw new SqlWriteDependencyException("Состав доппозиций удаляемой КС вне допустимого пакета.");
        var keys=string.Join(",",ids.Select((_,i)=>"@p"+i));
        using var cmd=new SqlCommand($$"""
            {{UnknownLinksSql}}
            WITH peerAmounts AS (
                SELECT l.position_id,ROUND(SUM(l.qty),6) AS qty,COUNT_BIG(*) AS count
                FROM dbo.act_lines l WHERE l.position_id IN ({{keys}}) AND l.act_id<>@act GROUP BY l.position_id
            )
            {{PositionProjection}}
            FROM dbo.positions p LEFT JOIN peerAmounts peers ON peers.position_id=p.id
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@cid
            WHERE p.id IN ({{keys}}) ORDER BY p.id;
            SELECT TOP(@maxOriginalRowsPlusOne) a.id,a.contract_id,a.signed,l.id,l.position_id,l.qty,l.qty_formula,l.price,l.work_price
            FROM dbo.act_lines l LEFT JOIN dbo.acts a ON a.id=l.act_id
            WHERE l.position_id IN ({{keys}}) AND l.act_id<>@act ORDER BY l.id;
            SELECT COUNT_BIG(*) FROM dbo.positions p WHERE p.id IN ({{keys}});
            SELECT object_id FROM dbo.contracts WHERE id=@cid;
            IF EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id IN ({{keys}}) AND CHARINDEX(N'@',qty_formula)>0)
                SELECT TOP(@maxOriginalRowsPlusOne) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0 ORDER BY p.id;
            ELSE SELECT CONVERT(bigint,NULL) AS id WHERE 1=0;
            {{ProtectedDeletionQueries(keys)}}
            """,conn,tx);
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        cmd.Parameters.Add("@maxOriginalRowsPlusOne",SqlDbType.Int).Value=MaxOriginalRows+1;
        for(var i=0;i<ids.Count;i++) cmd.Parameters.Add("@p"+i,SqlDbType.BigInt).Value=ids[i];
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        var positions=ReadPositions(r,token);
        if(!r.NextResult()) throw new InvalidDataException("Нет состава общих доппозиций.");
        var peers=ReadPeers(r,contractId,token,allowLinkedFormulas:true);
        if(!r.NextResult() || !r.Read() || SqlInteger.ReadInt64(r,0)!=positions.Count || r.Read())
            throw new SqlWriteDependencyException("Доппозиция находится за пределами проверенного договора.");
        if(!r.NextResult() || !r.Read())
            throw new SqlWriteDependencyException("Нет проверенного объекта удаляемой КС-2.");
        var objectId=SqlInteger.ReadInt64(r,0);
        if(objectId<=0 || r.Read())
            throw new SqlWriteDependencyException("Неоднозначный объект удаляемой КС-2.");
        if(!r.NextResult()) throw new SqlWriteDependencyException("Нет исходных позиций формул удаляемой КС-2.");
        var sources=new HashSet<long>();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            if(sources.Count==MaxOriginalRows || !sources.Add(SqlInteger.ReadInt64(r,0)))
                throw new SqlWriteDependencyException("Исходный состав формул КС вне допустимого пакета.");
        }
        // All own lines are removed, not recalculated. Surviving peers must
        // reference ordinary retained positions only; no extra is a source.
        foreach(var line in own.Concat(peers.Select(p=>p.Line)).Where(l=>l.Formula.Contains('@')))
            ActQuantityFormulas.RequireAllowedStoredReferences(line.Formula,sources);
        var protectedLinks=ReadProtectedDeletion(r,positions.ToDictionary(p=>p.Id,p=>p.SystemId),objectId,token,positions,deletionIds:ids.ToHashSet());
        if(r.NextResult() || (protectedLinks.Count>0)!=positions.Any(p=>p.RetainOnDelete))
            throw new SqlWriteDependencyException("Состав защищённых ссылок удаляемой КС-2 не подтверждён.");
        if(before && (!positions.Select(p=>p.Id).SequenceEqual(ids) ||
            positions.Any(p=>!p.Extra || !p.Root || p.Unsafe && !p.RetainOnDelete)))
            throw new SqlWriteDependencyException("Удаление КС имеет неподтверждённые ссылки доппозиций.");
        if(before) RequireExactDeletionCascade(positions,own,peers,protectedLinks.Count>0,nativeLinesVerified:true);
        return new(ids.AsReadOnly(),positions,peers,before?own.AsReadOnly():null,protectedLinks);
    }

    internal static void RequireExactDeletionCascade(IReadOnlyList<Position> positions,
        IReadOnlyList<Line> own,IReadOnlyList<PeerLine> peers,bool protectedLinksVerified=false,bool nativeLinesVerified=false)
    {
        if(positions.Count!=own.Count || !positions.Select(p=>p.Id).SequenceEqual(own.Select(l=>l.PositionId)) ||
            own.Select(l=>l.Id).Distinct().Count()!=own.Count ||
            own.Any(l=>l.Id<=0 || !double.IsFinite(l.Price) || !double.IsFinite(l.WorkPrice)))
            throw new SqlWriteDependencyException("Состав удаляемых строк КС не подтверждён.");
        var byPosition=peers.ToLookup(peer=>peer.Line.PositionId);
        for(var i=0;i<positions.Count;i++)
        {
            var retain=positions[i].RetainOnDelete && protectedLinksVerified;
            RequireExactDeletionQuantity(positions[i],own[i],byPosition[positions[i].Id].ToArray(),
                linkedReferencesVerified:retain || nativeLinesVerified,retainProtectedReferences:retain);
        }
    }

    // A row missing from the current section or act alone is not proof of
    // deletion. The exact native IDs must be absent globally, with precisely
    // the surviving peer references for a shared extra.
    internal sealed record DeletionProof(long PositionId,long LineId,bool RetainPosition,int RemainingReferences,
        bool RetainProtectedReferences=false,long? ReboundPositionId=null);

    // Stream exact native linked rows through the existing bounded fingerprint
    // codec; the position remains when these records exist. No dependent DML.
    internal static ProtectedDeletionEvidence ReadProtectedDeletion(DbDataReader reader,
        IReadOnlyDictionary<long,long> systems,long objectId,CancellationToken token,IReadOnlyList<Position> positions,
        bool validateChildHierarchy=true,bool readHierarchy=true,string? capturedHierarchy=null,
        IReadOnlySet<long>? deletionIds=null,HashSet<long>? allocationSystems=null,List<DeletionSection>? sectionRows=null)
    {
        var rootOrders=validateChildHierarchy ? positions.Where(p=>p.Root && p.Extra)
            .ToDictionary(p=>p.Id,p=>p.Order) : null;
        var count=0;
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            SqlWriteBinaryCodec.Text(writer,"act-extra-retained-links-v1");
            for(var set=0;set<5;set++)
            {
                if(!reader.NextResult()) throw new InvalidDataException("Нет состава защищённых ссылок доппозиции.");
                writer.Write(set);
                var invalidChild=set==3 && validateChildHierarchy?reader.GetOrdinal("invalid_extra_child"):-1;
                // The new eligibility bit is not a native position field.
                // Keep the existing protected-link digest shape unchanged.
                var nativeFields=reader.FieldCount-(invalidChild<0?0:1);
                if(invalidChild>=0 && invalidChild!=nativeFields)
                    throw new InvalidDataException("Unexpected protected child projection.");
                writer.Write(nativeFields);
                for(var i=0;i<nativeFields;i++)
                    SqlWriteBinaryCodec.Text(writer,reader.GetName(i));
                var childSystem=set==3?reader.GetOrdinal("system_id"):-1;
                var childStage=set==3?reader.GetOrdinal("stage_src"):-1;
                var parentId=set==3?reader.GetOrdinal("parent_id"):-1;
                var childOrder=set==3 && validateChildHierarchy?reader.GetOrdinal("order"):-1;
                var childId=set==3 && validateChildHierarchy?reader.GetOrdinal("id"):-1;
                var shipmentObject=set==4?reader.GetOrdinal("object_id"):-1;
                while(reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if(++count>MaxOriginalRows || set==3 &&
                        (!systems.TryGetValue(SqlInteger.ReadInt64(reader,parentId),out var expectedSystem) ||
                         SqlInteger.ReadInt64(reader,childSystem)!=expectedSystem || !reader.IsDBNull(childStage) ||
                         rootOrders is not null &&
                            (reader.GetInt32(invalidChild)!=0 || !rootOrders.TryGetValue(SqlInteger.ReadInt64(reader,parentId),out var rootOrder) ||
                             reader.IsDBNull(childOrder) || !NativeParentBeforeChild(SqlInteger.ReadInt64(reader,parentId),
                                rootOrder,SqlInteger.ReadInt64(reader,childId),SqlInteger.ReadInt32(reader,childOrder)))) ||
                        set==4 && SqlInteger.ReadInt64(reader,shipmentObject)!=objectId)
                        throw new SqlWriteDependencyException("Состав защищённых ссылок доппозиции вне проверенной области.");
                    writer.Write(true);
                    for(var i=0;i<nativeFields;i++)
                    {
                        var value=reader.IsDBNull(i)?null:reader.GetValue(i);
                        writer.Write(value is byte[]);
                        if(value is byte[] bytes) {writer.Write(bytes.Length);writer.Write(bytes);}
                        else SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
                    }
                }
                writer.Write(false);
            }
        });
        if(validateChildHierarchy) RequireNoIncomingExtraReferences(reader,deletionIds??systems.Keys.ToHashSet(),token);
        return new(count,digest,readHierarchy ? ReadNativeDeletionHierarchy(reader,systems.Values.ToHashSet(),token,allocationSystems,sectionRows) : capturedHierarchy);
    }

    internal static Original Read(SqlConnection conn,SqlTransaction tx,long contractId,long actId,long systemId,
        CancellationToken token=default,DeletionProof? deletionProof=null,long? linkedDeletionTarget=null,
        bool captureFormulaEffects=false,string deletionInputFormula="",long? protectedEditTarget=null,
        long expectedGrossAdjustmentCents=0,long? positiveQuantityTarget=null,
        bool allowDeletionFinancialMetadata=false,bool allowDeletionChildStage=false,bool captureSpecialEmptyHeader=false,
        bool capturePayableTag=false,IReadOnlyDictionary<long,long>? privatePayableOwners=null,IReadOnlySet<long>? payableSystems=null,
        bool capturePayableHierarchy=false,IReadOnlySet<long>? payablePositionSystems=null,
        bool requireDeletionHierarchy=false,long? deletionDependencyTarget=null,SqlKsReadModel? readModel=null)
    {
        var captureLinkedHierarchy=linkedDeletionTarget.HasValue;
        var checkDeletionHierarchy=captureLinkedHierarchy || requireDeletionHierarchy;
        // A displayed Snapshot can prove the absence of links for a bounded set once.
        // Each write retains the attested section layout and rechecks the selected target's detailed links before/after DML.
        if(privatePayableOwners is not null)
        {
            if(!capturePayableTag || tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted) ||
                privatePayableOwners.Count is <2 or >MaxOriginalRows ||
                linkedDeletionTarget is not long selected || privatePayableOwners.GetValueOrDefault(selected)!=systemId ||
                privatePayableOwners.Any(p=>p.Key<=0 || p.Value<=0) ||
                tx.IsolationLevel==IsolationLevel.Snapshot && (payableSystems is not null && !capturePayableHierarchy || payablePositionSystems is not null))
                throw new SqlWriteDependencyException("Недостоверный состав личных доппозиций КС-2.");
            var systems=privatePayableOwners.Values.ToHashSet();
            if(capturePayableHierarchy)
            {
                if(payablePositionSystems is not null && !payablePositionSystems.SetEquals(systems))
                    throw new SqlWriteDependencyException("Изменился исходный состав разделов доппозиций.");
                payablePositionSystems=systems;
            }
            else if(systems.Count>1)
            {
                if(payableSystems is not null && !payableSystems.SetEquals(systems))
                    throw new SqlWriteDependencyException("Изменился исходный состав разделов доппозиций.");
                payableSystems=systems;
            }
        }
        if(capturePayableHierarchy && (payableSystems is null || payablePositionSystems is null ||
            !payablePositionSystems.Contains(systemId) || !payablePositionSystems.IsSubsetOf(payableSystems)) ||
            !capturePayableHierarchy && payablePositionSystems is not null)
            throw new SqlWriteDependencyException("Нет полного исходного состава разделов и подразделов КС-2.");
        if(payableSystems is not null && (!capturePayableTag || payableSystems.Count is <2 or >MaxOriginalRows ||
            !payableSystems.Contains(systemId) || payableSystems.Any(id=>id<=0)))
            throw new SqlWriteDependencyException("Недостоверный состав разделов КС-2.");
        if(capturePayableTag && (!captureSpecialEmptyHeader || !allowDeletionFinancialMetadata))
            throw new SqlWriteDependencyException("Нет полного исходного ручного итога.");
        if(captureSpecialEmptyHeader && (!linkedDeletionTarget.HasValue || protectedEditTarget.HasValue ||
            allowDeletionChildStage || expectedGrossAdjustmentCents!=0 && !capturePayableTag))
            throw new SqlWriteDependencyException("Для пустой доппозиции особой формы нужен отдельный точный оригинал.");
        if((allowDeletionFinancialMetadata || allowDeletionChildStage) && !linkedDeletionTarget.HasValue ||
            linkedDeletionTarget.HasValue && protectedEditTarget.HasValue ||
            positiveQuantityTarget.HasValue && (linkedDeletionTarget.HasValue || protectedEditTarget.HasValue || captureFormulaEffects))
            throw new SqlWriteDependencyException("Неоднозначный владелец защищённых ссылок доппозиции.");
        // The narrow positive route keeps the original unstaged header and
        // uses the same bounded native link batch as edit/move/deletion.
        var protectedTarget=linkedDeletionTarget??protectedEditTarget??positiveQuantityTarget;
        if(deletionInputFormula.Length!=0 && (!captureFormulaEffects || !linkedDeletionTarget.HasValue ||
            deletionInputFormula.Length>1024 || !deletionInputFormula.Contains('@')))
            throw new SqlWriteDependencyException("Нужна точная формула нулевого ввода.");
        if(expectedGrossAdjustmentCents!=0 && !protectedEditTarget.HasValue && !linkedDeletionTarget.HasValue)
            throw new SqlWriteDependencyException("Корректировка требует точного оригинала редактирования доппозиции.");
        // Edit/move use the existing native financial header. The legacy
        // metadata DML never assigns saved manual amounts or gross.
        // A child stage alone does not make an unlinked extra unsafe.
        // Keep physical stage/stage_src, exact dependency and protected-link
        // guards; only an explicitly selected deletion may use the reviewed
        // child-stage and financial-metadata capabilities. Adjusted forms
        // already bind the exact gross, tag and financial header separately.
        var h=SqlActChargeOriginal.ReadGroup(conn,tx,contractId,actId,[SqlActChargeField.Pnr],token,
            requireUnstaged:!protectedEditTarget.HasValue && !allowDeletionChildStage,
            allowExtras:true,allowSpecialForms:protectedEditTarget.HasValue || linkedDeletionTarget.HasValue,
            expectedGrossAdjustmentCents:expectedGrossAdjustmentCents,
            allowAdjustedSpecialForms:(protectedEditTarget.HasValue || linkedDeletionTarget.HasValue) && expectedGrossAdjustmentCents!=0,
            allowExtraFinancialMetadata:protectedEditTarget.HasValue || allowDeletionFinancialMetadata,
            captureUnselected:captureSpecialEmptyHeader,captureNativeRequisites:captureSpecialEmptyHeader,
            captureSignatureFinancialSettings:captureSpecialEmptyHeader && allowDeletionFinancialMetadata,readModel:readModel).Single();
        if(captureSpecialEmptyHeader && allowDeletionFinancialMetadata &&
            (!IsManualEmptyOwner(h.Identity,capturePayableTag) || !CanDeleteSpecialEmpty(h,capturePayableTag)))
            throw new SqlWriteDependencyException("Изменились ручной итог или допуски удаления пустой доппозиции.");
        if(expectedGrossAdjustmentCents!=0 && (h.Identity.SpecialForm is null ||
                !protectedEditTarget.HasValue && h.Identity.SmrMode!="pos" &&
                    !SqlActChargeOriginal.SupportsMode(SqlActChargeField.Smr,h.Identity.SmrMode)) ||
            !protectedEditTarget.HasValue && !linkedDeletionTarget.HasValue && (h.Identity.SectionJson.Length!=0 ||
                h.Identity.SmrBySystem || h.Identity.ManualTotalCents!=-1))
            throw new SqlWriteDependencyException("Доппозиции с ручным итогом, корректировкой или разбивкой требуют оригинала редактирования.");
        var payableTag=capturePayableTag ? SqlStageTargetCommand.ReadContractMaterialTags(conn,tx,[contractId],token,
            exactNativeText:true,protectNativeKeys:tx.IsolationLevel!=IsolationLevel.Snapshot).Single() : null;
        var specialFields=h.Identity.SpecialForm is null ? "" : ",ds_no,ds_date,ds_extra";
        var specialGuard=h.Identity.SpecialForm is null ? "" : """
            AND (ds_no IS NULL OR DATALENGTH(ds_no)<=@specialTextBytes)
            AND (ds_date IS NULL OR DATALENGTH(ds_date)<=@specialTextBytes)
            AND (ds_extra IS NULL OR DATALENGTH(ds_extra)<=@specialTextBytes)
            """;
        var manualGuard=captureSpecialEmptyHeader && allowDeletionFinancialMetadata
            ? "AND EXISTS(SELECT 1 FROM dbo.contracts c" +
                (tx.IsolationLevel==IsolationLevel.Snapshot ? "" : " WITH(HOLDLOCK)") + " WHERE c.id=@cid AND c.locked=0)" : "";
        // A paid removal may affect a linked KS-3. Capture its complete legal
        // scope and untouched native peers below; the same agreement aggregate
        // fence protects the pre/post-journal validation.
        if(capturePayableTag) manualGuard+="""
            AND NOT EXISTS(SELECT 1 FROM dbo.acts peer JOIN dbo.contracts member ON member.id=peer.contract_id
                WHERE member.agreement_id=@payableAgreement AND peer.signed IS NULL)
            """;
        var positionSystems=capturePayableHierarchy ? payablePositionSystems : payableSystems;
        var payableTargetSet=privatePayableOwners is null ? "" : """
            DECLARE @payableTargets TABLE(id bigint PRIMARY KEY);
            INSERT @payableTargets(id) SELECT k.value('(@id)[1]','bigint') FROM @payableIds.nodes('/ids/i') AS x(k);
            IF @@ROWCOUNT<>@payableCount THROW 51007,'Extra deletion target set incomplete',1;
            """;
        var systemSet=positionSystems is not {Count:>1} ? "" : """
            DECLARE @payableSystems TABLE(id bigint PRIMARY KEY);
            INSERT @payableSystems(id) SELECT k.value('(@id)[1]','bigint') FROM @systems.nodes('/ids/i') AS x(k);
            """;
        // Nested removal proves the whole ordered systems tree, but position
        // and protected-link evidence stays scoped to the selected sections.
        var inSystems=positionSystems is not {Count:>1} ? "=@system" : "IN(SELECT id FROM @payableSystems)";
        var systemRead=capturePayableHierarchy
            ? "SELECT TOP(@maxOriginalRowsPlusOne) sy.* FROM dbo.systems sy WHERE sy.contract_id=@cid ORDER BY sy.[order],sy.id;"
            : $"SELECT sy.* FROM dbo.systems sy WHERE sy.id {inSystems} AND sy.contract_id=@cid ORDER BY sy.id;";
        var automatic=capturePayableTag && (h.Identity.SmrMode=="pos" || h.Identity.SmrBySystem && h.Identity.SectionJson.Length==0) &&
            (h.Identity.SmrBySystem || h.Identity.SectionJson.Length!=0);
        var ownerFields=automatic ? ",sy.id,sy.[order]" : "";
        var ownerJoin=automatic ? "LEFT JOIN dbo.positions p ON p.id=al.position_id LEFT JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@cid" : "";
        using var cmd=new SqlCommand($$"""
            {{UnknownLinksSql}}
            {{systemSet}}
            {{payableTargetSet}}
            {{systemRead}}
            SELECT smr_amount,transport_amount{{specialFields}}
            FROM dbo.acts WHERE id=@act AND contract_id=@cid AND signed=0
            {{specialGuard}} {{manualGuard}};
            WITH peerAmounts AS (
                SELECT l.position_id,ROUND(SUM(l.qty),6) AS qty,COUNT_BIG(*) AS count
                FROM dbo.act_lines l JOIN dbo.positions p ON p.id=l.position_id
                WHERE p.system_id {{inSystems}} AND l.act_id<>@act GROUP BY l.position_id
            )
            {{PositionProjection}}
            FROM dbo.positions p LEFT JOIN peerAmounts peers ON peers.position_id=p.id
            WHERE p.system_id {{inSystems}} ORDER BY p.id;
            SELECT TOP(@maxOriginalRowsPlusOne) al.id,al.position_id,al.qty,al.qty_formula,al.price,al.work_price{{ownerFields}}
            FROM dbo.act_lines al {{ownerJoin}} WHERE al.act_id=@act ORDER BY al.position_id,al.id;
            SELECT TOP(@maxOriginalRowsPlusOne) a.id,a.contract_id,a.signed,l.id,l.position_id,l.qty,l.qty_formula,l.price,l.work_price
            FROM dbo.act_lines l JOIN dbo.positions p ON p.id=l.position_id
            LEFT JOIN dbo.acts a ON a.id=l.act_id
            WHERE p.system_id {{inSystems}} AND p.out_of_kp=1 AND l.act_id<>@act ORDER BY l.id;
            IF @hasDeletionInputFormula=1 OR EXISTS(SELECT 1 FROM dbo.act_lines WHERE act_id=@act AND DATALENGTH(qty_formula)<>0)
                OR EXISTS(
                    SELECT 1 FROM dbo.act_lines l JOIN dbo.positions p ON p.id=l.position_id
                    WHERE p.system_id {{inSystems}} AND p.out_of_kp=1 AND l.act_id<>@act AND CHARINDEX(N'@',l.qty_formula)>0)
                SELECT TOP(@maxOriginalRowsPlusOne) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0 ORDER BY p.id;
            ELSE SELECT CONVERT(bigint,NULL) AS id WHERE 1=0;
            """,conn,tx);
        if(positionSystems is {Count:>1}) cmd.Parameters.Add("@systems",SqlDbType.Xml).Value=new System.Xml.Linq.XElement("ids",
            positionSystems.Select(id=>new System.Xml.Linq.XElement("i",new System.Xml.Linq.XAttribute("id",id))))
            .ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
        if(privatePayableOwners is not null)
        {
            cmd.Parameters.Add("@payableIds",SqlDbType.Xml).Value=new System.Xml.Linq.XElement("ids",
                privatePayableOwners.Keys.Select(id=>new System.Xml.Linq.XElement("i",new System.Xml.Linq.XAttribute("id",id))))
                .ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
            cmd.Parameters.Add("@payableCount",SqlDbType.Int).Value=privatePayableOwners.Count;
        }
        if(capturePayableTag) cmd.Parameters.Add("@payableAgreement",SqlDbType.BigInt).Value=h.Identity.AgreementId;
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        cmd.Parameters.Add("@maxOriginalRowsPlusOne",SqlDbType.Int).Value=MaxOriginalRows+1;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=systemId;
        cmd.Parameters.Add("@hasDeletionInputFormula",SqlDbType.Bit).Value=deletionInputFormula.Length!=0;
        if(h.Identity.SpecialForm is not null)
            cmd.Parameters.Add("@specialTextBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength*sizeof(char);
        if(deletionProof is not null)
        {
            // Append to the existing authoritative post-DML batch; no
            // additional connection, round trip or full-table snapshot.
            cmd.CommandText+="""
                SELECT (SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@deletedPosition),
                       (SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE id=@deletedLine
                           AND (@reboundPosition IS NULL OR (position_id=@reboundPosition AND act_id=@act))),
                       (SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE position_id=@deletedPosition),
                       CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=@deletedPosition)
                         OR EXISTS(SELECT 1 FROM dbo.movements WHERE position_id=@deletedPosition)
                         OR EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id=@deletedPosition)
                         OR EXISTS(SELECT 1 FROM dbo.positions WHERE parent_id=@deletedPosition OR stage_src=@deletedPosition)
                       THEN 1 ELSE 0 END;
                """;
            cmd.Parameters.Add("@deletedPosition",SqlDbType.BigInt).Value=deletionProof.PositionId;
            cmd.Parameters.Add("@deletedLine",SqlDbType.BigInt).Value=deletionProof.LineId;
            cmd.Parameters.Add("@reboundPosition",SqlDbType.BigInt).Value=(object?)deletionProof.ReboundPositionId??DBNull.Value;
        }
        if(protectedTarget.HasValue)
        {
            if(privatePayableOwners is null)
            {
                cmd.CommandText+=ProtectedDeletionQueries("@retainedPosition",checkDeletionHierarchy,captureLinkedHierarchy && !capturePayableHierarchy);
                cmd.Parameters.Add("@retainedPosition",SqlDbType.BigInt).Value=protectedTarget.Value;
            }
            else
            {
                // The exact set is checked against the displayed owners below. No per-ID parameters or auxiliary SQL reads.
                cmd.CommandText+=ProtectedDeletionQueries("SELECT id FROM @payableTargets",
                    checkDeletionHierarchy,captureLinkedHierarchy && !capturePayableHierarchy);
            }
        }
        if(requireDeletionHierarchy && !captureLinkedHierarchy)
        {
            if(deletionDependencyTarget is not >0)
                throw new SqlWriteDependencyException("Нет точной удаляемой доппозиции.");
            // Generic deletion and inverse clone may not have a selected
            // deletion original. The actual disappearing native ID still
            // requires the same global formula absence before/after DML.
            cmd.CommandText+=IncomingExtraReferencesQuery("@deletionDependencyTarget")+"\n"+DeletionHierarchyQuery;
            cmd.Parameters.Add("@deletionDependencyTarget",SqlDbType.BigInt).Value=deletionDependencyTarget.Value;
        }
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!r.Read()) throw new SqlWriteDependencyException("Раздел не принадлежит договору.");
        var columns=Enumerable.Range(0,r.FieldCount).ToArray();
        string systemDigest;
        var flatPayableSystem=false;
        var payableHierarchy=capturePayableHierarchy ? new List<(long Id,string Name,long Parent)>() : null;
        if(payableSystems is null)
        {
            if(capturePayableTag)
            {
                var parent=r.GetOrdinal("parent_id");
                flatPayableSystem=r.IsDBNull(parent) || SqlInteger.ReadInt64(r,parent)==0;
            }
            systemDigest=DigestFields(r,columns);
            if(r.Read()) throw new InvalidDataException("Неоднозначный владелец раздела КС.");
        }
        else
        {
            var members=new HashSet<long>(); var digests=new List<string>(payableSystems.Count);
            var ordinal=r.GetOrdinal("id"); var parent=r.GetOrdinal("parent_id");
            var name=r.GetOrdinal("name");
            var nativeOrder=payableHierarchy is null ? -1 : r.GetOrdinal("order");
            do
            {
                token.ThrowIfCancellationRequested();
                var id=SqlInteger.ReadInt64(r,ordinal);
                var parentId=r.IsDBNull(parent) ? 0L : SqlInteger.ReadInt64(r,parent);
                if(!members.Add(id) || members.Count>payableSystems.Count || payableHierarchy is null && parentId!=0 ||
                    nativeOrder>=0 && r.IsDBNull(nativeOrder))
                    throw new SqlWriteDependencyException("Изменился исходный состав разделов КС-2.");
                payableHierarchy?.Add((id,r.IsDBNull(name) ? "" : r.GetString(name),parentId));
                digests.Add(DigestFields(r,columns));
            } while(r.Read());
            if(!payableSystems.SetEquals(members) || payableHierarchy is not null &&
                !ValidPayableHierarchy(payableHierarchy,payableSystems,payablePositionSystems!))
                throw new SqlWriteDependencyException("Изменились разделы КС.");
            systemDigest=SqlActSignatureCommand.Digest(digests);
        }
        if(!r.NextResult() || !r.Read()) throw new InvalidDataException("Нет финансового оригинала КС.");
        var smr=r.GetDouble(0); var transport=r.GetDouble(1);
        SqlWriteValue Ds(int ordinal)=>SqlWriteValue.From(r.IsDBNull(ordinal)?null:r.GetString(ordinal));
        var specialRequisites=h.Identity.SpecialForm is null ? null :
            new SqlActQuantityCommand.SpecialWorkWitness(Ds(2),Ds(3),Ds(4));
        if(r.Read() || !r.NextResult()) throw new InvalidDataException("Нет состава раздела КС.");
        var positions=ReadPositions(r,token);
        if(!r.NextResult()) throw new InvalidDataException("Нет состава строк КС.");
        var lines=new List<Line>();
        var owners=automatic ? new List<AllocationOwner>() : null;
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            if(lines.Count>=MaxOriginalRows || r.IsDBNull(3) || r.GetString(3).Length>1024)
                throw new SqlWriteDependencyException("Состав строк или формул КС вне допустимого пакета.");
            lines.Add(new(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),r.GetDouble(2),r.GetString(3),r.GetDouble(4),r.GetDouble(5)));
            if(owners is not null)
            {
                if(r.IsDBNull(6) || r.IsDBNull(7)) throw new SqlWriteDependencyException("Нет раздела строки автоматической разбивки.");
                owners.Add(new(lines[^1].PositionId,SqlInteger.ReadInt64(r,6),SqlInteger.ReadInt32(r,7)));
            }
        }
        if(!r.NextResult()) throw new InvalidDataException("Нет состава общих доппозиций.");
        var peerLines=ReadPeers(r,contractId,token,allowLinkedFormulas:true);
        if(!r.NextResult()) throw new InvalidDataException("Нет исходных позиций формул КС.");
        var sources=new HashSet<long>();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            if(sources.Count==MaxOriginalRows || !sources.Add(SqlInteger.ReadInt64(r,0)))
                throw new SqlWriteDependencyException("Исходный состав формул КС вне допустимого пакета.");
        }
        if(deletionProof is not null)
        {
            if(!r.NextResult() || !r.Read() ||
                r.GetInt64(0)!=(deletionProof.RetainPosition?1L:0L) ||
                r.GetInt64(1)!=(deletionProof.ReboundPositionId.HasValue?1L:0L) || r.GetInt64(2)!=deletionProof.RemainingReferences ||
                r.GetInt32(3)!=(deletionProof.RetainProtectedReferences?1:0) || r.Read())
                throw new InvalidDataException("Глобальное отсутствие удалённой строки или состав оставшихся ссылок не подтверждены.");
        }
        // The linked-delete batch already reads the entire native section tree.
        var allocationSystems=capturePayableTag && (h.Identity.SmrBySystem || h.Identity.SectionJson.Length!=0) ?
            (payableHierarchy?.Select(s=>s.Id).ToHashSet() ?? new HashSet<long>()) : null;
        var protectedDeletion=protectedTarget.HasValue?ReadProtectedDeletion(r,
            privatePayableOwners ?? new Dictionary<long,long>{{protectedTarget.Value,systemId}},
            h.Identity.ObjectId,token,positions,checkDeletionHierarchy,captureLinkedHierarchy && !capturePayableHierarchy,
            captureLinkedHierarchy && capturePayableHierarchy ? systemDigest : null,allocationSystems:allocationSystems):null;
        if(allocationSystems is not null && !ExactPayableAllocation(h.Identity,allocationSystems,Money.FromDouble(smr),Money.FromDouble(transport)))
            throw new SqlWriteDependencyException("Распределённые начисления не совпадают с разделами и суммами КС.");
        string? deletionHierarchy=null;
        if(requireDeletionHierarchy && !captureLinkedHierarchy)
        {
            RequireNoIncomingExtraReferences(r,new HashSet<long>{deletionDependencyTarget!.Value},token);
            deletionHierarchy=ReadNativeDeletionHierarchy(r,new HashSet<long>{systemId},token);
        }
        if(privatePayableOwners is not null)
        {
            var own=lines.Select(l=>l.PositionId).ToHashSet();
            var extras=positions.Where(p=>p.Extra && own.Contains(p.Id)).ToArray();
            var remainingTargets=privatePayableOwners.Keys.Where(id=>deletionProof is null || id!=deletionProof.PositionId).ToHashSet();
            if(protectedDeletion is null || !remainingTargets.SetEquals(extras.Select(p=>p.Id)) ||
                extras.Any(p=>!p.Root || p.Unsafe && !p.RetainOnDelete || privatePayableOwners.GetValueOrDefault(p.Id)!=p.SystemId) ||
                (protectedDeletion.Count>0)!=positions.Any(p=>privatePayableOwners.ContainsKey(p.Id) && p.RetainOnDelete))
                throw new SqlWriteDependencyException("Не подтверждён состав доппозиций и защищённых ссылок.");
        }
        else if(protectedDeletion is not null)
        {
            var target=positions.SingleOrDefault(p=>p.Id==protectedTarget.Value);
            if((protectedDeletion.Count>0)!=(target?.RetainOnDelete==true))
                throw new SqlWriteDependencyException("Состав защищённых ссылок доппозиции не подтверждён.");
        }
        if(r.NextResult()) throw new InvalidDataException("Unexpected extra original result.");
        r.Close(); // Only an actual stale graph needs the bounded second read.
        // Name/price/order edits preserve native formulas verbatim. Validate
        // their source ownership without recalculating other acts. Quantity
        // edits with linked extras use the complete quantity graph instead.
        if(lines.Any(line=>line.Formula.Length!=0 && !sources.Contains(line.PositionId) &&
            !DeletionFormulaAllowed(line,linkedReferencesVerified:true)))
            throw new SqlWriteDependencyException("Недопустимый исходный текст формулы доппозиции.");
        var nativeLines=lines.AsReadOnly();
        PayableFormulaProof? payableFormulas=null;
        var stableRemaining=true;
        IReadOnlyList<(long PositionId,decimal Qty,string Formula,bool FromEdit)>? dependentUpdates=null;
        try
        {
            if(deletionInputFormula.Length!=0 || lines.Any(line=>line.Formula.Length!=0))
            {
                var formulaLines=lines.ToDictionary(line=>line.PositionId,
                    line=>(QtyFormula:line.Formula,Qty:Money.FromDouble(line.Qty)));
                var calculated=ActQuantityFormulas.Calculate(formulaLines,formulaLines.ToDictionary(pair=>pair.Key,
                    pair=>(pair.Value.Qty,pair.Value.QtyFormula)),sources);
                if(capturePayableTag) payableFormulas=PayableFormulaProof.FromCalculated(nativeLines,calculated);
                // Zero-cell input in the legacy formula writer also updates
                // stale remaining formulas. Do not silently skip that DML.
                stableRemaining=calculated.All(pair=>pair.Key==linkedDeletionTarget ||
                    Math.Abs(pair.Value-formulaLines[pair.Key].Qty)<=0.000000000001m);
                if(linkedDeletionTarget.HasValue)
                {
                    if(captureFormulaEffects && (!stableRemaining || deletionInputFormula.Length!=0))
                    {
                        var planned=ActCommandPolicy.PlanFormulaUpdates(formulaLines,sources,
                            linkedDeletionTarget.Value,0m,deletionInputFormula);
                        if(planned[0].Qty>0.000001m)
                            throw new SqlWriteDependencyException("Связанная формула даёт положительный объём; требуется маршрут редактирования графа КС.");
                        dependentUpdates=planned.Where(update=>!update.FromEdit).ToArray();
                        stableRemaining=dependentUpdates.Count==0;
                    }
                }
            }
            foreach(var peer in peerLines.Where(p=>p.Line.Formula.Contains('@')))
                ActQuantityFormulas.RequireAllowedStoredReferences(peer.Line.Formula,sources);
        }
        catch(Exception ex) when(ex is not SqlWriteDependencyException &&
            ex is (InvalidOperationException or FormatException or OverflowException or ArgumentException))
        { throw new SqlWriteDependencyException("Формулы КС не образуют допустимый исходный граф."); }
        var formulaDeletion=dependentUpdates is {Count:>0}
            ? CaptureFormulaDeletion(conn,tx,h,lines,sources,dependentUpdates,token):null;
        var payableLegal=capturePayableTag ? ReadPayableLegal(conn,tx,h,token,readModel) : null;
        return new(h,systemId,systemDigest,smr,transport,positions,nativeLines,peerLines,linkedDeletionTarget,
            stableRemaining,protectedDeletion,formulaDeletion,deletionInputFormula,protectedEditTarget,positiveQuantityTarget)
            {HasLinkedExtras=lines.Any(l=>l.Formula.Contains('@') && !sources.Contains(l.PositionId)),
                AllocationSystems=allocationSystems,AllocationOwners=owners?.AsReadOnly(),PayableFormulas=payableFormulas,SpecialRequisites=specialRequisites,AllowDeletionFinancialMetadata=allowDeletionFinancialMetadata,
                AllowDeletionChildStage=allowDeletionChildStage,PayableTag=payableTag,PayableLegal=payableLegal,PrivatePayableOwners=privatePayableOwners,
                PayableSystems=payableSystems,PayablePositionSystems=payablePositionSystems,
                PayableHierarchy=payableHierarchy?.AsReadOnly(),FlatPayableSystem=flatPayableSystem,
                DeletionHierarchyDigest=deletionHierarchy};
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,long actId,long systemId,
        CancellationToken token=default,long? linkedDeletionTarget=null,bool captureFormulaEffects=false,string deletionInputFormula="",long? protectedEditTarget=null,
        long expectedGrossAdjustmentCents=0,long? positiveQuantityTarget=null,
        bool allowDeletionFinancialMetadata=false,bool allowDeletionChildStage=false)
        =>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
        (conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            return Read(conn,tx,contractId,actId,systemId,ct,linkedDeletionTarget:linkedDeletionTarget,
                captureFormulaEffects:captureFormulaEffects,deletionInputFormula:deletionInputFormula,
                protectedEditTarget:protectedEditTarget,expectedGrossAdjustmentCents:expectedGrossAdjustmentCents,
                positiveQuantityTarget:positiveQuantityTarget,allowDeletionFinancialMetadata:allowDeletionFinancialMetadata,
                allowDeletionChildStage:allowDeletionChildStage);
        },token);

    // Capture only the section the user is about to edit. The already
    // displayed sheet must still be exact; never silently replace it with a
    // newer baseline. Native originals and the cursor share this Snapshot.
    internal static Task<Original> CaptureForSheetAsync(string cs,string nonce,long contractId,long actId,
        long systemId,SqlServerActs.ActSheetData displayed,Guid epoch,CancellationToken token=default,
        long? linkedDeletionTarget=null,bool captureFormulaEffects=false,string deletionInputFormula="",long? protectedEditTarget=null,
        long expectedGrossAdjustmentCents=0,long? positiveQuantityTarget=null,
        bool allowDeletionFinancialMetadata=false,bool allowDeletionChildStage=false,bool captureSpecialEmptyHeader=false)
        =>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            if(SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct).ProtocolEpoch!=epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола.");
            var sheet=SqlServerActs.ActSheet(conn,actId,contractId,ct,transaction:tx);
            if(SqlActSignatureCommand.Digest(sheet)!=SqlActSignatureCommand.Digest(displayed))
                throw new SqlWriteDependencyException("Отображаемая КС изменилась. Обновите её перед правкой.");
            return Read(conn,tx,contractId,actId,systemId,ct,linkedDeletionTarget:linkedDeletionTarget,
                captureFormulaEffects:captureFormulaEffects,deletionInputFormula:deletionInputFormula,
                protectedEditTarget:protectedEditTarget,expectedGrossAdjustmentCents:expectedGrossAdjustmentCents,
                positiveQuantityTarget:positiveQuantityTarget,allowDeletionFinancialMetadata:allowDeletionFinancialMetadata,
                allowDeletionChildStage:allowDeletionChildStage,captureSpecialEmptyHeader:captureSpecialEmptyHeader);
        },token);

    internal static SqlActExtraCommand Add(string nonce,Original original,string name,string unit,decimal qty,decimal price,Guid operation,Guid session)
        =>new(nonce,original,Action.Add,0,name,unit,qty,price,operation,session);
    internal static SqlActExtraCommand Edit(string nonce,Original original,long positionId,string name,string unit,decimal price,Guid operation,Guid session,
        bool preservePrice=false)
        =>new(nonce,original,Action.Edit,positionId,name,unit,0m,price,operation,session,preservePrice:preservePrice);
    internal static SqlActExtraCommand Move(string nonce,Original original,long positionId,int direction,
        long? anchorId,bool before,Guid operation,Guid session)
        =>new(nonce,original,Action.Move,positionId,"","",0m,0m,operation,session,direction,anchorId,before);
    internal static SqlActExtraCommand Delete(string nonce,Original original,long positionId,Guid operation,Guid session)
        =>new(nonce,original,Action.Delete,positionId,"","",0m,0m,operation,session);
    internal static SqlActExtraCommand SetQuantity(string nonce,Original original,long positionId,decimal qty,Guid operation,Guid session,
        string formula="")
    {
        if(formula.Contains('@'))
        {
            if(qty!=0m || original.LinkedDeletionTarget!=positionId || original.DeletionInputFormula!=formula)
                throw new SqlWriteDependencyException("Связанная формула не подтверждена как нулевой ввод.");
        }
        else if(original.DeletionInputFormula.Length!=0 || !ActQuantityInput.MatchesIndependentFormula(formula,(double)qty))
            throw new SqlWriteDependencyException("Связанная или неточная формула доппозиции.");
        if(qty<=0.000001m && qty>=0m)
        {
            if(original.LinkedDeletionTarget!=positionId)
                throw new SqlWriteDependencyException("Для нулевого ввода нужен исходный граф конкретной доппозиции.");
            if(!original.RemainingFormulaValuesExact && original.FormulaDeletion is null)
                throw new SqlWriteDependencyException("Нужен подтверждённый граф пересчёта объёмов КС.");
            return new(nonce,original,Action.Delete,positionId,"","",0m,0m,operation,session,recalculateDeletion:true);
        }
        return new(nonce,original,Action.Quantity,positionId,"","",qty,0m,operation,session,quantityFormula:formula);
    }

    internal IEnumerable<(long LineId,long PositionId)> ReceiptLineOwners =>
        original.Lines.Select(l=>(l.Id,IsCloneUndo && l.PositionId==cloneId?positionId:l.PositionId))
            .Concat(formulaDeletion?.Edits.Select(e=>(e.Before.Id,e.Before.PositionId)) ?? Enumerable.Empty<(long,long)>());
    internal IEnumerable<(long PositionId,long SystemId)> ReceiptPositionOwners =>
        original.Positions.Select(p=>(p.Id,p.SystemId))
            .Concat(formulaDeletion?.Edits.Select(e=>(e.Position.Id,e.Position.SystemId)) ?? Enumerable.Empty<(long,long)>());
    internal long ReceiptSystemId => original.SystemId;

    internal long CreatedId(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        if(clone) return ReadConfirmedCloneId(conn,tx,token,acknowledged:null);
        var h=original.Header;
        using var cmd=new SqlCommand("""
            SELECT TOP(2) p.id FROM dbo.change_log l JOIN dbo.positions p ON p.id=l.entity_id
            JOIN dbo.act_lines al ON al.position_id=p.id AND al.act_id=@act
            WHERE l.entity=N'position' AND l.action=N'create' AND l.contract_id=@cid
              AND p.system_id=@system AND p.out_of_kp=1
              AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
            """,conn,tx);
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=h.Identity.ContractId;
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=h.ActId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=original.SystemId;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!r.Read()) throw new SqlWriteDependencyException("Нет подтверждённой созданной доппозиции.");
        var id=SqlInteger.ReadInt64(r,0);
        if(id<=0 || r.Read() || r.NextResult()) throw new InvalidDataException("Неоднозначный ID доппозиции.");
        return id;
    }

    private long ReadExactCloneId(SqlConnection conn,SqlTransaction tx,CancellationToken token=default,
        byte[]? emitted=null,long? expectedId=null)
    {
        var h=original.Header;
        var sourceLine=original.Lines.Single(l=>l.PositionId==positionId);
        // Count raw markers before joining: a second marker cannot disappear
        // just because its referenced row is missing or belongs elsewhere.
        using var cmd=new SqlCommand("""
            WITH raw_marker AS (
                SELECT TOP(2) l.id,l.entity_id,l.details FROM dbo.change_log l
                WHERE l.entity=N'position' AND l.action=N'create' AND l.contract_id=@cid
                  AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
                ORDER BY l.id
            ), exact_marker AS (
                SELECT entity_id,details,COUNT_BIG(*) OVER() AS witnesses FROM raw_marker
            )
            SELECT TOP(2) p.id,l.witnesses FROM exact_marker l
            JOIN dbo.positions p ON p.id=l.entity_id AND p.system_id=@system
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@cid
            JOIN dbo.acts a ON a.id=@act AND a.contract_id=@cid
            JOIN dbo.act_lines al ON al.position_id=p.id AND al.act_id=a.id AND al.id=@line
            WHERE p.out_of_kp=1 AND p.parent_id IS NULL AND p.id<>@source
              AND DATALENGTH(l.details)=DATALENGTH(@details)
              AND l.details COLLATE Latin1_General_100_BIN2=@details;
            """+"\n"+SqlWriteGeneratedIds.FixtureColumnProbeSql+"\n"+SqlWriteGeneratedIds.ReadPayloadSql,conn,tx);
        var marker=SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=h.Identity.ContractId;
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=h.ActId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=original.SystemId;
        cmd.Parameters.Add("@line",SqlDbType.BigInt).Value=sourceLine.Id;
        cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=positionId;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=marker;
        cmd.Parameters.Add("@details",SqlDbType.NVarChar,128).Value="Копия доппозиции "+positionId+marker;
        var size=SqlWriteGeneratedIds.PayloadBytes(1);
        SqlWriteGeneratedIds.BindPayloadRead(cmd,Intent,size);
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!r.Read()) throw new SqlWriteDependencyException("Нет точной связи строк КС с созданной копией.");
        var id=SqlInteger.ReadInt64(r,0);
        if(r.GetInt64(1)!=1 || r.Read() || !r.NextResult() || !r.Read())
            throw new InvalidDataException("Неоднозначный ID копии доппозиции.");
        var protectedIdentity=SqlWriteGeneratedIds.DecodeFixtureColumnState(r.GetValue(0));
        if(r.Read() || !r.NextResult()) throw new InvalidDataException("Нет журнала ID копии доппозиции.");
        var payload=SqlWriteGeneratedIds.DecodePayloadRow(r,size);
        if(r.NextResult() || original.Positions.Any(p=>p.Id==id))
            throw new InvalidDataException("ID копии совпал с исходной позицией.");
        RequireCloneJournalIdentity(Intent,FixtureNonce,id,protectedIdentity,payload,emitted,expectedId);
        return id;
    }

    internal static void RequireCloneJournalIdentity(SqlWriteIntent intent,string nonce,long id,bool protectedIdentity,
        byte[]? persisted,byte[]? emitted,long? expectedId=null)
    {
        if(id<=0 || (expectedId is long exactId && id!=exactId) ||
            (!protectedIdentity && (persisted is not null || emitted is not null)) ||
            protectedIdentity && (persisted is null || emitted is not null && !emitted.AsSpan().SequenceEqual(persisted) ||
                SqlWriteGeneratedIds.Decode(persisted,intent,nonce,1)[0]!=id))
            throw new InvalidDataException("ID копии не совпадает с защищённым журналом операции.");
    }

    internal static byte[]? BindConfirmedCloneIdentity(byte[]? pinned,byte[]? acknowledged)
    {
        if(pinned is not null && acknowledged is not null && !pinned.AsSpan().SequenceEqual(acknowledged))
            throw new InvalidDataException("Квитанция копии не совпадает с подтверждённым оригиналом.");
        return pinned??acknowledged;
    }

    private long ReadConfirmedCloneId(SqlConnection conn,SqlTransaction tx,CancellationToken token,byte[]? acknowledged)
    {
        // The v1 receipt codec intentionally omits the separate generated-ID
        // slot. Retain the checked forward witness on the same command after
        // journal reconciliation; a missing slot must not downgrade its proof.
        var proof=confirmedClone;
        var identity=BindConfirmedCloneIdentity(proof?.Identity,acknowledged);
        return ReadExactCloneId(conn,tx,token,identity,proof?.Id);
    }

    internal Task<long> ReadConfirmedCreatedIdAsync(string cs,Guid owner,SqlWriteExecutionResult result)
    {
        if(!IsCreation) throw new InvalidOperationException("Это не создание доппозиции.");
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            if(SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct).ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола.");
            return clone ? ReadConfirmedCloneId(conn,tx,ct,receipt.GeneratedIdentity) : CreatedId(conn,tx,ct);
        },default);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact extra intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(RequiresTerminalEditMove || RequiresTerminalClone)
            throw new InvalidOperationException("Reversible extra edit or clone requires terminal journal proof.");
        return ApplyCore(conn,tx,intent,recordReceipt:false);
    }

    internal SqlWriteReceipt ApplyAndRecordClone(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(!RequiresTerminalClone)
            throw new InvalidOperationException("Terminal clone proof requires an extra clone command.");
        return ApplyCore(conn,tx,intent,recordReceipt:true);
    }

    internal SqlWriteReceipt ApplyAndRecordEditMove(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(!RequiresTerminalEditMove)
            throw new InvalidOperationException("Terminal edit/move proof requires a reversible extra command.");
        return ApplyCore(conn,tx,intent,recordReceipt:true);
    }

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if(!IsDeletion) throw new InvalidOperationException("Terminal deletion proof requires a deletion command.");
        return ApplyCore(conn,tx,intent,recordReceipt:true);
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool recordReceipt)
    {
        RequireIntent(intent);
        if(original.PayableAct is not null && original.PayableLegal is null)
            throw new SqlWriteDependencyException("Нет исходного юридического финансового состава удаления КС-2.");
        var h=original.Header;
        var specialEmpty=action==Action.Delete && h.NativeRequisites is not null;
        var current=Read(conn,tx,h.Identity.ContractId,h.ActId,original.SystemId,
            linkedDeletionTarget:original.LinkedDeletionTarget,
            captureFormulaEffects:original.FormulaDeletion is not null || original.DeletionInputFormula.Length!=0,
            deletionInputFormula:original.DeletionInputFormula,protectedEditTarget:original.ProtectedEditTarget,
            expectedGrossAdjustmentCents:h.Identity.GrossAdjustmentCents,positiveQuantityTarget:original.PositiveQuantityTarget,
            allowDeletionFinancialMetadata:original.AllowDeletionFinancialMetadata,allowDeletionChildStage:original.AllowDeletionChildStage,
            captureSpecialEmptyHeader:specialEmpty,capturePayableTag:original.PayableAct is not null,privatePayableOwners:original.PayableLegal is not null ? original.PrivatePayableOwners : null,
            payableSystems:original.PayableSystems,
            capturePayableHierarchy:original.PayableHierarchy is not null,payablePositionSystems:original.PayablePositionSystems,
            requireDeletionHierarchy:action==Action.Delete || IsCloneUndo,
            deletionDependencyTarget:IsCloneUndo ? cloneId : action==Action.Delete ? positionId : null);
        if(original.PayableAct is not null && (HasUnprovedPayableFormula(current) ||
            original.PayableLegal is { } legal && !legal.Matches(current.PayableLegal)) ||
            current.PayableTag!=original.PayableTag || current.PayableDigest!=original.PayableDigest || !current.Header.Identity.SameNative(h.Identity) ||
            h.Identity.SpecialForm is not null && current.SpecialRequisites is null ||
            specialEmpty && (!SameSpecialEmptyHeader(h,current.Header,original.PayableAct is not null) ||
                h.ExtraFinancialStorageDigest!=current.Header.ExtraFinancialStorageDigest || current.SpecialRequisites!=original.SpecialRequisites) ||
            !SameNativeSequence(current.Positions,original.Positions,SameNative) ||
            !SameNativeSequence(current.Lines,original.Lines,SameNative) ||
            !SameNativeSequence(current.PeerLines,original.PeerLines,SameNative) ||
            current.HasLinkedExtras!=original.HasLinkedExtras ||
            current.RemainingFormulaValuesExact!=original.RemainingFormulaValuesExact)
            throw new SqlWriteDependencyException("КС или выбранный раздел изменились после подтверждения.");
        // The extra identity slot is optional on older owned fixtures.
        // Probe before DML so a malformed installed slot cannot downgrade.
        var protectedClone=clone && SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default);
        long id=positionId;
        if(IsCloneUndo)
        {
            var oldLine=cloneSource!.original.Lines.Single(l=>l.PositionId==positionId);
            _=RequirePosition(current,cloneId);
            if(cloneSource.ReadExactCloneId(conn,tx,emitted:cloneReceiptIdentity)!=cloneId)
                throw new SqlWriteDependencyException("ID отменяемой копии не совпадает с журналом собственной операции.");
            SqlServerActs.UndoExtraCloneCore(conn,tx,h.Identity.ContractId,h.ActId,original.SystemId,
                positionId,cloneId,oldLine.Id,oldLine.Price,order!.Select(p=>(p.Key,p.Value)));
        }
        else if(action==Action.Add)
        {
            id=SqlServerActs.AddExtraLineCore(conn,tx,h.ActId,original.SystemId,name,unit,requestedQty,requestedPrice,
                h.Identity.ContractId,intent.OperationId);
            if(CreatedId(conn,tx)!=id) throw new InvalidDataException("Не подтверждён ID новой доппозиции.");
        }
        else
        {
            _=RequirePosition(current,id,allowProtectedLinks:action is Action.Delete or Action.Edit or Action.Move or Action.Quantity);
            if(action==Action.Edit)
            {
                id=SqlServerActs.UpdateExtraLineCore(conn,tx,h.ActId,id,name,unit,requestedPrice,h.Identity.ContractId,
                    clone?intent.OperationId:null,clone?order!.Count:null,inverseLinePrice,
                    nativeInverseEdit?price:null);
                if(clone ? id<=0 || current.Positions.Any(p=>p.Id==id) : id!=positionId)
                    throw new InvalidDataException("Не подтверждена идентичность доппозиции.");
            }
            else if(action==Action.Move)
                SqlServerActs.MoveExtraLineCore(conn,tx,h.Identity.ContractId,h.ActId,id,original.SystemId,
                    order!.Select(p=>(p.Key,p.Value)));
            else if(action==Action.Quantity)
                SqlServerActs.SetExtraQuantityCore(conn,tx,h.ActId,id,h.Identity.ContractId,requestedQty,quantityFormula,
                    restoredPrivateAggregate);
            else
            {
                SqlServerActs.DeleteExtraLineCore(conn,tx,h.ActId,id,h.Identity.ContractId,syncWork:formulaDeletion is null);
                if(formulaDeletion is not null)
                {
                    foreach(var edit in formulaDeletion.Edits)
                        SqlServerActs.ApplyExistingFormulaLineCore(conn,tx,h.ActId,edit.Before.Id,
                            edit.Before.PositionId,edit.Quantity,edit.Before.Formula,edit.Position.Extra);
                    SqlServerDatabase.SyncActWork(conn,tx,new[]{h.ActId});
                    SqlServerActs.LogQuantityBatch(conn,tx,h.ActId,h.Identity.ContractId,formulaDeletion.Edits.Count+1);
                }
            }
        }
        DeletionProof? deletionProof=action==Action.Delete
            ? new(positionId,current.Lines.Single(l=>l.PositionId==positionId).Id,shared||retainProtected,
                current.PeerLines.Count(peer=>peer.Line.PositionId==positionId),retainProtected)
            : IsCloneUndo ? new(cloneId,current.Lines.Single(l=>l.PositionId==cloneId).Id,false,0,
                ReboundPositionId:positionId) : null;
        // The journal is provisional in this transaction. Verify the native
        // result after both business/audit DML and the journal INSERT. A
        // mismatch rolls back them all; only the checked postimage seeds Undo.
        var cloneIdentity=protectedClone ? SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[id]) : null;
        if(recordReceipt)
            SqlWriteReceiptStore.Record(conn,tx,intent,new SqlWriteReceipt(intent,
                intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                { GeneratedIdentity=cloneIdentity });
        if(clone && ReadExactCloneId(conn,tx,emitted:cloneIdentity)!=id)
            throw new InvalidDataException("Не подтверждён ID созданной копии после журнала.");
        var after=Read(conn,tx,h.Identity.ContractId,h.ActId,original.SystemId,deletionProof:deletionProof,
            linkedDeletionTarget:original.LinkedDeletionTarget,protectedEditTarget:original.ProtectedEditTarget,
            expectedGrossAdjustmentCents:h.Identity.GrossAdjustmentCents,positiveQuantityTarget:original.PositiveQuantityTarget,
            allowDeletionFinancialMetadata:original.AllowDeletionFinancialMetadata,allowDeletionChildStage:original.AllowDeletionChildStage,
            captureSpecialEmptyHeader:specialEmpty,capturePayableTag:original.PayableAct is not null,privatePayableOwners:original.PayableLegal is not null ? original.PrivatePayableOwners : null,
            payableSystems:original.PayableSystems,
            capturePayableHierarchy:original.PayableHierarchy is not null,payablePositionSystems:original.PayablePositionSystems,
            requireDeletionHierarchy:action==Action.Delete || IsCloneUndo,
            deletionDependencyTarget:IsCloneUndo ? cloneId : action==Action.Delete ? positionId : null);
        var formulaAfter=formulaDeletion?.VerifyAfter(conn,tx,h);
        var samePositions=IsCloneUndo ? SameNativeSequence(after.Positions,cloneSource!.original.Positions,SameNative) :
            action==Action.Move || clone
            ? SameNativeSequence(after.Positions.Where(p=>!clone || p.Id!=id),current.Positions.Select(p=>
                clone && p.Id==positionId?p with {Qty=p.RemainingQty}:
                order!.TryGetValue(p.Id,out var n)?p with {Order=n}:p),SameNative)
            : SameNativeSequence(after.Positions.Where(p=>p.Id!=id),current.Positions.Where(p=>p.Id!=id)
                .Select(p=>formulaDeletion is null?p:formulaDeletion.ExpectedPosition(p)).OfType<Position>(),SameNative);
        var sameLines=IsCloneUndo ? SameNativeSequence(after.Lines,cloneSource!.original.Lines,SameNative) :
            action==Action.Move ? SameNativeSequence(after.Lines,current.Lines,SameNative)
            : SameNativeSequence(after.Lines.Where(l=>l.PositionId!=id),current.Lines
                .Where(l=>l.PositionId!=positionId && l.PositionId!=id)
                .Select(l=>formulaDeletion is null?l:formulaDeletion.ExpectedLine(l)).OfType<Line>(),SameNative);
        if(original.PayableAct is not null && (HasUnprovedPayableFormula(after) ||
            !AgreeOnAutomaticShares(after.Lines,after.AllocationOwners,after.AllocationSystems,original.PayableAct,null,h.Identity.SmrMode=="pos") ||
            original.PayableLegal is { } priorLegal && !priorLegal.MatchesAfter(after.PayableLegal,original.PayableAct,PayableAfter!)) ||
            current.AllocationOwners is { } beforeOwners && (after.AllocationOwners is null ||
                !beforeOwners.Where(p=>p.PositionId!=positionId).SequenceEqual(after.AllocationOwners)) ||
            after.PayableTag!=current.PayableTag || !after.Header.Identity.SameNative(h.Identity) || !after.Header.Value.Equals(h.Value) ||
            after.SpecialRequisites!=current.SpecialRequisites ||
            specialEmpty && !SameSpecialEmptyHeader(current.Header,after.Header,original.PayableAct is not null) ||
            after.Header.ExtraFinancialStorageDigest!=current.Header.ExtraFinancialStorageDigest ||
            after.SystemDigest!=current.SystemDigest || !SameFloat(after.Transport,current.Transport) || !SameFloat(after.Smr,expectedSmr) ||
            !samePositions || !sameLines || !SameNativeSequence(after.PeerLines,current.PeerLines,SameNative) ||
            after.ProtectedDeletion!=current.ProtectedDeletion ||
            after.DeletionHierarchyDigest!=current.DeletionHierarchyDigest ||
            IsCloneUndo && after.Digest!=cloneSource!.original.Digest)
            throw new InvalidDataException("Изменены посторонние строки или финансовые реквизиты КС.");
        var saved=after.Positions.SingleOrDefault(p=>p.Id==id);
        var line=after.Lines.SingleOrDefault(l=>l.PositionId==id);
        if(action==Action.Delete)
        {
            var expected=shared || retainProtected ? current.Positions.Single(p=>p.Id==positionId) : null;
            if(expected is not null) expected=expected with {Qty=expected.RemainingQty};
            if(!SameNative(saved,expected) || line is not null) throw new InvalidDataException("Удаление доппозиции не подтверждено.");
        }
        else if(action==Action.Add)
        {
            if(saved is null || line is null || !saved.Extra || !saved.Root || saved.Unsafe || !saved.CanonicalNew ||
                saved.Name!=name || saved.Unit!=unit || !SameFloat(saved.Qty,qty) || !SameFloat(saved.Price,price) ||
                saved.Order!=current.Positions.Select(p=>p.Order).DefaultIfEmpty(-1).Max()+1 ||
                !SameFloat(line.Qty,qty) || !SameFloat(line.Price,price) || !SameFloat(line.WorkPrice,0d) || line.Formula.Length!=0)
                throw new InvalidDataException("Новая доппозиция не соответствует подтверждению.");
        }
        else if(action==Action.Edit)
        {
            var old=current.Positions.Single(p=>p.Id==positionId);
            var oldLine=current.Lines.Single(l=>l.PositionId==positionId);
            // Legacy copy-on-write intentionally clears the source's display
            // number. Other metadata is copied exactly. Recompute the native
            // canonical marker when that number was its sole non-default.
            var expected=clone ? old with {Id=id,Order=checked(old.Order+1),Name=name,Unit=unit,Price=price,
                Qty=oldLine.Qty,Shared=false,RemainingQty=0d,Number="",CanonicalNew=old.CanonicalClone,
                Unsafe=false,RetainOnDelete=false} :
                shared ? old : old with {Name=name,Unit=unit,Price=price};
            RequireEditedPostimage(saved,expected,line,oldLine with {PositionId=id,Price=linePrice});
        }
        else if(action==Action.Quantity)
        {
            var old=current.Positions.Single(p=>p.Id==positionId);
            var oldLine=current.Lines.Single(l=>l.PositionId==positionId);
            if(!SameNative(saved,old with {Qty=expectedPositionQty}) || !SameNative(line,oldLine with {Qty=qty,Formula=quantityFormula}))
                throw new InvalidDataException("Объём доппозиции не подтверждён.");
        }
        var savedOrders=order is not null?after.Positions.Where(p=>order.ContainsKey(p.Id))
            .ToDictionary(p=>p.Id,p=>p.Order):null;
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,
            c.Target.Field switch
            {
                "extra_create" or "extra_clone"=>SqlWriteValue.From(intent.OperationId.ToString("N")),
                "extra_name"=>SqlWriteValue.From(saved!.Name),
                "extra_unit"=>SqlWriteValue.From(saved!.Unit),
                "extra_qty"=>SqlWriteValue.From(saved!.Qty),
                "extra_price"=>SqlWriteValue.From(saved!.Price),
                "extra_number"=>SqlWriteValue.From(saved!.Number),
                "extra_exists" or "line_exists"=>SqlWriteValue.From(c.Target.Entity==SqlWriteEntity.ActLine
                    ? after.Lines.Any(l=>l.Id==c.Target.Id)
                    : after.Positions.Any(p=>p.Id==c.Target.Id) || formulaAfter?.Positions.Any(p=>p.Id==c.Target.Id)==true),
                "qty"=>SqlWriteValue.From(c.Target.Entity==SqlWriteEntity.ActLine
                    ? after.Lines.Single(l=>l.Id==c.Target.Id).Qty
                    : (formulaAfter?.Positions.SingleOrDefault(p=>p.Id==c.Target.Id) ??
                       after.Positions.Single(p=>p.Id==c.Target.Id)).Qty),
                "qty_formula"=>SqlWriteValue.From(after.Lines.Single(l=>l.Id==c.Target.Id).Formula),
                "position_id" when IsCloneUndo=>SqlWriteValue.From(after.Lines.Single(l=>l.Id==c.Target.Id).PositionId),
                "order"=>SqlWriteValue.From(savedOrders![c.Target.Id]),
                "name"=>SqlWriteValue.From(saved!.Name),
                "unit"=>SqlWriteValue.From(saved!.Unit),
                "price"=>SqlWriteValue.From(c.Target.Entity==SqlWriteEntity.ActLine?line!.Price:saved!.Price),
                "smr_amount"=>SqlWriteValue.From(after.Smr),
                _=>throw new InvalidDataException("Unexpected extra receipt target.")
            }))) { GeneratedIdentity=cloneIdentity };
        if(clone) confirmedClone=new(id,cloneIdentity?.ToArray());
        confirmedReadback=after;
        return receipt;
    }

    internal static void RequireEditedPostimage(Position? saved,Position expected,Line? line,Line expectedLine)
    {
        if(!SameNative(saved,expected) || !SameNative(line,expectedLine))
            throw new InvalidDataException("Изменение доппозиции не подтверждено.");
    }

    internal SqlActExtraCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var after=confirmedReadback??throw new InvalidOperationException("Нет собственного подтверждённого оригинала.");
        if(SupportsStructuralHistory)
        {
            // A generated-id marker is not a native scalar to swap. Bind the
            // inverse to the confirmed own receipt and transaction postimage.
            var confirmed=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
            if(operation==Intent.OperationId) throw new ArgumentException("Нужен новый ID операции.");
            if(clone)
                return new(FixtureNonce,after,Action.UndoClone,positionId,"","",0m,0m,operation,owner,
                    reverseClone:this,reverseCloneIdentity:
                        BindConfirmedCloneIdentity(confirmedClone?.Identity,confirmed.GeneratedIdentity));
            var forward=cloneSource!;
            var redo=new SqlActExtraCommand(FixtureNonce,after,Action.Edit,positionId,forward.name,forward.unit,
                0m,forward.requestedPrice,operation,owner,preservePrice:forward.preservePrice);
            if(!redo.clone) throw new InvalidOperationException("Исходный маршрут копирования не восстановлен.");
            return redo;
        }
        var inverse=SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind);
        SqlActExtraCommand command;
        if(action==Action.Edit && !clone)
        {
            var p=RequirePosition(original,positionId,allowProtectedLinks:true);
            var oldLinePrice=original.Lines.Single(l=>l.PositionId==positionId).Price;
            var oldPrice=shared ? oldLinePrice : p.Price;
            command=new(FixtureNonce,after,Action.Edit,positionId,p.Name,p.Unit,0m,0m,operation,owner,
                nativeInverse:(oldPrice,shared?null:oldLinePrice));
        }
        else if(action==Action.Move)
        {
            var old=original.Positions.Where(p=>order!.ContainsKey(p.Id)).ToDictionary(p=>p.Id,p=>p.Order);
            command=new(FixtureNonce,after,Action.Move,positionId,"","",0m,0m,operation,owner,inverseOrder:old);
        }
        else if(action==Action.Quantity)
        {
            var oldLine=original.Lines.Single(l=>l.PositionId==positionId);
            var nativeQty=SqlActQuantityCommand.NativeAmount(SqlWriteValue.From(oldLine.Qty));
            command=new(FixtureNonce,after,Action.Quantity,positionId,"","",nativeQty,0m,operation,owner,
                quantityFormula:oldLine.Formula,nativeInverseAggregate:original.Positions.Single(p=>p.Id==positionId).Qty);
        }
        else throw new InvalidOperationException("Создание и удаление доппозиции меняют ID; требуется отдельное восстановление.");
        if(!command.Intent.Changes.SequenceEqual(inverse.Changes))
            throw new InvalidOperationException("Точное обратное изменение доппозиции не подтверждено.");
        return command;
    }
}
