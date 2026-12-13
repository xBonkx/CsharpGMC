using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class GridGroupExpansionTests
{
    [Fact]
    public void SameCaptionOrNumericSystemInAnotherDocumentDoesNotInheritFold()
    {
        var state = new GridGroupExpansion<(long Contract, long System)>();
        state.Record((1, 7), false);
        Assert.False(state.IsExpanded((1, 7)));
        Assert.True(state.IsExpanded((2, 7)));
        Assert.True(state.IsExpanded((1, 8)));
        state.Restore((1, 7), expanded => Assert.False(expanded));
        state.Record((1, 7), true);
        Assert.True(state.IsExpanded((1, 7)));
    }

    [Fact]
    public void NestedRestoreAndExceptionsCannotRecordProgrammaticEvents()
    {
        var state = new GridGroupExpansion<string>(StringComparer.Ordinal);
        state.Record("system:1", false);
        Assert.Throws<InvalidOperationException>(() => state.Restore("system:1", expanded =>
        {
            Assert.False(expanded);
            state.Restore("system:2", nested =>
            {
                Assert.True(nested);
                state.Record("system:2", false);
            });
            state.Record("system:1", true);
            throw new InvalidOperationException();
        }));
        Assert.False(state.IsExpanded("system:1"));
        Assert.True(state.IsExpanded("system:2"));
        state.Record("system:2", false);
        Assert.False(state.IsExpanded("system:2"));
    }
}
