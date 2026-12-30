using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerLetters
{
    // Physical storage belongs to the archive, not SQL. The app supplies its
    // held verified read lease, never an arbitrary path or unverified payload.
    internal interface IDraftFileAppendEvidence : IDisposable
    {
        LetterAttachment File {get;}
        long Bytes {get;}
        string RootDigest {get;}
        void RequireCurrent(LetterAttachment expected);
    }

    // Separate opt-in: ordinary metadata edit admission never implies a
    // physical membership write. Installed owner/PK/FK/child indexes are also
    // required by ReadDraftImage, in the same native snapshot.
    internal static readonly string DraftFileAppendKindSql=$"""
        EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
          AND DATALENGTH(kind)=DATALENGTH(N'{DraftCommand.FileAppendFixtureKind}')
          AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),N'{DraftCommand.FileAppendFixtureKind}'))

        """+" AND ("+DraftFileAppendBaseKindSql+")";

    private static string DraftFileAppendBaseKindSql=>$"""
        EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
          AND DATALENGTH(kind)=DATALENGTH(N'{DraftCommand.FixtureKind}')
          AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),N'{DraftCommand.FixtureKind}'))
        """;

    internal static bool ReviewedDraftFileAppendPrerequisites(SqlConnection conn,SqlTransaction tx)
    {
        using var probe=new SqlCommand("SELECT CASE WHEN ("+DraftFileAppendBaseKindSql+") AND ("+DraftFileMetadataShapeSql+") AND ("+
            DraftFileOrderShapeSql+") AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND contract_version=2) THEN 1 ELSE 0 END;",conn,tx);
        return Equals(probe.ExecuteScalar(),1)&&SqlLetterOwnerRanges.ReadStatus(conn,tx).Ready;
    }

    internal sealed class DraftFileAppendDelta
    {
        internal const long MaxPdfBytes=32*1024*1024;
        private readonly IDraftFileAppendEvidence evidence;
        private readonly string rawFile;
        internal LetterAttachment File()=>JsonSerializer.Deserialize<LetterAttachment>(rawFile,LettersRules.Json)??throw Changed();
        internal void Release()=>evidence.Dispose();
        internal Guid Id{get;}
        internal long Bytes{get;}
        internal string RootDigest{get;}
        internal int Position{get;}
        internal string Digest=>Hash(rawFile);

        internal DraftFileAppendDelta(DraftBasis before,IDraftFileAppendEvidence evidence)
        {
            if(!before.FileAppendReady || !before.FileMetadataReady || !before.FileOrderReady)throw Changed();
            this.evidence=evidence;
            var old=before.Document();var file=evidence.File;
            if(file.Id==Guid.Empty || file.Kind!="Приложение" || !file.Included || file.Pages<=0 ||
                file.Title is not {Length:>0 and <=255} || string.IsNullOrWhiteSpace(file.Title) ||
                file.Path!=$"files/{file.Id:N}.pdf" || file.Sha256 is not {Length:64} ||
                !file.Sha256.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
                old.Files.Count>=1000 || old.Files.Any(f=>f.Id==file.Id || f.Path==file.Path ||
                    f.Sha256.Equals(file.Sha256,StringComparison.OrdinalIgnoreCase)))throw Changed();
            rawFile=JsonSerializer.Serialize(file,LettersRules.Json);Id=file.Id;Position=old.Files.Count;
            Bytes=evidence.Bytes;RootDigest=evidence.RootDigest;
            if(Bytes is <=0 or >MaxPdfBytes || RootDigest is not {Length:64} || !RootDigest.All(Uri.IsHexDigit))throw Changed();
            RequirePhysical();
        }

        internal void RequirePhysical()
        {
            if(evidence.Bytes!=Bytes || evidence.RootDigest!=RootDigest ||
                JsonSerializer.Serialize(evidence.File,LettersRules.Json)!=rawFile)throw Changed();
            evidence.RequireCurrent(File());
        }

        internal string AppendRaw(DraftBasis before)
        {
            var d=before.Document();if(d.Files.Count!=Position)throw Changed();
            d.Files.Add(File());LettersRules.Validate(d);return JsonSerializer.Serialize(d,LettersRules.Json);
        }

        // A globally unique GUID is absent under its exact native PK range.
        // ReadDraftImage already guards the addressed root/child membership
        // and every existing child, signed state and append-only history.
        internal void RequireAbsent(SqlConnection conn,SqlTransaction tx)
        {
            using var cmd=new SqlCommand("""
                SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.gmc_letter_files WITH(UPDLOCK,HOLDLOCK,FORCESEEK)
                    WHERE id=@file) THEN 1 ELSE 0 END;
                """,conn,tx);
            cmd.Parameters.Add("@file",SqlDbType.UniqueIdentifier).Value=Id;
            if(!Equals(cmd.ExecuteScalar(),1))throw Changed();
            RequirePhysical();
        }

        internal void Apply(SqlConnection conn,SqlTransaction tx,Guid letter)
        {
            RequirePhysical();
            using var cmd=InsertLetterFile(conn,tx,letter,File(),Position);
            if(SqlDmlCount.Execute(cmd)!=1)throw Changed();
        }
    }
}
