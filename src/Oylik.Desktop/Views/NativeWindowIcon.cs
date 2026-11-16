using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Oylik.Desktop.Views;

/// <summary>
/// Vazifalar paneli (taskbar) ikonasi — Windows'ning odatiy yo'li bilan: exe ichidagi ikona resursi (csproj ApplicationIcon,
/// apphost'da #32512 — Debug va single-file publish'da bir xil) oynaning DPI'iga mos tizim o'lchamida (SM_CXICON: 96 dpi'da 32 px)
/// ICON_BIG va oyna klassi ikonasi sifatida o'rnatiladi. Avalonia o'zi ICON_BIG'ga qattiq kodlangan 24 px kadrni beradi va klass
/// ikonasini bo'sh qoldiradi; WinForms/WPF esa exe ikonasini beradi — Explorer/taskbar shu holatni kutadi.
/// Faqat Windows'da; headless (testlar) yoki resurs topilmasa — hech narsa qilmaydi (Avalonia ikonasi qoladi).
/// </summary>
public static class NativeWindowIcon
{
    /// <summary>.NET apphost exe'dagi ikona guruhi identifikatori (ApplicationIcon).</summary>
    public const int MainIconId = 32512;

    // Bir o'lcham — bitta HICON, jarayon oxirigacha (taskbar ushlab turgan handle yo'q qilinmasin).
    private static readonly ConcurrentDictionary<(IntPtr Module, int Size), IntPtr> Cache = new();

    public static void Attach(Window window)
    {
        if (!OperatingSystem.IsWindows())
            return;
        // Avalonia ICON_BIG'ni o'zi bir necha marta qayta yuboradi (ochilganda, DPI o'zgarganda) — har gal exe ikonasiga almashtiramiz.
        Win32Properties.AddWndProcHookCallback(window, Hook);
        window.Opened += (_, _) => ApplyTo(window);
    }

    /// <summary>
    /// Avalonia WM_GETICON'ga o'zi javob beradi (o'z 24 px ikonasidan, WM_SETICON'da saqlanganiga qaramay) — taskbar aynan shu
    /// so'rov bilan oladi. Shuning uchun ICON_BIG so'rovi (WM_GETICON) va o'rnatilishi (WM_SETICON) exe ikonasiga almashtiriladi.
    /// </summary>
    private static IntPtr Hook(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (HandleMessage(hwnd, msg, wParam, lParam, GetModuleHandle(null)) is not { } result)
            return IntPtr.Zero;
        handled = true;
        return result;
    }

    /// <summary>ICON_BIG xabarini exe ikonasi bilan qayta ishlaydi; null — tegilmaydi (Avalonia odatdagidek).</summary>
    public static IntPtr? HandleMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr module)
    {
        if (wParam != IconBig || msg is not (WmGetIcon or WmSetIcon))
            return null;
        // WM_GETICON'da lParam — so'ralgan DPI (0 — oynaniki)
        var dpi = msg == WmGetIcon && lParam != IntPtr.Zero ? (uint)lParam : 0;
        var ours = Load(hwnd, module, dpi);
        if (ours == IntPtr.Zero || (msg == WmSetIcon && lParam == ours))
            return null; // resurs yo'q yoki o'zimiz o'rnatayapmiz — odatdagidek
        return msg == WmGetIcon ? ours : DefWindowProc(hwnd, msg, IconBig, ours);
    }

    private static void ApplyTo(Window window)
    {
        if (window.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle)
            Apply(handle.Handle, GetModuleHandle(null));
    }

    /// <summary>ICON_BIG va klass ikonasini <paramref name="module"/> dagi ikona resursidan o'rnatadi. Natija — HICON (0 — topilmadi).</summary>
    public static IntPtr Apply(IntPtr hwnd, IntPtr module)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero || module == IntPtr.Zero)
            return IntPtr.Zero;
        var icon = Load(hwnd, module);
        if (icon == IntPtr.Zero)
            return IntPtr.Zero;
        SendMessage(hwnd, WmSetIcon, IconBig, icon);
        SetClassLongPtr(hwnd, GclpHIcon, icon);
        return icon;
    }

    /// <summary>Oyna DPI'iga mos tizim o'lchamidagi (SM_CXICON) exe ikonasi; keshlanadi.</summary>
    private static IntPtr Load(IntPtr hwnd, IntPtr module, uint dpi = 0)
    {
        if (module == IntPtr.Zero)
            return IntPtr.Zero;
        if (dpi == 0)
            dpi = GetDpiForWindow(hwnd);
        var size = GetSystemMetricsForDpi(SmCxIcon, dpi == 0 ? 96 : dpi);
        return Cache.GetOrAdd((module, size), key => LoadImage(key.Module, MainIconId, ImageIcon, key.Size, key.Size, LrDefaultColor));
    }

    private const int SmCxIcon = 11;
    private const uint ImageIcon = 1;
    private const uint LrDefaultColor = 0;
    private const uint WmSetIcon = 0x0080;
    private const uint WmGetIcon = 0x007F;
    private const nint IconBig = 1; // ICON_BIG
    private const int GclpHIcon = -14;

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32", EntryPoint = "LoadImageW", SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr module, nint name, uint type, int cx, int cy, uint flags);

    [DllImport("user32", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, nint wParam, IntPtr lParam);

    [DllImport("user32", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32", EntryPoint = "SetClassLongPtrW")]
    private static extern IntPtr SetClassLongPtr(IntPtr hwnd, int index, IntPtr value);
}
