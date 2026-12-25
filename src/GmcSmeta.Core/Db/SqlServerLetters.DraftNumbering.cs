using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerLetters
{
    // Do not infer native uniqueness from the old installer index name.
    // The names, actual persisted expressions and the exact filtered unique
    // two-column key are all part of the authority for date/number changes.
    // Metadata comparison is binary and syntactically exact: even
    // whitespace or case inside another quoted identifier must not
    // make an unrelated computed column appear to be one we own.
    private static string ExactNumberingDefinition(string expression)=>
        $"({expression} COLLATE Latin1_General_100_BIN2)";

    internal static readonly string DraftNumberingShapeSql=$$"""
        EXISTS(SELECT 1 FROM sys.indexes i
          WHERE i.object_id=OBJECT_ID(N'dbo.gmc_letters',N'U')
            AND i.name=N'UX_gmc_letters_year_number' AND i.type=2 AND i.is_unique=1
            AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.ignore_dup_key=0
            AND i.allow_row_locks=1 AND i.has_filter=1
            AND {{ExactNumberingDefinition("i.filter_definition")}} IN
              (N'([outgoing_number]<>N'+NCHAR(39)+NCHAR(39)+N')',N'[outgoing_number]<>N'+NCHAR(39)+NCHAR(39),
               N'([outgoing_number]<>n'+NCHAR(39)+NCHAR(39)+N')',N'[outgoing_number]<>n'+NCHAR(39)+NCHAR(39),
               N'([outgoing_number] <> N'+NCHAR(39)+NCHAR(39)+N')')
            AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id=i.object_id
                 AND k.index_id=i.index_id AND k.key_ordinal>0)=2
            AND NOT EXISTS(SELECT 1 FROM (VALUES(1,N'letter_year'),(2,N'normalized_number')) wanted(ord,col)
                WHERE NOT EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c
                  ON c.object_id=k.object_id AND c.column_id=k.column_id
                  WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=wanted.ord
                    AND c.name=wanted.col)))
        AND NOT EXISTS(SELECT 1 FROM
          (VALUES(N'letter_date',N'date',3,0),(N'outgoing_number',N'nvarchar',256,0),
                 (N'letter_year',N'int',4,1),(N'normalized_number',N'nvarchar',256,1)) wanted(col,typ,len,computed)
          WHERE NOT EXISTS(SELECT 1 FROM sys.columns c
            WHERE c.object_id=OBJECT_ID(N'dbo.gmc_letters',N'U') AND c.name=wanted.col
              AND c.system_type_id=TYPE_ID(wanted.typ) AND c.user_type_id=c.system_type_id AND c.max_length=wanted.len
              AND c.is_computed=wanted.computed
              AND (wanted.computed=1 OR c.is_nullable=0)
              AND (wanted.typ<>N'nvarchar' OR c.collation_name=CONVERT(sysname,DATABASEPROPERTYEX(DB_NAME(),'Collation')))))
        AND EXISTS(SELECT 1 FROM sys.computed_columns c WHERE c.object_id=OBJECT_ID(N'dbo.gmc_letters',N'U')
          AND c.name=N'letter_year' AND c.is_persisted=1 AND {{ExactNumberingDefinition("c.definition")}} IN
            (N'(datepart(year,[letter_date]))',N'datepart(year,[letter_date])',
             N'(datepart(year, [letter_date]))',N'(DATEPART(year,[letter_date]))',
             N'(DATEPART(year, [letter_date]))',N'DATEPART(year,[letter_date])'))
        AND EXISTS(SELECT 1 FROM sys.computed_columns c WHERE c.object_id=OBJECT_ID(N'dbo.gmc_letters',N'U')
          AND c.name=N'normalized_number' AND c.is_persisted=1 AND {{ExactNumberingDefinition("c.definition")}} IN
            (N'(upper(ltrim(rtrim([outgoing_number]))))',N'upper(ltrim(rtrim([outgoing_number])))',
             N'(UPPER(LTRIM(RTRIM([outgoing_number]))))',N'UPPER(LTRIM(RTRIM([outgoing_number])))'))
        """;

    internal static bool DraftNumberingChanged(LetterDocument before,LetterDocument after)=>
        before.Date!=after.Date || before.Number!=after.Number || before.NumberAuto!=after.NumberAuto;

    // Exact old SaveOnce allocation rule; changing just the auto flag is
    // not itself a request to change the number.
    internal static bool DraftNumberNeedsAllocation(LetterDocument before,LetterDocument after)=>
        after.NumberAuto && (before.Date!=after.Date || before.Number!=after.Number);

    internal static int[] DraftNumberingYears(LetterDocument before,LetterDocument after)=>
        new[]{LettersRules.ParseDate(before.Date).Year,LettersRules.ParseDate(after.Date).Year}.Distinct().Order().ToArray();

    // A snapshot suggestion is not a reservation. The actual draft adapter
    // repeats the same allocator under its old year and native range locks,
    // requiring the exact proposed value in the immutable write receipt.
    internal static Task<string> SuggestScopedDraftNumberAsync(string connection,DraftBasis basis,string date,CancellationToken token=default)
    {
        if(!basis.NumberingReady)throw Changed();
        var day=LettersRules.ParseDate(date);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,basis.Nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,basis.Cursor);
            var current=ReadDraftImage(conn,tx,basis.Nonce,cursor,basis.Key,ct);
            if(!basis.SameImage(current) || !current.NumberingReady)throw Changed();
            return Allocate(conn,tx,day,basis.Key.LetterId,nativeYearRange:true,token:ct);
        },token);
    }

    private static void RequireDraftNumberAvailable(SqlConnection conn,SqlTransaction tx,LetterDocument proposed)
    {
        // Blank numbers were intentionally excluded from the old uniqueness
        // rule. All nonblank numbers use the actual normalized SQL key.
        if(proposed.Number.Trim().Length==0)return;
        using var cmd=new SqlCommand("""
            SELECT TOP(1) id FROM dbo.gmc_letters WITH (UPDLOCK,HOLDLOCK,INDEX(UX_gmc_letters_year_number),FORCESEEK)
            WHERE letter_year=@year AND normalized_number=UPPER(LTRIM(RTRIM(@number)))
              AND outgoing_number<>N'' AND id<>@id;
            """,conn,tx);
        cmd.Parameters.Add("@year",SqlDbType.Int).Value=LettersRules.ParseDate(proposed.Date).Year;
        cmd.Parameters.Add("@number",SqlDbType.NVarChar,128).Value=proposed.Number.Trim();
        cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=proposed.Id;
        if(cmd.ExecuteScalar() is not null)throw new SqlWriteDependencyException("Выбранный исходящий номер уже используется.");
    }
}
