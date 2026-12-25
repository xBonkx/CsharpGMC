using System.Buffers.Binary;
using System.IO;
using OpenMcdf;

namespace GmcSmeta.App;

// BIFF8 has a separate FORMULA record even when the cached value is empty.
// Keep only physical addresses and simple scalar dependencies. Never run Excel code.
internal static partial class ExcelLegacyFormulas
{
    internal readonly record struct Cell(int Row,int Column,string Expression,bool Invalid);

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*([$]?[A-Za-z]{1,3}[$]?[1-9]\d{0,6}|\d+(?:\.\d+)?)\s*(?:([+*/-])\s*([$]?[A-Za-z]{1,3}[$]?[1-9]\d{0,6}|\d+(?:\.\d+)?))?\s*$",System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Scalar();

    internal static bool TryCheck(string formula,Func<int,int,object?> at,out double value)
    {
        value=0;
        if(formula.Length is 0 or >128)return false;
        bool Operand(string text,out double n)
        {
            if(double.TryParse(text,System.Globalization.CultureInfo.InvariantCulture,out n))return true;
            int column=0,index=0;
            while(index<text.Length && !char.IsAsciiDigit(text[index]))
            {
                char c=text[index++];
                if(c!='$')column=column*26+char.ToUpperInvariant(c)-'A'+1;
            }
            if(!int.TryParse(text.AsSpan(index),out var row) || at(row-1,column-1) is not double number)return false;
            n=number;
            return true;
        }
        var match=Scalar().Match(formula);
        if(!match.Success || !Operand(match.Groups[1].Value,out value))return false;
        if(!match.Groups[2].Success)return true;
        if(!Operand(match.Groups[3].Value,out var other))return false;
        value=match.Groups[2].Value switch {"+"=>value+other,"-"=>value-other,"*"=>value*other,_=>value/other};
        return true;
    }

    internal static Dictionary<string,List<Cell>>? Read(Stream file,CancellationToken token)
    {
        var result=new Dictionary<string,List<Cell>>(StringComparer.Ordinal);
        Span<byte> signature=stackalloc byte[8];
        file.ReadExactly(signature);
        file.Position=0;
        if(BinaryPrimitives.ReadUInt64LittleEndian(signature)!=0xE11AB1A1E011CFD0UL)return null;
        using var root=RootStorage.Open(file,StorageModeFlags.LeaveOpen);
        if(!root.TryOpenStream("Workbook",out var stream) && !root.TryOpenStream("Book",out stream))return null;
        using var reader=new BinaryReader(stream);
        var sheets=new Dictionary<uint,string>();
        List<Cell>? cells=null;
        while(stream.Position<stream.Length)
        {
            token.ThrowIfCancellationRequested();
            long start=stream.Position;
            int kind=reader.ReadUInt16(),size=reader.ReadUInt16();
            long end=stream.Position+size;
            if(end>stream.Length)throw new InvalidDataException("Оборванная запись XLS.");
            if(start==0 && (kind!=0x809 || size<4 || reader.ReadUInt16()!=0x600))return null;
            if(kind==0 && size==0 && cells is null && sheets.Count==0)break;
            if(kind==0x2F)throw new InvalidDataException("Сохраните незашифрованную копию XLS перед импортом.");
            if(kind==0x85 && size>=8)
            {
                uint offset=reader.ReadUInt32();
                reader.ReadByte();
                byte type=reader.ReadByte(),length=reader.ReadByte(),flags=reader.ReadByte();
                bool wide=(flags&1)!=0;
                int bytes=length*(wide?2:1);
                if(bytes>size-8)throw new InvalidDataException("Повреждено имя листа XLS.");
                if(type==0)sheets.Add(offset,(wide?System.Text.Encoding.Unicode:System.Text.Encoding.Latin1)
                    .GetString(reader.ReadBytes(bytes)));
            }
            else if(kind==0x809 && start<=uint.MaxValue && sheets.Remove((uint)start,out var name))
            {
                cells=new();
                result.Add(name,cells);
            }
            else if(kind==0x0A && cells is not null)
            {
                cells=null;
                if(sheets.Count==0)break;
            }
            else if(kind==6 && cells is not null)
            {
                if(size<22)throw new InvalidDataException("Неполная формула XLS.");
                int row=reader.ReadUInt16(),column=reader.ReadUInt16();
                reader.ReadUInt16();
                ulong cached=reader.ReadUInt64();
                bool empty=(cached>>48)==0xFFFF && (byte)cached is 2 or 3;
                int options=reader.ReadUInt16();
                reader.ReadUInt32();
                int length=reader.ReadUInt16();
                bool invalid=empty || length==0 || length>size-22 || (options&3)!=0;
                string expression="";
                if(!invalid && length<=19)
                {
                    long stop=stream.Position+length;
                    string? Operand()
                    {
                        if(stream.Position>=stop)return null;
                        byte t=reader.ReadByte();
                        // An old numeric cache sometimes survives a deleted
                        // reference. BIFF8 error literals and reference-error
                        // operands are never evidence, regardless of that cache.
                        if(t==0x1C || (t>=0x20 && (t&0x1F) is 0x0A or 0x0B or 0x1C or 0x1D))
                        { invalid=true; return null; }
                        if(t==0x1E && stop-stream.Position>=2)return reader.ReadUInt16().ToString(System.Globalization.CultureInfo.InvariantCulture);
                        if(t==0x1F && stop-stream.Position>=8)return reader.ReadDouble().ToString("R",System.Globalization.CultureInfo.InvariantCulture);
                        if(t is 0x24 or 0x44 or 0x64 && stop-stream.Position>=4)
                        {
                            int r=reader.ReadUInt16(),c=reader.ReadUInt16()&255;
                            return ClosedXML.Excel.XLHelper.GetColumnLetterFromNumber(c+1)+(r+1);
                        }
                        return null;
                    }
                    var first=Operand();
                    if(first!=null && stream.Position==stop)expression=first;
                    else if(first!=null && Operand() is {} second && stream.Position==stop-1)
                    {
                        int op=reader.ReadByte();
                        if(op is >=3 and <=6)expression=first+"+-*/"[op-3]+second;
                    }
                }
                if(column>=300 || cells.Count>=1000000)
                    throw new InvalidDataException("Слишком много формул или превышены размеры листа XLS.");
                cells.Add(new(row,column,expression,invalid));
            }
            stream.Position=end;
        }
        if(sheets.Count!=0)throw new InvalidDataException("Не найдены данные листа XLS.");
        return result;
    }
}
