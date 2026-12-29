namespace UsageWidget;

public enum MiniHit
{
    Client,
    Caption,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

public readonly record struct MiniRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>Result of fitting the mini panel's content into its window without premature shrinking.</summary>
public readonly record struct MiniFit(double Scale, double BrandIconSize);

public static class MiniChrome
{
    public const double Grip = 6;
    public const double CaptionHeight = 32;
    public const double CaptionButtonWidth = 34;
    public const int CaptionButtonCount = 3;
    public const double CaptionButtonsWidth = CaptionButtonWidth * CaptionButtonCount;
    public const double HeaderActionWidth = 24;
    public const int HeaderActionCount = 3;
    public const double HeaderActionsWidth = HeaderActionWidth * HeaderActionCount;
    public const double PinWidth = 32;
    public const double GearWidth = 32;
    public const double LeftChromeWidth = PinWidth + GearWidth;
    /// <summary>Refresh / Settings buttons in the footer, next to the countdown.</summary>
    public const double FooterButtonWidth = 28;
    public const double FooterHeight = 24;
    public const double MinWidth = 240;
    public const double MinHeight = 200;
    public const double DefaultWidth = 280;
    /// <summary>Model logos at the default mini-panel size. Status and other-pool icons stay this size.</summary>
    public const double DesignIconSize = 18;
    /// <summary>
    /// Default mini-panel height. Must cover caption + four compact cards (Cursor, Grok Bot,
    /// Codex, Claude, including on-demand bars) + footer; 460 clipped the Codex card. Scale still uses
    /// <see cref="DesignHeight"/> from the measured content so a shorter saved window does not crop either.
    /// </summary>
    public const double DefaultHeight = 840;
    public const double ContentSlack = 4;
    /// <summary>Upper bound on uniform text/bar growth when the window has abundant extra space.</summary>
    public const double MaxUniformScale = 1.5;
    /// <summary>Share of extra vertical space allocated to uniform text/bar scaling before logos cap out (logos get the rest).</summary>
    public const double UniformGrowthShare = 0.4;
    /// <summary>Upper bound on rendered square logo size (matches native 96x96 PNG assets).</summary>
    public const double MaxLogoRenderedSize = 96;
    /// <summary>Maximum fraction of window width a square brand logo may occupy, preserving bar width.</summary>
    public const double MaxLogoWidthFraction = 0.22;

    public static double ContentHeight(double bodyAndFooterHeight) =>
        CaptionHeight + Math.Max(0, bodyAndFooterHeight) + ContentSlack;

    /// <summary>
    /// Computes uniform scale and layout brand-icon size from the window size and the content's
    /// actual base height (measured at <see cref="DefaultWidth"/> and <see cref="DesignIconSize"/>):
    /// <list type="bullet">
    /// <item>Only shrinks below 1× when <paramref name="windowWidth"/> &lt; <paramref name="designWidth"/>
    /// or <paramref name="windowHeight"/> &lt; <paramref name="baseContentHeight"/> (would overflow).</item>
    /// <item>When extra space is available, shares vertical growth between uniform text/bar scaling
    /// (<see cref="UniformGrowthShare"/>, up to <see cref="MaxUniformScale"/>) and the square brand
    /// logos (the primary share, up to <see cref="MaxLogoRenderedSize"/> and
    /// <see cref="MaxLogoWidthFraction"/> of window width).</item>
    /// <item>Once logos reach their cap, uniform scale continues up to <see cref="MaxUniformScale"/>
    /// into any remaining room on both axes; shrinking through empty whitespace below the capped
    /// content does not shrink any element until the window edge meets the content.</item>
    /// </list>
    /// </summary>
    public static MiniFit ComputeFit(
        double windowWidth,
        double windowHeight,
        double baseContentHeight,
        int logoCount,
        double designWidth = DefaultWidth,
        double designIconSize = DesignIconSize)
    {
        if (windowWidth <= 0 || windowHeight <= 0 || designWidth <= 0 || baseContentHeight <= 0)
            return new MiniFit(1, designIconSize);

        var widthRatio = windowWidth / designWidth;
        var heightRatio = windowHeight / baseContentHeight;
        var fit = Math.Min(widthRatio, heightRatio);
        if (fit < 1)
            return new MiniFit(fit, designIconSize);

        var maxScale = Math.Min(widthRatio, MaxUniformScale);
        if (logoCount > 0)
        {
            var maxLogoRendered = Math.Max(designIconSize, Math.Min(MaxLogoRenderedSize, windowWidth * MaxLogoWidthFraction));
            var extraHeight = windowHeight - baseContentHeight;
            var desiredScale = Math.Clamp(1 + (UniformGrowthShare * extraHeight) / baseContentHeight, 1, maxScale);
            var remainingHeight = Math.Max(0, windowHeight - desiredScale * baseContentHeight);
            var candidateRenderedLogo = desiredScale * designIconSize + remainingHeight / logoCount;

            if (candidateRenderedLogo <= maxLogoRendered)
            {
                return new MiniFit(desiredScale, Math.Max(designIconSize, candidateRenderedLogo / desiredScale));
            }

            var nonLogoBaseHeight = Math.Max(1, baseContentHeight - logoCount * designIconSize);
            var scaleVert = (windowHeight - logoCount * maxLogoRendered) / nonLogoBaseHeight;
            var scale = Math.Clamp(Math.Min(maxScale, scaleVert), 1, MaxUniformScale);
            var layoutIcon = Math.Max(designIconSize, maxLogoRendered / scale);
            return new MiniFit(scale, layoutIcon);
        }

        var textOnlyScale = Math.Clamp(fit, 1, MaxUniformScale);
        return new MiniFit(textOnlyScale, designIconSize);
    }

