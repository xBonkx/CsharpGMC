using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlActExtraCommand
{
    // One reviewed legal scope and the existing byte-exact peer/owner graph.
    // The target's own native lines, requisites and charges remain in Original.
    internal sealed class PayableLegalProof(SqlServerKsContractScope.Scope scope,
        SqlActChargeCommand.LinkedInitialNativeGraph peers,long actId)
    {
        private SqlServerActs.ActInfo Selected => scope.Acts.Single(a=>a.Id==actId);
        internal string Digest => SqlActSignatureCommand.Digest(new {
            scope.SelectedDocumentId,scope.LegalAgreementId,scope.AgreementNumber,scope.Documents,scope.Acts,scope.Storage,
            Opening=scope.Storage?.Opening,OptionalDeductions=scope.Storage?.OptionalDeductions,peers});
        internal bool Matches(PayableLegalProof? current) => current is not null &&
            peers==current.NativePeers && SqlServerKsContractScope.MatchesGroupWrite(scope,current.Scope);
        private SqlActChargeCommand.LinkedInitialNativeGraph NativePeers=>peers;
        private SqlServerKsContractScope.Scope Scope=>scope;

        internal SqlServerActs.ActInfo Basis => Selected with
        { SourceName="",ExplicitKs3Group=null,ExplicitKs3Date=null,Ks3OrderGroup=null,Ks3OrderIndex=null };
        internal bool MatchesBasis(SqlServerActs.ActInfo act) => act==Basis;

        internal static SqlServerActs.ActInfo FinancialPostimage(SqlServerActs.ActInfo act,int count,
            KsFinancialPolicy.Amounts amounts) => act with
        { Lines=count,Materials=amounts.Materials,Smr=amounts.Smr,Vat=amounts.Vat,Ks3Net=amounts.Ks3Net,Total=amounts.Gross };

        private SqlServerKsContractScope.Scope Project(SqlServerActs.ActInfo projected) => scope with
        {
            Acts=scope.Acts.Select(a=>a.Id!=actId ? a : a with
            { Lines=projected.Lines,Materials=projected.Materials,Smr=projected.Smr,Vat=projected.Vat,
                Ks3Net=projected.Ks3Net,Total=projected.Total }).ToArray()
        };

        internal bool CanProject(SqlServerActs.ActInfo act,long removedPosition,KsFinancialPolicy.Amounts amounts) =>
            removedPosition>0 && CanProject(act,FinancialPostimage(act,act.Lines-1,amounts));

        internal bool CanProject(SqlServerActs.ActInfo act,SqlServerActs.ActInfo projected)
        {
            if(!MatchesBasis(act) || act.Signed || act.Lines<1 || projected.Lines<0 || projected.Id!=act.Id) return false;
            if(!scope.Acts.Any(a=>a.Signed)) return true;
            // Never mutate a partly signed KS-3 group. Prior signed groups
            // retain the established cumulative amounts/order and native acts.
            if(KsWorkspaceProjection.Build(scope.Acts).Single(g=>g.Acts.Any(a=>a.Id==actId)).Acts.Any(a=>a.Signed)) return false;
            try
            {
                KsExplicitGroups.RequireSignedHistoryUnchanged(scope,Project(projected));
                return true;
            }
            catch(InvalidOperationException) { return false; }
        }

        internal bool MatchesAfter(PayableLegalProof? current,SqlServerActs.ActInfo act,KsFinancialPolicy.Amounts amounts) =>
            MatchesAfter(current,act,FinancialPostimage(act,act.Lines-1,amounts));

        internal bool MatchesAfter(PayableLegalProof? current,SqlServerActs.ActInfo act,SqlServerActs.ActInfo projected) =>
            current is not null && MatchesBasis(act) && peers==current.NativePeers &&
            SqlServerKsContractScope.MatchesGroupWrite(Project(projected),current.Scope);
    }

    internal static PayableLegalProof ReadPayableLegal(SqlConnection conn,SqlTransaction tx,
        SqlActChargeOriginal header,CancellationToken token,SqlKsReadModel? readModel)
    {
        var identity=header.Identity;
        var legal=SqlServerKsContractScope.Read(conn,identity.ContractId,32,token,tx,requireOverview:true,readModel:readModel);
        if(legal.Storage is null || legal.LegalAgreementId!=identity.AgreementId ||
            legal.AgreementNumber!=(identity.BaseNumber??identity.DocumentNumber).Trim() ||
            legal.Acts.Count(a=>a.Id==header.ActId && a.ContractId==identity.ContractId && !a.Signed)!=1)
            throw new SqlWriteDependencyException("Принадлежность КС-2 к составу КС-3 изменилась.");
        return new(legal,SqlActChargeCommand.ReadLegalNativeGraph(conn,tx,legal,header.ActId,token),header.ActId);
    }
}
