using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Per-service toast logos, matching Android's notification large icon: the service logo in
/// its brand colour on a white disc. Rendered once per service to a PNG in the data folder,
/// because Windows toasts take the app-logo override as a file URI.
/// </summary>
internal static class ToastIcons
{
    private const int SizePx = 192;
    private const string Version = "v3"; // bump when the artwork changes so stale PNGs are replaced
    private static readonly object Gate = new();

    private static Color BrandColor(SoftwareSectionId section) => section switch
    {
        SoftwareSectionId.Gemini or SoftwareSectionId.GeminiWeb => Color.FromRgb(0x42, 0x85, 0xF4),
        SoftwareSectionId.Allmodels => Color.FromRgb(0x60, 0xA5, 0xFA),
        SoftwareSectionId.Claude => Color.FromRgb(0xD9, 0x77, 0x57),
        _ => Colors.Black
    };

    /// <summary>PNG path for the service's toast logo, or null if it can't be made. Never throws.</summary>
    public static string? PathFor(SoftwareSectionId section)
    {
        try
        {
            var dir = Path.Combine(Paths.DataDir, "toast-icons");
            var path = Path.Combine(dir, $"{section.Wire()}-{Version}.png");
            lock (Gate)
            {
                if (File.Exists(path)) return path;
                Directory.CreateDirectory(dir);
                var png = RenderOnSta(section);
                if (png is null) return null;
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, png);
                File.Move(tmp, path, overwrite: true);
                return path;
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>WPF rendering needs an STA thread; toasts can be raised from any thread.</summary>
    private static byte[]? RenderOnSta(SoftwareSectionId section)
    {
        byte[]? result = null;
        var thread = new Thread(() =>
        {
            try { result = Render(section); }
            catch { result = null; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return thread.Join(TimeSpan.FromSeconds(5)) ? result : null;
    }

    internal static byte[]? Render(SoftwareSectionId section)
    {
        var brandImg = ServiceLogos.BrandImage(section);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            if (brandImg is not null)
            {
                dc.DrawEllipse(Theme.ChromeBrush, null, new Point(SizePx / 2.0, SizePx / 2.0), SizePx / 2.0, SizePx / 2.0);
                var inset = SizePx * 0.14;
                dc.DrawImage(brandImg, new Rect(inset, inset, SizePx - 2 * inset, SizePx - 2 * inset));
            }
            else
            {
                var geometry = ServiceLogos.Geometry(section);
                if (geometry is null) return null;
                dc.DrawEllipse(Brushes.White, null, new Point(SizePx / 2.0, SizePx / 2.0), SizePx / 2.0, SizePx / 2.0);
                var inset = SizePx * 0.2;
                var box = SizePx - 2 * inset;
                var bounds = geometry.Bounds;
                var scale = Math.Min(box / bounds.Width, box / bounds.Height);
                var dx = inset + (box - bounds.Width * scale) / 2 - bounds.X * scale;
                var dy = inset + (box - bounds.Height * scale) / 2 - bounds.Y * scale;
                dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, dx, dy));
                var fill = new SolidColorBrush(BrandColor(section));
                fill.Freeze();
                dc.DrawGeometry(fill, null, geometry);
                dc.Pop();
            }
        }
        var bitmap = new RenderTargetBitmap(SizePx, SizePx, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}
