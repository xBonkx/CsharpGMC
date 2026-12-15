using System.Collections;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMixedBatchScopeBudgetTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(32)]
    public void LogicalMixedPreflightRejectsTheFirstExcessOriginalWithoutDrainingSource(int notes)
    {
        var noteRows = new ProbeList<SqlNoteWriteBaseline>(notes);
        var numbers = new ProbeList<SqlScopedNumericCell>(SqlMixedCellWriteCommand.MaxCells+100);
        var e=Assert.Throws<ArgumentException>(()=>SqlMixedCellWriteCommand.CreateOwnedLogical(
            "abcdef0123456789abcdef0123456789",Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),
            noteRows,numbers,new Dictionary<long,string>()));
        Assert.Contains("explicit 32-cell budget",e.Message);
        Assert.Equal(notes,noteRows.Visited);
        Assert.Equal(SqlMixedCellWriteCommand.MaxCells-notes+1,numbers.Visited);
    }

    private sealed class ProbeList<T>(int count) : IReadOnlyList<T>
    {
        public int Count => count;
        public int Visited {get; private set;}
        public T this[int index] => throw new NotSupportedException();
        public IEnumerator<T> GetEnumerator()
        {
            for(var i=0;i<Count;i++)
            {
                Visited++;
                yield return default!;
            }
        }
        IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
    }
}
