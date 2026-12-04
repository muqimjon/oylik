using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Oylik.Desktop.ViewModels;

namespace Oylik.Desktop.Views;

public partial class EmployeesView : UserControl
{
    private EmployeesViewModel? _subscribed;

    public EmployeesView()
    {
        InitializeComponent();
        GridEditing.Attach(Grid, () => _subscribed?.Main.CanEdit == true);
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Grid.AddHandler(KeyDownEvent, OnGridKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        foreach (var column in Grid.Columns.Where(c => SortOf(c) == EmployeeSort.None))
            column.CanUserSort = false; // faqat Tabel va Ism tartiblanadi
        Grid.Sorting += OnSorting;
        DataContextChanged += (_, _) =>
        {
            if (_subscribed is not null)
            {
                _subscribed.EditNameRequested -= EditName;
                _subscribed.Main.PropertyChanged -= OnMainChanged;
                _subscribed.PropertyChanged -= OnVmChanged;
            }
            _subscribed = DataContext as EmployeesViewModel;
            if (_subscribed is not null)
            {
                _subscribed.EditNameRequested += EditName;
                _subscribed.Main.PropertyChanged += OnMainChanged;
                _subscribed.PropertyChanged += OnVmChanged;
            }
            ApplySalaryColumns();
            ApplySortHeaders();
        };
    }

    /// <summary>
    /// Ctrl+N — «+ Yangi xodim» (tugma matnidagi kabi). Katak tahrirda bo'lsa avval saqlanadi (fokus TextBox'da qoladi —
    /// LostFocus bo'lmaydi, aks holda terilgan matn qator qayta qurilganda yo'qolardi).
    /// </summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.N || e.KeyModifiers != KeyModifiers.Control || _subscribed is not { } vm)
            return;
        e.Handled = true;
        Grid.CommitEdit();
        Dispatcher.UIThread.Post(() => vm.NewEmployeeCommand.Execute(null));
    }

    /// <summary>Delete — tanlangan xodimni o'chirish (tahrir ochiq bo'lmasa; tarixli bo'lsa — xabar, faqat nofaol).</summary>
    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox || _subscribed is not { } vm)
            return;
        if (Grid.SelectedItem is not EmployeeRowViewModel { IsEditing: false } row)
            return;
        e.Handled = true;
        _ = vm.DeleteAsync(row);
    }

    private static EmployeeSort SortOf(DataGridColumn column) => column.Tag switch
    {
        "sort-tabel" => EmployeeSort.Tabel,
        "sort-name" => EmployeeSort.Name,
        _ => EmployeeSort.None,
    };

    /// <summary>
    /// Sarlavha bosildi — DataGrid o'zi tartiblamaydi (Rows VM'da quriladi, filtr/qidiruv/Load bilan birga): VM tartibni saqlaydi.
    /// Ochiq tahrir avval saqlanadi (qator qayta quriladi).
    /// </summary>
    private void OnSorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        if (_subscribed is not { } vm || SortOf(e.Column) is var sort && sort == EmployeeSort.None)
            return;
        Grid.CommitEdit();
        Dispatcher.UIThread.Post(() => vm.ToggleSort(sort));
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EmployeesViewModel.TabelHeader) or nameof(EmployeesViewModel.NameHeader))
            ApplySortHeaders();
    }

    /// <summary>Sarlavha matni ▲/▼ bilan (til almashganda VM qayta ko'taradi).</summary>
    private void ApplySortHeaders()
    {
        if (_subscribed is not { } vm)
            return;
        foreach (var column in Grid.Columns)
        {
            switch (SortOf(column))
            {
                case EmployeeSort.Tabel: column.Header = vm.TabelHeader; break;
                case EmployeeSort.Name: column.Header = vm.NameHeader; break;
            }
        }
    }

    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.CanSeeSalary))
            ApplySalaryColumns();
    }

    /// <summary>Bosqich 1: maosh ustunlari (Tag="salary") faqat maoshni ko'ra oladigan rolga (Qorovul'da yashirin).</summary>
    private void ApplySalaryColumns()
    {
        var visible = _subscribed?.Main.CanSeeSalary ?? true;
        foreach (var column in Grid.Columns.Where(c => Equals(c.Tag, "salary")))
            column.IsVisible = visible;
    }

    /// <summary>Navbatdagi «Ism tahriri» — faqat eng oxirgi so'rov bajariladi (Ctrl+N ketma-ket bosilsa oldingilari bekor).</summary>
    private Guid? _pendingEditId;

    /// <summary>
    /// Yangi xodim: qator ko'rinadi va Ism katagi tahrirga ochiladi (matn belgilangan — darhol yoziladi). Kechiktirilgan: u
    /// bajarilguncha Rows qayta qurilgan bo'lishi mumkin (yana Ctrl+N, filtr) — qator Id bo'yicha qayta topiladi, topilmasa
    /// yoki tanlanmasa hech narsa qilinmaydi (aks holda CurrentColumn «There is no current row» otadi).
    /// </summary>
    private void EditName(EmployeeRowViewModel requested)
    {
        var id = requested.Employee.Id;
        _pendingEditId = id;
        Dispatcher.UIThread.Post(() =>
        {
            if (_pendingEditId != id)
                return; // keyingi so'rov bor — eskirgan
            _pendingEditId = null;
            if (_subscribed?.Rows.FirstOrDefault(r => r.Employee.Id == id) is not { } row)
                return;
            Grid.ScrollIntoView(row, Grid.Columns[1]);
            Grid.SelectedItem = row;
            if (!ReferenceEquals(Grid.SelectedItem, row))
                return;
            Grid.CurrentColumn = Grid.Columns[1];
            Grid.Focus();
            Grid.BeginEdit();
        }, DispatcherPriority.Background);
    }
}
