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
            return source.Materials is not null?PrepareAddressedMaterialsLabelRead(source,verified,token,conn,tx):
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
        if(!read.Source.Rows.TryGetValue(id,out var before) ||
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

    private static AddressedCostReadback? PrepareAddressedMaterialsLabelRead(AddressedCostRead source,
        OwnFinancialRootLabelRead verified,CancellationToken token,SqlConnection conn,SqlTransaction tx)
    {
        var material=source.Materials!;
        var old=material.Original;
        var cursor=verified.Sparse.Financial.Cursor;
        var ids=verified.Operands.Keys.ToHashSet();
        if(old.Markup is not {} markup || source.Tab.FinancialRoots is not {} roots ||
            ids.Count!=source.Readback.Writes.Length || old.PlanLeaf is {} leaf &&
                (ids.Contains(leaf.Leaf.Id)||ids.Contains(leaf.Parent.Id)))return null;
        var applied=new Dictionary<long,CostMaterialsPosition>();
        var projected=MaterialsProjection.PreviewRows(old.Data,ids,p=>
        {
            token.ThrowIfCancellationRequested();
            var next=p.ConfirmLabelReadback(verified.Source.Rows[p.Id],verified.Native.Identity.Rows[p.Id],verified.Operands[p.Id]) ??
                throw new InvalidDataException("Stale Materials label row");
            applied.Add(p.Id,p);
            return next;
        });
        if(!ids.SetEquals(applied.Keys))return null;
        var financial=source.Tab with {Cursor=cursor,Original=verified.Native.Original,FinancialRoots=verified.Native.Roots,DerivedMaterialsGraph=null};
        if(source.Tab.DerivedMaterialsGraph is {} derived)
        {
            if(!derived.Matches(source.Parent,source.Parent.Cursor,source.Tab,source.Kinds,source.Kinds))return null;
            financial=financial with {DerivedMaterialsGraph=new(derived.Parent with
            {Original=verified.Sparse.Financial.Original,Cursor=cursor},financial.Original,cursor)};
        }
        var operands=new Dictionary<long,SqlMaterialMarkupOriginal>(markup.Originals);
        foreach(var id in ids)
        {
            if(!ReferenceEquals(operands.GetValueOrDefault(id),roots.Operands.GetValueOrDefault(id)) ||
                !verified.Native.Roots.Operands.TryGetValue(id,out var now))return null;
            operands[id]=now;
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

        SqlNoteWriteBaseline RebaseText(SqlNoteWriteBaseline x)=>
            x.WithConfirmedRootIdentity(verified.Source.Rows[x.PositionId],verified.Native.Identity.Rows[x.PositionId],
                companyFinancialRoot:x.IsIndependentCompanyRootNote||x.IsIndependentCompanyRootMaterialNote||x.IsIndependentCompanyRootColor);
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
        IReadOnlyDictionary<TKey,T>? Advance<TKey,T>(IReadOnlyDictionary<TKey,T>? values,Func<TKey,long> id,Func<T,T> rebase) where TKey:notnull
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
        var cells=old.Cells is {} c?c with {Numbers=Advance(c.Numbers,k=>k.Id,RebaseNumber)!,
            Notes=Advance(c.Notes,k=>k,RebaseText)!,AdditionalText=Advance(c.AdditionalText,k=>k.Id,RebaseText)!}:null;
        var supplier=old.Suppliers;
        if(supplier is not null)
        {
            var invoice=supplier.InvoiceFact;
            SqlMaterialSupplierAbsence RebaseAbsence(SqlMaterialSupplierAbsence x)
            {
                var before=verified.Source.Rows[x.PositionId];var terminal=verified.Native.Identity.Rows[x.PositionId];
                if(verified.Operands[x.PositionId].ProcurementId is not null || x.ContractId!=source.Tab.Original.Identity.ContractId ||
                    x.ProtocolEpoch!=cursor.ProtocolEpoch || x.SystemId!=before.System || x.ObjectId!=source.Tab.Original.Identity.ObjectId ||
                    x.ParentId is not null || x.Locked || x.Name!=(before.Name.Value as string??"") || x.Unit!=(before.Unit.Value as string??"") ||
                    x.CompanyCatalog is {} catalog && !catalog.Equals(before.Catalog))throw new InvalidDataException("Stale supplier absence label witness");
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
        OrdinarySalePublication<CostMaterialsPosition>? sales=null;
        if(old.OrdinarySales is {} previous)
            sales=new(projected,cursor,old.Data.Positions.Select((p,i)=>(p,i)).Where(x=>previous.For(old.Data,old.Cursor,x.p) is not null)
                .Select(x=>(projected.Positions[x.i],previous.For(old.Data,old.Cursor,x.p)!)));
        var snapshot=old with {Cursor=cursor,Data=projected,Cells=cells,Suppliers=supplier,Financial=financial,
            Markup=markup with {Cursor=cursor,Originals=operands,SelectionDigest=digest},
            Palette=old.Palette is {} palette?palette with {Cursor=cursor,Originals=Advance(palette.Originals,k=>k,RebaseText)!}:null,
            OrdinarySales=sales};
        var prepared=PrepareMaterialsProjection(projected,material.Options,token,previousCounts:material.Counts);
        return new(source,verified.Sparse.Financial,Materials:snapshot,MaterialsProjection:prepared);
    }
}
