using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCompanyMetadataCommandTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid operation=Guid.NewGuid(),session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private const double NativeVat=19.125000000000004;
    private static SqlCompanyContactCommand.NativeRow Row(double? vat=NativeVat,object? order=null)=>
        SqlCompanyContactCommand.WithForm(42,"ООО  ",null," e-mail ",
            new(null,"ИНН ",SqlWriteValue.From(vat),"Юр.лицо ",null,"Иванов ",
                SqlWriteValue.From(order),SqlCompanyContactCommand.LogoDigest([])));
    private static SqlServerWorkspaceNavigation.CompanyEntry Editor(decimal vat=19.125m)=>
        new(42,"ООО  ","","ИНН ",""," e-mail ",vat,"Юр.лицо ","","Иванов ",0,0){ Logo=[] };
    private SqlCompanyContactCommand.Basis Source(SqlCompanyContactCommand.NativeRow row)=>new(nonce,floor,row);
    private SqlCompanyMetadataCommand? Command(SqlCompanyContactCommand.NativeRow row,SqlServerWorkspaceNavigation.CompanyEntry input)=>
        SqlCompanyMetadataCommand.FromEditor(Source(row),input,operation,session);

    [Fact]
    public void UnchangedDisplayKeepsNativeNullVatFloatBitsOrderAndTrailingSpaces()
    {
        var before=Row(order:9L);
        Assert.Null(Command(before,Editor())); // order is not edited by this form
        Assert.Null(Command(Row(vat:null),Editor(0m)));
        var edited=Assert.IsType<SqlCompanyMetadataCommand>(Command(before,Editor() with { Address="Новый адрес" }));
        Assert.Equal(before.Name,edited.Desired.Name);
        Assert.Equal("Новый адрес",edited.Desired.Form!.Address);
        Assert.Equal(before.Form!.Vat,edited.Desired.Form.Vat);
        Assert.Equal(NativeVat,Assert.IsType<double>(edited.Desired.Form.Vat.Value));
        Assert.Equal(9L,Assert.IsType<long>(edited.Desired.Form.Order.Value));
        Assert.Null(edited.Desired.Phone);
        Assert.Null(edited.Desired.Form.SignerPost);
        Assert.Equal(" e-mail ",edited.Desired.Email);
        Assert.Equal(before.Form.LogoDigest,edited.Desired.Form.LogoDigest);
        var nulls=Assert.IsType<SqlCompanyMetadataCommand>(Command(Row(vat:null),Editor(0m) with { LegalFull="Новый" }));
        Assert.Null(nulls.Desired.Form!.Vat.Value);
        Assert.Null(nulls.Desired.Form.Order.Value);
        Assert.Null(nulls.Desired.Form.Address);
        Assert.Equal("ООО  ",nulls.Desired.Name);
    }

    [Fact]
    public void CompleteEditorChangesOnlyIntendedMasterAndUsesSamePhysicalIdentity()
    {
        var before=Row();
        var input=Editor(22m) with { Name=" Новый ",Address="Адрес",InnKpp="ИНН2",Phone="телефон",
            Email="новый",LegalFull="Полное",SignerPost="Директор",SignerName="Петров",Logo=[9,8] };
        var command=Assert.IsType<SqlCompanyMetadataCommand>(Command(before,input));
        Assert.Equal("Новый",command.Desired.Name);
        Assert.Equal("Адрес",command.Desired.Form!.Address);
        Assert.Equal("ИНН2",command.Desired.Form.InnKpp);
        Assert.Equal("телефон",command.Desired.Phone);
        Assert.Equal("новый",command.Desired.Email);
        Assert.Equal(22d,command.Desired.Form.Vat.Value);
        Assert.Equal("Полное",command.Desired.Form.LegalFull);
        Assert.Equal("Директор",command.Desired.Form.SignerPost);
        Assert.Equal("Петров",command.Desired.Form.SignerName);
        Assert.Equal(SqlCompanyContactCommand.LogoDigest([9,8]),command.Desired.Form.LogoDigest);
        Assert.Null(command.Desired.Form.Order.Value);
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Company,42,"company_metadata"),change.Target);
        Assert.Equal(SqlCompanyContactCommand.FullDigest(before),change.Expected.Value);
        Assert.Equal(SqlCompanyContactCommand.FullDigest(command.Desired),change.Desired.Value);
        Assert.Equal(new SqlWriteScopeRequest(new(SqlWriteEntity.Company,42,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
            Assert.Single(command.PrepareScope(command.Intent).Requests));
        command.RequireCurrent(before);
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(before with { Phone="" }));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireCurrent(before with { OwnerDigest=new string('x',64) }));
        Assert.True(command.Matches(Source(command.Desired)));
        Assert.False(command.Matches(Source(command.Desired with { Email="peer" })));
        Assert.False(command.Matches(Source(command.Desired) with { Nonce=Guid.NewGuid().ToString("N") }));
        var contact=Assert.IsType<SqlCompanyMetadataCommand>(Command(before,Editor() with { Phone="новый" }));
        Assert.Equal(before.OwnerDigest,contact.Desired.OwnerDigest); // common contact-only route
        Assert.Equal(nonce,SqlWriteExecutor.Prepare(command.Intent,command).FixtureNonce);
        using var entry=new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(entry,command.Intent,schema32FixtureNonce:nonce);
        Assert.Contains("CONVERT(varbinary(128),@manifestCompanyMetadataKind)",entry.CommandText);
    }

    [Fact]
    public void MasterEditUsesOldExactWriterBothInboundWindowsAndOneReceipt()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var command=File.ReadAllText(Path.Combine(db,"SqlCompanyMetadataCommand.cs"));
        Assert.Contains("ReadProof(conn,tx,requireIndexes:true)",command);
        Assert.Contains("RequireCurrent(SqlCompanyContactCommand.ReadNativeLocked(conn,tx,Original.Item.Id))",command);
        var before=command.IndexOf("RequireUnused(conn,tx,references,Original.Item.Id",StringComparison.Ordinal);
        var write=command.IndexOf("ApplyCompanySave(conn,tx,input,saved=>",StringComparison.Ordinal);
        var receipt=command.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var after=command.IndexOf("RequireUnused(conn,tx,references,saved",StringComparison.Ordinal);
        Assert.True(before>=0 && before<write && write<receipt && receipt<after);
        Assert.Contains("},nativeForm:Desired);",command);
        Assert.DoesNotContain("CheckRevision",command);
        Assert.DoesNotContain("CreateInverse",command);
        var writer=File.ReadAllText(Path.Combine(db,"SqlServerWorkspaceReferenceWrites.cs"));
        Assert.Contains("form.Vat.Value??DBNull.Value",writer);
        Assert.Contains("form?.Order.Value is long?SqlDbType.BigInt:SqlDbType.Int",writer);
        Assert.Contains("exact + \" AND \" + exactVat + \" AND \" + exactOrder + \";\"",writer);
        var ui=File.ReadAllText(Path.Combine(app,"CompanyWindow.ScopedContacts.cs"));
        Assert.Contains("NativeContacts: { Form: not null }",ui);
        Assert.Contains("metadata.Desired.OwnerDigest==metadataBasis.Item.OwnerDigest",ui);
        Assert.Contains("metadata.Matches(new(owned.Nonce,fresh.Cursor,row))",ui);
        Assert.Contains("Command=>Adapter as SqlCompanyContactCommand;",ui);
        Assert.Contains("var own=matches&&pending.Command is not null?pending:null;",ui);
        Assert.Contains("_contactUndo=pending.Undo?null:own;",ui);
        Assert.Contains("_contactRedo=pending.Undo?own:null;",ui);
    }
}
