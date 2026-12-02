using System.ComponentModel;

namespace GmcSmeta.App;

/// <summary>Presentation record equality excludes event subscriptions.</summary>
public abstract record ObservablePresentationRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public virtual bool Equals(ObservablePresentationRow? other) =>
        other is not null && EqualityContract == other.EqualityContract;
    public override int GetHashCode() => EqualityContract.GetHashCode();
    protected void Notify(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
