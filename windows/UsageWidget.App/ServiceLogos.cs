using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using UsageWidget;

namespace UsageWidget.App;

/// <summary>
/// Normalized full-color 96x96 PNG brand logos and status icons (matching Android drawable-nodpi assets),
/// plus fallback monochrome WPF path geometry for legacy callers.
/// </summary>
internal static class ServiceLogos
{
    private static readonly Dictionary<string, BitmapImage> ImageCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<SoftwareSectionId, Geometry> GeometryCache = new();

    private static string BrandResourceName(SoftwareSectionId section) => section switch
    {
        SoftwareSectionId.Cursor => "brand_cursor.png",
        SoftwareSectionId.GrokBot => "brand_grok.png",
        SoftwareSectionId.Codex => "brand_openai.png",
        SoftwareSectionId.Claude => "brand_claude.png",
        SoftwareSectionId.Gemini => "brand_antigravity.png",
        SoftwareSectionId.GeminiWeb => "brand_gemini.png",
        SoftwareSectionId.Allmodels => "brand_allmodels.png",
        _ => ""
    };

    private static string StatusResourceName(WidgetStatusIcon icon) => icon switch
    {
        WidgetStatusIcon.FiveHour => "icon_stopwatch.png",
        WidgetStatusIcon.LongCalendar => "icon_calendar.png",
        _ => ""
    };

