using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IptvPlayer.App.Services;

/// <summary>
/// Saves a picture of this app's window, video included, even if other windows cover it. The layer
/// drawn over the video lives in a separate transparent window owned by the main one; it is painted
/// on top at its place. Nothing else on the screen is captured.
/// </summary>
internal static partial class WindowCapture
{
    private const uint PwRenderFullContent = 0x2;

    public static void SavePng(Window window, string path)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var rect)) return;
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0) return;

        var main = CaptureNative(hwnd, width, height);
        var scene = new DrawingVisual();
        using (var dc = scene.RenderOpen())
        {
            dc.DrawImage(main, new Rect(0, 0, width, height));
            foreach (Window owned in window.OwnedWindows)
            {
                // Only the layer over the video belongs to the picture; Configurações is a window of its own.
                if (!owned.IsVisible || owned is Views.SettingsWindow) continue;
                var ownedHwnd = new WindowInteropHelper(owned).Handle;
                if (!GetWindowRect(ownedHwnd, out var r)) continue;
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w <= 0 || h <= 0) continue;

                // WPF content of the overlay, with its transparency, at the device's scale.
                var dpi = VisualTreeHelper.GetDpi(owned);
                var layer = new RenderTargetBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                layer.Render(owned);
                dc.DrawImage(layer, new Rect(r.Left - rect.Left, r.Top - rect.Top, w, h));
            }
        }

        var final = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        final.Render(scene);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(final));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static BitmapSource CaptureNative(IntPtr hwnd, int width, int height)
    {
        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        var old = SelectObject(memDc, bitmap);
        try
        {
            PrintWindow(hwnd, memDc, PwRenderFullContent);
            SelectObject(memDc, old);
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateCompatibleDC(IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [LibraryImport("gdi32.dll")]
    private static partial IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(IntPtr obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(IntPtr hdc);
}
