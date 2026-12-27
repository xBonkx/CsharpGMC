using System.Windows.Controls;

namespace GmcSmeta.App;

// A display stamp, not an admission or write lease. The page-local notice is
// deliberately separate from both price readback and the actual lock chip.
internal sealed class EstimateOperationStatus(TextBlock notice, Func<bool> owns) : IDisposable
{
    private bool published, disposed;
    private string? painted;

    internal void Show(string message)
    {
        if (disposed || !owns() || published && !ReferenceEquals(notice.Tag,this)) return;
        published=true;
        notice.Tag=this;
        if (!disposed && ReferenceEquals(notice.Tag,this) && owns()) notice.Text=painted=message;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed=true;
        if (!ReferenceEquals(notice.Tag,this)) return;
        if (notice.Text==painted) notice.Text=string.Empty;
        if (ReferenceEquals(notice.Tag,this)) notice.Tag=null;
    }
}