    private static BitmapImage? LoadResourceImage(string fileName)
    {
        if (string.IsNullOrEmpty(fileName)) return null;
        if (ImageCache.TryGetValue(fileName, out var cached)) return cached;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri($"pack://application:,,,/Resources/{fileName}", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            ImageCache[fileName] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static BitmapImage? BrandImage(SoftwareSectionId section) => LoadResourceImage(BrandResourceName(section));

    public static BitmapImage? StatusImage(WidgetStatusIcon icon) => LoadResourceImage(StatusResourceName(icon));

    public static BitmapImage? OtherModelsImage() => LoadResourceImage("icon_other.png");

    public static Image? BrandIcon(SoftwareSectionId section, double size = 18) =>
        MakeImage(BrandImage(section), size);

    public static Image? StatusIcon(WidgetStatusIcon icon, double size = 18) =>
        MakeImage(StatusImage(icon), size);

    public static Image? OtherModelsIcon(double size = 18) =>
        MakeImage(OtherModelsImage(), size);

    private static Image? MakeImage(BitmapImage? source, double size)
    {
        if (source is null) return null;
        var img = new Image
        {
            Source = source,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        return img;
    }

    private static string PathData(SoftwareSectionId section) => section switch
    {
        SoftwareSectionId.Cursor => "F0 M 11.503 .131 1.891 5.678 a .84 .84 0 0 0 -.42 .726 v 11.188 c 0 .3 .162 .575 .42 .724 l 9.609 5.55 a 1 1 0 0 0 .998 0 l 9.61 -5.55 a .84 .84 0 0 0 .42 -.724 V 6.404 a .84 .84 0 0 0 -.42 -.726 L 12.497 .131 a 1.01 1.01 0 0 0 -.996 0 M 2.657 6.338 h 18.55 c .263 0 .43 .287 .297 .515 L 12.23 22.918 c -.062 .107 -.229 .064 -.229 -.06 V 12.335 a .59 .59 0 0 0 -.295 -.51 l -9.11 -5.257 c -.109 -.063 -.064 -.23 .061 -.23",
        SoftwareSectionId.GrokBot => "F0 M 9.27 15.29 l 7.978 -5.897 c .391 -.29 .95 -.177 1.137 .272 .98 2.369 .542 5.215 -1.41 7.169 -1.951 1.954 -4.667 2.382 -7.149 1.406 l -2.711 1.257 c 3.889 2.661 8.611 2.003 11.562 -.953 2.341 -2.344 3.066 -5.539 2.388 -8.42 l .006 .007 c -.983 -4.232 .242 -5.924 2.75 -9.383 .06 -.082 .12 -.164 .179 -.248 l -3.301 3.305 v -.01 L 9.267 15.292 M 7.623 16.723 c -2.792 -2.67 -2.31 -6.801 .071 -9.184 1.761 -1.763 4.647 -2.483 7.166 -1.425 l 2.705 -1.25 a 7.808 7.808 0 0 0 -1.829 -1 A 8.975 8.975 0 0 0 5.984 5.83 c -2.533 2.536 -3.33 6.436 -1.962 9.764 1.022 2.487 -.653 4.246 -2.34 6.022 -.599 .63 -1.199 1.259 -1.682 1.925 l 7.62 -6.815",
        SoftwareSectionId.Codex => "F1 M 22.2819 9.8211 a 5.9847 5.9847 0 0 0 -.5157 -4.9108 6.0462 6.0462 0 0 0 -6.5098 -2.9 A 6.0651 6.0651 0 0 0 4.9807 4.1818 a 5.9847 5.9847 0 0 0 -3.9977 2.9 6.0462 6.0462 0 0 0 .7427 7.0966 5.98 5.98 0 0 0 .511 4.9107 6.051 6.051 0 0 0 6.5146 2.9001 A 5.9847 5.9847 0 0 0 13.2599 24 a 6.0557 6.0557 0 0 0 5.7718 -4.2058 5.9894 5.9894 0 0 0 3.9977 -2.9001 6.0557 6.0557 0 0 0 -.7475 -7.0729z m -9.022 12.6081 a 4.4755 4.4755 0 0 1 -2.8764 -1.0408 l .1419 -.0804 4.7783 -2.7582 a .7948 .7948 0 0 0 .3927 -.6813 v -6.7369 l 2.02 1.1686 a .071 .071 0 0 1 .038 .052 v 5.5826 a 4.504 4.504 0 0 1 -4.4945 4.4944z m -9.6607 -4.1254 a 4.4708 4.4708 0 0 1 -.5346 -3.0137 l .142 .0852 4.783 2.7582 a .7712 .7712 0 0 0 .7806 0 l 5.8428 -3.3685 v 2.3324 a .0804 .0804 0 0 1 -.0332 .0615 L 9.74 19.9502 a 4.4992 4.4992 0 0 1 -6.1408 -1.6464z M 2.3408 7.8956 a 4.485 4.485 0 0 1 2.3655 -1.9728 V 11.6 a .7664 .7664 0 0 0 .3879 .6765 l 5.8144 3.3543 -2.0201 1.1685 a .0757 .0757 0 0 1 -.071 0 l -4.8303 -2.7865 A 4.504 4.504 0 0 1 2.3408 7.872z m 16.5963 3.8558 L 13.1038 8.364 15.1192 7.2 a .0757 .0757 0 0 1 .071 0 l 4.8303 2.7913 a 4.4944 4.4944 0 0 1 -.6765 8.1042 v -5.6772 a .79 .79 0 0 0 -.407 -.667z m 2.0107 -3.0231 l -.142 -.0852 -4.7735 -2.7818 a .7759 .7759 0 0 0 -.7854 0 L 9.409 9.2297 V 6.8974 a .0662 .0662 0 0 1 .0284 -.0615 l 4.8303 -2.7866 a 4.4992 4.4992 0 0 1 6.6802 4.66z M 8.3065 12.863 l -2.02 -1.1638 a .0804 .0804 0 0 1 -.038 -.0567 V 6.0742 a 4.4992 4.4992 0 0 1 7.3757 -3.4537 l -.142 .0805 L 8.704 5.459 a .7948 .7948 0 0 0 -.3927 .6813z m 1.0976 -2.3654 l 2.602 -1.4998 2.6069 1.4998 v 2.9994 l -2.5974 1.4997 -2.6067 -1.4997Z",
        SoftwareSectionId.Claude => "F1 m 4.7144 15.9555 4.7174 -2.6471 .079 -.2307 -.079 -.1275 h -.2307 l -.7893 -.0486 -2.6956 -.0729 -2.3375 -.0971 -2.2646 -.1214 -.5707 -.1215 -.5343 -.7042 .0546 -.3522 .4797 -.3218 .686 .0608 1.5179 .1032 2.2767 .1578 1.6514 .0972 2.4468 .255 h .3886 l .0546 -.1579 -.1336 -.0971 -.1032 -.0972 L 6.973 9.8356 l -2.55 -1.6879 -1.3356 -.9714 -.7225 -.4918 -.3643 -.4614 -.1578 -1.0078 .6557 -.7225 .8803 .0607 .2246 .0607 .8925 .686 1.9064 1.4754 2.4893 1.8336 .3643 .3035 .1457 -.1032 .0182 -.0728 -.164 -.2733 -1.3539 -2.4467 -1.445 -2.4893 -.6435 -1.032 -.17 -.6194 c -.0607 -.255 -.1032 -.4674 -.1032 -.7285 L 6.287 .1335 6.6997 0 l .9957 .1336 .419 .3642 .6192 1.4147 1.0018 2.2282 1.5543 3.0296 .4553 .8985 .2429 .8318 .091 .255 h .1579 v -.1457 l .1275 -1.706 .2368 -2.0947 .2307 -2.6957 .0789 -.7589 .3764 -.9107 .7468 -.4918 .5828 .2793 .4797 .686 -.0668 .4433 -.2853 1.8517 -.5586 2.9021 -.3643 1.9429 h .2125 l .2429 -.2429 .9835 -1.3053 1.6514 -2.0643 .7286 -.8196 .85 -.9046 .5464 -.4311 h 1.0321 l .759 1.1293 -.34 1.1657 -1.0625 1.3478 -.8804 1.1414 -1.2628 1.7 -.7893 1.36 .0729 .1093 .1882 -.0183 2.8535 -.607 1.5421 -.2794 1.8396 -.3157 .8318 .3886 .091 .3946 -.3278 .8075 -1.967 .4857 -2.3072 .4614 -3.4364 .8136 -.0425 .0304 .0486 .0607 1.5482 .1457 .6618 .0364 h 1.621 l 3.0175 .2247 .7892 .522 .4736 .6376 -.079 .4857 -1.2142 .6193 -1.6393 -.3886 -3.825 -.9107 -1.3113 -.3279 h -.1822 v .1093 l 1.0929 1.0686 2.0035 1.8092 2.5075 2.3314 .1275 .5768 -.3218 .4554 -.34 -.0486 -2.2039 -1.6575 -.85 -.7468 -1.9246 -1.621 h -.1275 v .17 l .4432 .6496 2.3436 3.5214 .1214 1.0807 -.17 .3521 -.6071 .2125 -.6679 -.1214 -1.3721 -1.9246 L 14.38 17.959 l -1.1414 -1.9428 -.1397 .079 -.674 7.2552 -.3156 .3703 -.7286 .2793 -.6071 -.4614 -.3218 -.7468 .3218 -1.4753 .3886 -1.9246 .3157 -1.53 .2853 -1.9004 .17 -.6314 -.0121 -.0425 -.1397 .0182 -1.4328 1.9672 -2.1796 2.9446 -1.7243 1.8456 -.4128 .164 -.7164 -.3704 .0667 -.6618 .4008 -.5889 2.386 -3.0357 1.4389 -1.882 .929 -1.0868 -.0062 -.1579 h -.0546 l -6.3385 4.1164 -1.1293 .1457 -.4857 -.4554 .0608 -.7467 .2307 -.2429 1.9064 -1.3114Z",
        SoftwareSectionId.Gemini => "F1 M 12 2 C 14.2 2 15.8 4.0 17.2 7.2 L 21.1 16.5 C 22.1 19.1 21.4 22.0 18.8 22.0 C 17.3 22.0 16.3 21.0 15.7 19.6 C 14.6 16.9 13.5 14.8 12.0 14.8 C 10.5 14.8 9.4 16.9 8.3 19.6 C 7.7 21.0 6.7 22.0 5.2 22.0 C 2.6 22.0 1.9 19.1 2.9 16.5 L 6.8 7.2 C 8.2 4.0 9.8 2 12 2 Z",
        SoftwareSectionId.GeminiWeb => "M12,1 C13.5,8 16,10.5 23,12 C16,13.5 13.5,16 12,23 C10.5,16 8,13.5 1,12 C8,10.5 10.5,8 12,1Z",
        SoftwareSectionId.Allmodels => "F0 M 12 2.2 L 21.5 21 L 17.3 21 L 12 10.2 L 6.7 21 L 2.5 21 Z M 12 14.2 L 14.7 19.4 L 9.3 19.4 Z",
        _ => ""
    };

    public static Geometry? Geometry(SoftwareSectionId section)
    {
        if (GeometryCache.TryGetValue(section, out var cached)) return cached;
        var data = PathData(section);
        if (data.Length == 0) return null;
        try
        {
            var geometry = System.Windows.Media.Geometry.Parse(data);
            geometry.Freeze();
            GeometryCache[section] = geometry;
            return geometry;
        }
        catch
        {
            return null;
        }
    }

    public static Path? Icon(SoftwareSectionId section, Brush fill, double size = 14)
    {
        var geometry = Geometry(section);
        return geometry is null ? null : new Path
        {
            Data = geometry,
            Fill = fill,
            Stretch = Stretch.Uniform,
            Width = size,
            Height = size,
            SnapsToDevicePixels = true
        };
    }
}
