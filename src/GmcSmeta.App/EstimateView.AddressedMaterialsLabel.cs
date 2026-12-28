using System.IO;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One label proof from the shared parent reader. The mounted cost tab
    // owns its own native role, not the parent's unrelated display DTO.
    private static AddressedCostReadback? PrepareAddressedCostLabelRead(AddressedCostRead? captured,
        OwnFinancialRootLabelRead verified,IReadOnlySet<string> kinds,CancellationToken token,SqlConnection conn,SqlTransaction tx)
    {
        if(captured is not {} source || source.CrossTab || !source.Kinds.SetEquals(kinds) ||
            !ReferenceEquals(source.Readback.FinancialRootOriginal,source.Tab.Original) ||
            !ReferenceEquals(source.Readback.FinancialIdentitySource,verified.Source) ||
            !verified.Native.Operations.SetEquals(source.Readback.Writes.Select(w=>w.Receipt.OperationId)) ||
            verified.Native.Original.Identity!=source.Tab.Original.Identity ||
            verified.Sparse.Financial.Original.Identity!=source.Parent.Original.Identity ||
            !verified.Sparse.Financial.Cursor.IsCompletedContinuationOf(source.Parent.Cursor))return null;
        try
        {
            return source.Materials is not null || verified.Effects.Last.Count!=0?
                PrepareAddressedCostRead(source,verified.Sparse,kinds,token,conn:conn,tx:tx,mixed:verified):
                source.Summary is not null?PrepareAddressedSummaryLabelRead(source,verified,token,conn,tx):null;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or FormatException or ArgumentException or OverflowException)
        {return null;}
    }

    // Numeric-owner originals cannot be relabelled by the old note ctor.
    // Bind the new native operand already proved by the common receipt, but
    // preserve precisely the old typed role and raw value/formula evidence.
    private static SqlScopedNumericCell? AdvanceLabelNumber(SqlScopedNumericCell old,OwnFinancialRootLabelRead read)
    {
        var id=old.PositionId;
        if(!read.LabelIds.Contains(id) || !read.Source.Rows.TryGetValue(id,out var before) ||
            !read.Native.Identity.Rows.TryGetValue(id,out var terminal) ||
            !read.Operands.TryGetValue(id,out var operand))return null;
        var identity=operand.Plan.Identity;
        if(old.Identity.NumericOwner is {} owner)
        {
            if(owner!=read.Source.Owner)return null;
            identity=identity.WithNumericOwner(owner);
        }
        var field=SqlPositionNumericPolicy.Column(old.Field);
        var value=FinancialRootOperand(operand,field);
        var formula=SqlPositionNumericPolicy.HasFormula(old.Field)?
            SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,field):SqlWriteValue.From(null);
        if(value is null || !value.Equals(old.Value) || !formula.Equals(old.FormulaEvidence) ||
            !SqlPlainPositionRead.SameIdentityOwner(old.Identity,identity) ||
            !old.Identity.Name.Equals(before.Name) || !old.Identity.Unit.Equals(before.Unit) ||
            !old.Identity.CatalogId.Equals(before.Catalog) ||
            !identity.Name.Equals(terminal.Name) || !identity.Unit.Equals(terminal.Unit) ||
            !identity.CatalogId.Equals(terminal.Catalog))return null;
        return new(identity,old.Field,old.Value,old.FormulaEvidence){GroupMaterialPriceOnly=old.GroupMaterialPriceOnly};
    }

    private static SqlNoteWriteBaseline AdvanceLabelText(SqlNoteWriteBaseline cell,OwnFinancialRootLabelRead read)=>
        cell.WithConfirmedRootIdentity(read.Source.Rows[cell.PositionId],read.Native.Identity.Rows[cell.PositionId],
            companyFinancialRoot:cell.IsIndependentCompanyRootNote||cell.IsIndependentCompanyRootMaterialNote||cell.IsIndependentCompanyRootColor);

    private static IReadOnlyDictionary<TKey,T>? AdvanceLabelMap<TKey,T>(IReadOnlyDictionary<TKey,T>? values,
        IReadOnlySet<long> ids,Func<TKey,long> id,Func<T,T> rebase,CancellationToken token) where TKey:notnull
    {
        if(values is null)return null;
        Dictionary<TKey,T>? changed=null;
        foreach(var pair in values.Where(p=>ids.Contains(id(p.Key))))
        {
            token.ThrowIfCancellationRequested();
            (changed??=new(values))[pair.Key]=rebase(pair.Value);
        }
        return changed??values;
    }

    private static ScopedCells AdvanceLabelCells(ScopedCells old,OwnFinancialRootLabelRead read,CancellationToken token)=>
        old with {Numbers=AdvanceLabelMap(old.Numbers,read.LabelIds,k=>k.Id,
            x=>AdvanceLabelNumber(x,read)??throw new InvalidDataException("Stale numeric label witness"),token)!,
            Notes=AdvanceLabelMap(old.Notes,read.LabelIds,k=>k,x=>AdvanceLabelText(x,read),token)!,
            AdditionalText=AdvanceLabelMap(old.AdditionalText,read.LabelIds,k=>k.Id,x=>AdvanceLabelText(x,read),token)!};

    // Neither a price nor a label receipt creates a procurement row. Keep
    // an existing exact absence role instead of forcing the entire cost tab
    // to reload merely because it also supports first supplier assignment.
    private static bool MatchesMaterialsSupplierAbsence(SqlMaterialSupplierAbsence absence,SqlSectionIdentity owner,
        SqlNoteWriteBaseline identity)=>absence.PositionId==identity.PositionId && absence.ContractId==owner.ContractId &&
        absence.ContractId==identity.ContractId && absence.ProtocolEpoch==owner.ProtocolEpoch &&
        absence.ProtocolEpoch==identity.ProtocolEpoch && absence.SystemId==identity.SystemId &&
        absence.ObjectId==owner.ObjectId && absence.ObjectId==identity.ObjectId && absence.ParentId is null &&
        identity.ParentId is null && !absence.Locked && !owner.Locked &&
        absence.Name==(identity.Name.Value as string??"") && absence.Unit==(identity.Unit.Value as string??"") &&
        (absence.OrdinaryRootForm is null || absence.OrdinaryRootForm==owner.Form) &&
        (absence.MaterialCompanyId is null || absence.MaterialCompanyId==owner.CompanyId) &&
        (absence.CompanyCatalog is null || absence.CompanyCatalog.Equals(identity.CatalogId));

    // Shared pure/mixed Materials publication has already applied all display
    // deltas in one pass and advanced the actual native graph. Only relabel
    // the retained sidecars on label roots; numeric roots keep their own ACK.
    private static ScopedMaterialsSnapshot? AdvanceMaterialsLabelSidecars(AddressedCostRead source,
        ScopedMaterialsSnapshot snapshot,OwnFinancialRootLabelRead verified,IReadOnlyDictionary<long,CostMaterialsPosition> applied,
        CancellationToken token,SqlConnection conn,SqlTransaction tx)
    {
        var old=source.Materials!.Original;
        var cursor=snapshot.Cursor;
        var ids=verified.LabelIds;
        var projected=snapshot.Data;
        if(old.Markup is null || snapshot.Markup is not {} markup || source.Tab.FinancialRoots is not {} roots ||
            snapshot.Financial is not {} financial || !ids.SetEquals(applied.Keys))return null;
        if(source.Tab.DerivedMaterialsGraph is {} derived)
        {
            if(!derived.Matches(source.Parent,source.Parent.Cursor,source.Tab,source.Kinds,source.Kinds))return null;
            financial=financial with {DerivedMaterialsGraph=new(derived.Parent with
            {Original=verified.Sparse.Financial.Original,Cursor=cursor},financial.Original,cursor)};
        }
        foreach(var id in ids)
        {
            if(!old.Markup.Originals.TryGetValue(id,out var prior) ||
                !ReferenceEquals(prior,roots.Operands.GetValueOrDefault(id)) ||
                !verified.Native.Roots.Operands.TryGetValue(id,out var now) ||
                !ReferenceEquals(markup.Originals.GetValueOrDefault(id),now))return null;
        }
        // The markup selection fingerprint includes raw labels. Recompute it
        // from the already advanced immutable graph, never a second SQL scan.
        var coordinates=new List<SqlMaterialMarkupOriginal.RootCoordinate>(markup.FullRootMembership.Count);
        foreach(var id in markup.FullRootMembership)
        {
            token.ThrowIfCancellationRequested();
            var graph=financial.Original.Graph.Cells;
            if(!graph.TryGetValue(new(SqlWriteEntity.Position,id,"system_id"),out var system) || system.Value is not long sy ||
                !graph.TryGetValue(new(SqlWriteEntity.Position,id,"name"),out var name) ||
                !graph.TryGetValue(new(SqlWriteEntity.Position,id,"unit"),out var unit))return null;
            coordinates.Add(new(id,sy,name.Value as string,unit.Value as string));
        }
        if(!SqlMaterialMarkupOriginal.Membership(coordinates,out var digest).SequenceEqual(markup.FullRootMembership))return null;

        SqlProcurementFieldOriginal RebaseProcurement(SqlProcurementFieldOriginal x)
        {
            var id=x.PositionId;var operand=verified.Operands[id];var p=applied[id];
            if(x.ProcurementId!=operand.ProcurementId || x.ContractId!=source.Tab.Original.Identity.ContractId ||
                x.ProtocolEpoch!=cursor.ProtocolEpoch || x.NativeParentId is not null || x.DocumentLocked ||
                x.Field==SqlProcurementField.FactCost && !x.Value.Equals(operand.Fact) ||
                x.Field==SqlProcurementField.Supplier && (p.NativeCostValues?.SupplierId!=(x.Value.Value as long?) ||
                    p.Supplier!=(x.SupplierName??"")))throw new InvalidDataException("Stale procurement label witness");
            return x.WithConfirmedRootIdentity(verified.Source.Rows[id],verified.Native.Identity.Rows[id]);
        }
        SqlScopedNumericCell RebaseNumber(SqlScopedNumericCell x)=>AdvanceLabelNumber(x,verified)??
            throw new InvalidDataException("Stale numeric label witness");
        IReadOnlyDictionary<TKey,T>? Advance<TKey,T>(IReadOnlyDictionary<TKey,T>? values,Func<TKey,long> id,Func<T,T> rebase) where TKey:notnull=>
            AdvanceLabelMap(values,ids,id,rebase,token);
        var supplier=snapshot.Suppliers;
        if(supplier is not null)
        {
            var invoice=supplier.InvoiceFact;
            SqlMaterialSupplierAbsence RebaseAbsence(SqlMaterialSupplierAbsence x)
            {
                var terminal=verified.Native.Identity.Rows[x.PositionId];
                if(verified.Operands[x.PositionId].ProcurementId is not null ||
                    !roots.Operands.TryGetValue(x.PositionId,out var prior) || prior.ProcurementId is not null ||
                    !MatchesMaterialsSupplierAbsence(x,source.Tab.Original.Identity,prior.Plan.Identity))
                    throw new InvalidDataException("Stale supplier absence label witness");
                return x with {Name=terminal.Name.Value as string??"",Unit=terminal.Unit.Value as string??"",
                    CompanyCatalog=x.CompanyCatalog is null?null:terminal.Catalog};
            }
            supplier=supplier with {Cursor=cursor,Originals=Advance(supplier.Originals,k=>k,RebaseProcurement)!,
                Absent=Advance(supplier.Absent,k=>k,RebaseAbsence)!,InvoiceFact=invoice is null?null:invoice with
                {Cursor=cursor,Originals=Advance(invoice.Originals,k=>k,RebaseProcurement)!,
                    MarkupSales=Advance(invoice.MarkupSales,k=>k,RebaseNumber),MarkupPlans=Advance(invoice.MarkupPlans,k=>k,RebaseNumber)}};
        }
        // A label can merge formerly separate price groups. Retain proven
        // peers, update changed native cells and capture only missing roles
        // of the affected new groups using the existing group-price route.
        var groupNumbers=new Dictionary<(long,string),SqlScopedNumericCell>(
            Advance(financial.GroupPrices,k=>k.Item1,RebaseNumber)??new Dictionary<(long,string),SqlScopedNumericCell>());
        var keys=ids.Select(id=>MaterialsMerge.IdentityKey(verified.Native.Identity.Rows[id].Name.Value as string??"",
            verified.Native.Identity.Rows[id].Unit.Value as string??"")).ToHashSet();
        var grouped=projected.Positions.Where(p=>p is {ParentId:null,Work:false,IsAreaSummary:false} && keys.Contains(MaterialsMerge.IdentityKey(p.Name,p.Unit)))
            .GroupBy(p=>MaterialsMerge.IdentityKey(p.Name,p.Unit)).Where(g=>g.Count()>1).SelectMany(g=>g);
        AppendGroupMaterialPrices(conn,tx,verified.Source.Nonce,grouped.Select(p=>new GroupPriceSource(p.Id,p.SystemId,p.Name,p.Unit,
            p.Fact.HasValue,true,p.NativeProcurementId,p.NativeSaleValues,p.NativeCostValues)),financial,groupNumbers,false,token);
        financial=financial with {GroupPrices=groupNumbers};
        return snapshot with {Suppliers=supplier,Financial=financial,Markup=markup with {SelectionDigest=digest},
            Palette=snapshot.Palette is {} palette?palette with {Originals=Advance(palette.Originals,k=>k,x=>AdvanceLabelText(x,verified))!}:null};
    }
}
