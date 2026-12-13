using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

internal static class GridProjectionSlotExtensions
{
    internal static void Schedule(this GridProjectionSlot slot, Dispatcher dispatcher, Action publish)
    {
        dispatcher.VerifyAccess();
        slot.Schedule(action => dispatcher.BeginInvoke(DispatcherPriority.DataBind, action), publish);
    }
}