    /// <summary>
    /// Design box for uniform scale: at least the default window, and never shorter than the
    /// measured caption + cards + footer (so Codex cannot be clipped).
    /// </summary>
    public static double DesignHeight(double measuredContentHeight) =>
        Math.Max(DefaultHeight, Math.Max(0, measuredContentHeight));

    public static double UniformScale(double windowWidth, double windowHeight, double designWidth = DefaultWidth, double designHeight = DefaultHeight)
    {
        if (windowWidth <= 0 || windowHeight <= 0 || designWidth <= 0 || designHeight <= 0) return 1;
        return Math.Min(windowWidth / designWidth, windowHeight / designHeight);
    }

    /// <summary>
    /// Layout size of a model logo before the mini panel's uniform transform.
    /// A window no larger than the default box on either side keeps the design icon size; the
    /// panel's uniform scale shrinks those icons with the rest of the layout. Whenever either side
    /// grows beyond the default box, the layout icon grows with that larger side (divided by any
    /// uniform scale above 1, since uniform scale already enlarges design-size icons when both
    /// sides exceed default). Depends only on the window and the default box, so icon size cannot
    /// feed back into scale.
    /// </summary>
    public static double IconLayoutSize(
        double windowWidth,
        double windowHeight,
        double designWidth = DefaultWidth,
        double designHeight = DefaultHeight,
        double designIconSize = DesignIconSize)
    {
        if (windowWidth <= 0 || windowHeight <= 0 || designWidth <= 0 || designHeight <= 0) return designIconSize;
        var widthRatio = windowWidth / designWidth;
        var heightRatio = windowHeight / designHeight;
        var grow = Math.Max(widthRatio, heightRatio);
        if (grow <= 1) return designIconSize;
        var fit = Math.Min(widthRatio, heightRatio);
        return designIconSize * grow / Math.Max(1, fit);
    }

    public static MiniRect LayoutSize(double windowWidth, double windowHeight, double scale)
    {
        scale = Math.Max(scale, 1e-6);
        return new MiniRect(0, 0, windowWidth / scale, windowHeight / scale);
    }

    public static bool LayoutContains(MiniRect layout, double contentWidth, double contentHeight) =>
        layout.Width + 1e-6 >= contentWidth && layout.Height + 1e-6 >= contentHeight;

    public static MiniHit Hit(double x, double y, double width, double height, bool captionButtonsLive, double scale = 1)
    {
        if (width <= 0 || height <= 0) return MiniHit.Client;
        scale = scale <= 0 ? 1 : scale;
        var grip = Math.Min(Grip, Math.Min(width, height) / 3);
        var left = x < grip;
        var right = x >= width - grip;
        var top = y < grip;
        var bottom = y >= height - grip;
        if (top && left) return MiniHit.TopLeft;
        if (top && right) return MiniHit.TopRight;
        if (bottom && left) return MiniHit.BottomLeft;
        if (bottom && right) return MiniHit.BottomRight;
        if (left) return MiniHit.Left;
        if (right) return MiniHit.Right;
        if (top) return MiniHit.Top;
        if (bottom) return MiniHit.Bottom;
        var capH = CaptionHeight * scale;
        if (y >= 0 && y < capH)
        {
            // The title strip holds pin on the left, Group-by-limit + Refresh + Settings + hover-only
            // minimize / maximize / exit on the right. The outer grip stays a resize edge.
            var captionLeft = Math.Max(0, width - CaptionButtonsWidth * scale);
            var actionsLeft = Math.Max(PinWidth * scale, width - (CaptionButtonsWidth + HeaderActionsWidth) * scale);
            if (captionButtonsLive && x >= captionLeft) return MiniHit.Client;
            if (x >= actionsLeft && x < captionLeft) return MiniHit.Client;
            if (x >= grip && x < PinWidth * scale) return MiniHit.Client;
            return MiniHit.Caption;
        }
        return MiniHit.Client;
    }

    public static MiniRect Clamp(MiniRect placement, MiniRect workArea)
    {
        var maxW = Math.Max(1, workArea.Width);
        var maxH = Math.Max(1, workArea.Height);
        var width = placement.Width <= 0 ? DefaultWidth : placement.Width;
        var height = placement.Height <= 0 ? DefaultHeight : placement.Height;
        width = Math.Clamp(width, Math.Min(MinWidth, maxW), maxW);
        height = Math.Clamp(height, Math.Min(MinHeight, maxH), maxH);
        var left = placement.Left;
        var top = placement.Top;
        var maxLeft = workArea.Left + Math.Max(0, maxW - width);
        var maxTop = workArea.Top + Math.Max(0, maxH - height);
        left = Math.Clamp(left, workArea.Left, maxLeft);
        top = Math.Clamp(top, workArea.Top, maxTop);
        return new MiniRect(left, top, width, height);
    }
}
