namespace UsageWidget;

public enum TrayTaskbarEdge
{
    Bottom,
    Top,
    Left,
    Right
}

/// <summary>
/// Pins the tray glance popup to the work-area side of the taskbar. The anchor is
/// the icon center along that edge (or the cursor's coordinate along the edge when
/// the icon rect is not ready). The cursor's other axis never floats or flips the window.
/// </summary>
public static class TrayGlancePlacement
{
    public const double EdgePaddingDip = 10;

    public static MiniRect Place(
        double width,
        double height,
        MiniRect work,
        TrayTaskbarEdge edge,
        double anchor,
        double padding = EdgePaddingDip)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        padding = Math.Max(0, padding);
        double left;
        double top;
        switch (edge)
        {
            case TrayTaskbarEdge.Top:
                top = work.Top + padding;
                left = anchor - width / 2;
                break;
            case TrayTaskbarEdge.Left:
                left = work.Left + padding;
                top = anchor - height / 2;
                break;
            case TrayTaskbarEdge.Right:
                left = work.Right - padding - width;
                top = anchor - height / 2;
                break;
            default:
                top = work.Bottom - padding - height;
                left = anchor - width / 2;
                break;
        }
        var minLeft = work.Left + padding;
        var maxLeft = Math.Max(minLeft, work.Right - padding - width);
        var minTop = work.Top + padding;
        var maxTop = Math.Max(minTop, work.Bottom - padding - height);
        left = Math.Clamp(left, minLeft, maxLeft);
        top = Math.Clamp(top, minTop, maxTop);
        return new MiniRect(left, top, width, height);
    }

    public static TrayTaskbarEdge EdgeOfIcon(MiniRect work, MiniRect icon)
    {
        var cx = icon.Left + icon.Width / 2;
        var cy = icon.Top + icon.Height / 2;
        if (cy >= work.Bottom) return TrayTaskbarEdge.Bottom;
        if (cy <= work.Top) return TrayTaskbarEdge.Top;
        if (cx <= work.Left) return TrayTaskbarEdge.Left;
        if (cx >= work.Right) return TrayTaskbarEdge.Right;
        var bottom = work.Bottom - cy;
        var top = cy - work.Top;
        var left = cx - work.Left;
        var right = work.Right - cx;
        if (bottom <= top && bottom <= left && bottom <= right) return TrayTaskbarEdge.Bottom;
        if (top <= left && top <= right) return TrayTaskbarEdge.Top;
        if (left <= right) return TrayTaskbarEdge.Left;
        return TrayTaskbarEdge.Right;
    }

    public static TrayTaskbarEdge EdgeFromInset(MiniRect monitor, MiniRect work)
    {
        var top = Math.Max(0, work.Top - monitor.Top);
        var left = Math.Max(0, work.Left - monitor.Left);
        var bottom = Math.Max(0, monitor.Bottom - work.Bottom);
        var right = Math.Max(0, monitor.Right - work.Right);
        if (bottom >= top && bottom >= left && bottom >= right && bottom > 0) return TrayTaskbarEdge.Bottom;
        if (top >= left && top >= right && top > 0) return TrayTaskbarEdge.Top;
        if (left >= right && left > 0) return TrayTaskbarEdge.Left;
        if (right > 0) return TrayTaskbarEdge.Right;
        return TrayTaskbarEdge.Bottom;
    }

    public static bool IsInsideWork(MiniRect work, MiniRect icon) =>
        icon.Width > 0 && icon.Height > 0
        && icon.Left >= work.Left && icon.Right <= work.Right
        && icon.Top >= work.Top && icon.Bottom <= work.Bottom;

    /// <summary>
    /// Places the popup inside <paramref name="work"/> without overlapping <paramref name="avoid"/>
    /// (such as the expanded taskbar overflow flyout when the icon is inside the work area).
    /// Tries the side away from the nearest taskbar edge first, then the other sides.
    /// </summary>
    public static MiniRect PlaceOutside(
        double width,
        double height,
        MiniRect work,
        MiniRect avoid,
        double anchorX,
        double anchorY,
        TrayTaskbarEdge preferredEdge,
        double padding = EdgePaddingDip)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        padding = Math.Max(0, padding);
        var minLeft = work.Left + padding;
        var maxLeft = Math.Max(minLeft, work.Right - padding - width);
        var minTop = work.Top + padding;
        var maxTop = Math.Max(minTop, work.Bottom - padding - height);

        double clampedX = Math.Clamp(anchorX - width / 2, minLeft, maxLeft);
        double clampedY = Math.Clamp(anchorY - height / 2, minTop, maxTop);

        var aboveTop = avoid.Top - padding - height;
        var belowTop = avoid.Bottom + padding;
        var leftLeft = avoid.Left - padding - width;
        var rightLeft = avoid.Right + padding;

        var order = preferredEdge switch
        {
            TrayTaskbarEdge.Top => new[] { 1, 2, 3, 0 },
            TrayTaskbarEdge.Left => new[] { 3, 0, 1, 2 },
            TrayTaskbarEdge.Right => new[] { 2, 0, 1, 3 },
            _ => new[] { 0, 2, 3, 1 }
        };

        foreach (var dir in order)
        {
            switch (dir)
            {
                case 0 when aboveTop >= minTop:
                    return new MiniRect(clampedX, aboveTop, width, height);
                case 1 when belowTop <= maxTop:
                    return new MiniRect(clampedX, belowTop, width, height);
                case 2 when leftLeft >= minLeft:
                    return new MiniRect(leftLeft, clampedY, width, height);
                case 3 when rightLeft <= maxLeft:
                    return new MiniRect(rightLeft, clampedY, width, height);
            }
        }

        var fallbackAnchor = preferredEdge is TrayTaskbarEdge.Left or TrayTaskbarEdge.Right ? anchorY : anchorX;
        return Place(width, height, work, preferredEdge, fallbackAnchor, padding);
    }

    /// <summary>
    /// Extra pixels around the tray icon for subpixel rounding. Small enough that adjacent
    /// taskbar or overflow-flyout icons do not keep the popup open.
    /// </summary>
    public const double IconSlopPx = 2;

    /// <summary>
    /// Fallback radius when the icon rectangle cannot be queried from Shell.
    /// </summary>
    public const double IconLeaveSlopPx = 16;

    /// <summary>
    /// True only while the pointer is over the tray icon (plus <see cref="IconSlopPx"/>).
    /// The popup and the gap between the popup and the icon do not keep it open.
    /// </summary>
    public static bool PointerOverIcon(MiniRect icon, double x, double y, double slop = IconSlopPx)
    {
        if (icon.Width <= 0 || icon.Height <= 0) return false;
        slop = Math.Max(0, slop);
        return x >= icon.Left - slop && x < icon.Right + slop
            && y >= icon.Top - slop && y < icon.Bottom + slop;
    }

    /// <summary>True while the pointer is over the glance popup window (plus small rounding slop).</summary>
    public static bool PointerOverPopup(MiniRect popup, double x, double y, double slop = IconSlopPx) =>
        PointerOverIcon(popup, x, y, slop);

    /// <summary>
    /// True while the pointer is in the direct gap/corridor between <paramref name="icon"/>
    /// and <paramref name="popup"/> so moving straight from the icon onto the popup keeps it open.
    /// </summary>
    public static bool PointerInBridge(MiniRect icon, MiniRect popup, double x, double y, double slop = 4)
    {
        if (icon.Width <= 0 || icon.Height <= 0 || popup.Width <= 0 || popup.Height <= 0) return false;
        slop = Math.Max(0, slop);
        var minX = Math.Min(icon.Left, popup.Left) - slop;
        var maxX = Math.Max(icon.Right, popup.Right) + slop;
        var minY = Math.Min(icon.Top, popup.Top) - slop;
        var maxY = Math.Max(icon.Bottom, popup.Bottom) + slop;

        // Vertical corridor (popup above or below icon).
        if (popup.Bottom <= icon.Top && x >= minX && x < maxX && y >= popup.Bottom - slop && y <= icon.Top + slop)
            return true;
        if (popup.Top >= icon.Bottom && x >= minX && x < maxX && y >= icon.Bottom - slop && y <= popup.Top + slop)
            return true;
        // Horizontal corridor (popup left or right of icon).
        if (popup.Right <= icon.Left && y >= minY && y < maxY && x >= popup.Right - slop && x <= icon.Left + slop)
            return true;
        if (popup.Left >= icon.Right && y >= minY && y < maxY && x >= icon.Right - slop && x <= popup.Left + slop)
            return true;
        return false;
    }

    /// <summary>
    /// True while the pointer is still on the tray icon that produced <paramref name="anchorX"/> and <paramref name="anchorY"/>.
    /// Those coordinates come from a hover message, so they are on the icon. Leaving the icon moves farther than <paramref name="slop"/>.
    /// </summary>
    public static bool PointerStillOnIcon(double x, double y, double anchorX, double anchorY, double slop = IconLeaveSlopPx)
    {
        slop = Math.Max(0, slop);
        return Math.Abs(x - anchorX) <= slop && Math.Abs(y - anchorY) <= slop;
    }

}
