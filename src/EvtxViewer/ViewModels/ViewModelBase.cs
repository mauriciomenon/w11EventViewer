using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace EvtxViewer.ViewModels;

/// <summary>
/// Base para ViewModels com INotifyPropertyChanged. Sem framework (YAGNI).
/// </summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Seta campo e dispara notify se mudou. Retorna true se alterou.</summary>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
