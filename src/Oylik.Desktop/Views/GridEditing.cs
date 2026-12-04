using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oylik.Desktop.ViewModels;

namespace Oylik.Desktop.Views;

/// <summary>
/// Excel kabi tahrir (Oylik va Xodimlar jadvallari):
/// - tahrirga o'tganda (bosish, F2, Enter/Tab bilan kelish) matn to'liq belgilanadi — yozilgan qiymat eskisini almashtiradi;
/// - tahrirlanadigan katakda yozish tahrirni boshlaydi (DataGrid buni o'zi qilmaydi), birinchi belgi eski qiymat o'rniga;
/// - tahrir TextBox'i katakni to'liq egallaydi (raqamli ustunlarda katak o'ngga tekislangan — tahrir paytida Stretch).
/// Tez terish: tahrir TextBox'i fokus olguncha (kechiktirilgan ish) kelgan belgilar buferga yig'iladi va birinchi belgidan keyin
/// qo'shiladi — «22» terilganda «2» qolib ketmaydi.
/// Saqlash binding'da: UpdateSourceTrigger=LostFocus (Enter/Tab/boshqa katak — saqlaydi, Esc — bekor).
/// Tahrirdagi qator <see cref="GridRowViewModel.IsEditing"/> bilan belgilanadi — sinxron/terminal yangilanishi terilayotgan
/// matnni eski qiymat bilan bosib ketmasin.
/// </summary>
public static class GridEditing
{
    public static void Attach(DataGrid grid, Func<bool> canEdit)
    {
        var editing = false;
        DataGridCell? cell = null;
        GridRowViewModel? row = null;
        // Tahrir boshlandi, lekin TextBox hali fokusda emas/matni qo'yilmagan — shu orada terilgan belgilar
        System.Text.StringBuilder? pending = null;

        void EndRow()
        {
            if (row is not null)
                row.IsEditing = false;
            row = null;
        }

        grid.BeginningEdit += (_, _) => editing = true;
        grid.CellEditEnded += (_, _) =>
        {
            editing = false;
            pending = null;
            EndRow();
            cell?.ClearValue(ContentControl.HorizontalContentAlignmentProperty);
            cell?.ClearValue(ContentControl.VerticalContentAlignmentProperty);
            cell = null;
        };
        grid.PreparingCellForEdit += (_, e) =>
        {
            EndRow();
            if (e.Row.DataContext is GridRowViewModel r)
                (row = r).IsEditing = true;
            if (e.EditingElement is not TextBox box)
                return;
            cell = box.Parent as DataGridCell ?? box.FindAncestorOfType<DataGridCell>();
            Stretch(cell);
            var typed = (e.EditingEventArgs as TextInputEventArgs)?.Text;
            var buffer = pending = new System.Text.StringBuilder();
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(pending, buffer))
                    return; // tahrir tugagan yoki yangisi boshlangan
                pending = null;
                if (!box.IsAttachedToVisualTree())
                    return;
                if (cell is null)
                    Stretch(cell = box.FindAncestorOfType<DataGridCell>());
                box.Focus();
                var text = typed is null && buffer.Length == 0 ? null : typed + buffer;
                if (text is null)
                {
                    box.SelectAll();
                    return;
                }
                box.Text = text;
                box.CaretIndex = text.Length;
            }, DispatcherPriority.Background);
        };
        // Tunnel: TextBox (agar u allaqachon fokus olgan bo'lsa) belgini olmasidan oldin buferga — keyingi «box.Text = ...» uni bosib ketmasin
        grid.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (pending is null || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
                return;
            pending.Append(e.Text);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        grid.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (editing || e.Source is TextBox || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
                return;
            if (!canEdit() || grid.IsReadOnly || grid.CurrentColumn is not DataGridTextColumn { IsReadOnly: false })
                return;
            if (grid.BeginEdit(e))
                e.Handled = true;
        }, RoutingStrategies.Bubble);
    }

    private static void Stretch(DataGridCell? cell)
    {
        if (cell is null)
            return;
        cell.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        cell.VerticalContentAlignment = VerticalAlignment.Stretch;
    }
}
