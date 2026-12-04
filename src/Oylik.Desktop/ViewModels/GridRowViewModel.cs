using System.Collections.Concurrent;
using System.Reflection;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Oylik.Desktop.ViewModels;

/// <summary>
/// Excel kabi tahrirlanadigan jadval qatori (Oylik va Xodimlar). Katak tahrirda turganda (<see cref="IsEditing"/> —
/// <c>GridEditing</c> belgilaydi) qator yangilanishi tahrirlanadigan (setter'li) property'larni ko'tarmaydi: aks holda
/// TwoWay binding manbadagi eski qiymatni TextBox'ga qaytarib yozadi va terilgan matn yo'qoladi (sinxron/terminal
/// nudge'idagi Refresh). Ular tahrir tugagach yangilanadi.
/// </summary>
public abstract class GridRowViewModel : ObservableObject
{
    private static readonly ConcurrentDictionary<Type, (string[] All, HashSet<string> Editable)> Properties = new();

    private bool _isEditing;
    private bool _pending;

    /// <summary>Shu qatorda katak tahrirda (View belgilaydi; PropertyChanged ko'tarilmaydi).</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value)
                return;
            _isEditing = value;
            if (!value && _pending)
            {
                _pending = false;
                // Tahrir tugashida binding manbaga yozib bo'lgach (LostFocus) — keyin qayta o'qiladi.
                Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
            }
        }
    }

    /// <summary>Hamma ko'rinadigan qiymatlar qayta o'qiladi (tahrir paytida — tahrirlanadiganlari keyinroq).</summary>
    public void Refresh() => Raise(null);

    /// <summary>Faqat berilgan property'lar (tahrir paytida tahrirlanadiganlari keyinroq).</summary>
    protected void Raise(params string[]? names)
    {
        if (!_isEditing)
        {
            if (names is null)
                OnPropertyChanged(string.Empty);
            else
                foreach (var name in names)
                    OnPropertyChanged(name);
            return;
        }
        var (all, editable) = Properties.GetOrAdd(GetType(), Scan);
        foreach (var name in names ?? all)
        {
            if (editable.Contains(name))
                _pending = true;
            else
                OnPropertyChanged(name);
        }
    }

    private static (string[] All, HashSet<string> Editable) Scan(Type type)
    {
        var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.Name != nameof(IsEditing))
            .ToList();
        return (props.Select(p => p.Name).ToArray(),
            props.Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name).ToHashSet());
    }
}
