using Avalonia;
using Avalonia.Controls;

namespace TwitchStreamRecorder.App.Views;

internal static class WindowFit
{
    /// <summary>Shrinks a window that is larger than the screen's working area (small laptops, VMs) and re-centers it.</summary>
    public static void FitToScreen(Window window)
    {
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        if (screen == null) return;

        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        double maxW = area.Width / scale * 0.96, maxH = area.Height / scale * 0.94;

        bool changed = false;
        if (window.Width > maxW) { window.Width = Math.Max(window.MinWidth, maxW); changed = true; }
        if (window.Height > maxH) { window.Height = Math.Max(window.MinHeight, maxH); changed = true; }
        if (!changed) return;

        var x = area.X + (area.Width - window.Width * scale) / 2;
        var y = area.Y + (area.Height - window.Height * scale) / 2;
        window.Position = new PixelPoint((int)Math.Max(area.X, x), (int)Math.Max(area.Y, y));
    }
}
