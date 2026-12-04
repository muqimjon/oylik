using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Oylik.Desktop.Services;

namespace Oylik.Desktop.Tests;

/// <summary>6.1: «Shu serverga o'tilsinmi?» — standart tugma «Yo'q» (Enter rad etadi); boshqa tasdiqlar o'zgarmaydi (Enter — «Ha»).</summary>
public sealed class ConfirmDefaultNoTests
{
    private static async Task<bool> PressEnterAsync(bool defaultNo)
    {
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        try
        {
            var task = new Dialogs(() => owner).ConfirmAsync("Shu serverga o'tilsinmi?", defaultNo: defaultNo);
            Dispatcher.UIThread.RunJobs();
            var dialog = owner.OwnedWindows.Should().ContainSingle().Subject;
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            task.IsCompleted.Should().BeTrue("Enter oynani yopdi");
            return await task;
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task Enter_rejects_when_no_is_the_default() =>
        (await PressEnterAsync(defaultNo: true)).Should().BeFalse();

    [AvaloniaFact]
    public async Task Enter_still_accepts_ordinary_confirmations() =>
        (await PressEnterAsync(defaultNo: false)).Should().BeTrue();
}
