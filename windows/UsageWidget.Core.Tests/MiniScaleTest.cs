using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class MiniScaleTest
{
    [Fact]
    public void WideWindowKeepsDesignHeightSoBarsCanStretch()
    {
        var scale = MiniChrome.UniformScale(MiniChrome.DefaultWidth * 2, MiniChrome.DefaultHeight);
        Assert.Equal(1, scale);
        var layout = MiniChrome.LayoutSize(MiniChrome.DefaultWidth * 2, MiniChrome.DefaultHeight, scale);
        Assert.Equal(MiniChrome.DefaultWidth * 2, layout.Width);
        Assert.Equal(MiniChrome.DefaultHeight, layout.Height);
    }

    [Fact]
    public void TallWindowKeepsDesignWidth()
    {
        var scale = MiniChrome.UniformScale(MiniChrome.DefaultWidth, MiniChrome.DefaultHeight * 2);
        Assert.Equal(1, scale);
        var layout = MiniChrome.LayoutSize(MiniChrome.DefaultWidth, MiniChrome.DefaultHeight * 2, scale);
        Assert.Equal(MiniChrome.DefaultWidth, layout.Width);
        Assert.Equal(MiniChrome.DefaultHeight * 2, layout.Height);
    }

    [Fact]
    public void SmallWindowScalesUniformlyToFitWithoutCropping()
    {
        var scale = MiniChrome.UniformScale(MiniChrome.DefaultWidth / 2, MiniChrome.DefaultHeight / 2);
        Assert.Equal(0.5, scale);
        var layout = MiniChrome.LayoutSize(MiniChrome.DefaultWidth / 2, MiniChrome.DefaultHeight / 2, scale);
        Assert.Equal(MiniChrome.DefaultWidth, layout.Width);
        Assert.Equal(MiniChrome.DefaultHeight, layout.Height);
    }

    [Fact]
    public void CaptionHitRegionScalesWithContent()
    {
        Assert.Equal(MiniHit.Client, MiniChrome.Hit(20, 20, 280, 400, false, scale: 0.5));
        Assert.Equal(MiniHit.Caption, MiniChrome.Hit(40, 10, 280, 400, false, scale: 0.5));
        Assert.Equal(MiniHit.Client, MiniChrome.Hit(250, 10, 280, 400, true, scale: 0.5));
        // No gear in the title strip any more: the top-right is drag area until the window buttons show.
        Assert.Equal(MiniHit.Caption, MiniChrome.Hit(268, 10, 280, 400, false, scale: 0.5));
        Assert.Equal(MiniHit.Client, MiniChrome.Hit(268, 10, 280, 400, true, scale: 0.5));
    }

    [Fact]
    public void ContentHeightAddsCaptionAndSlack()
    {
        Assert.Equal(MiniChrome.CaptionHeight + MiniChrome.ContentSlack, MiniChrome.ContentHeight(0));
        Assert.Equal(MiniChrome.CaptionHeight + 400 + MiniChrome.ContentSlack, MiniChrome.ContentHeight(400));
    }

    [Fact]
    public void DesignHeightNeverShorterThanMeasuredCardsAndFooter()
    {
        Assert.Equal(MiniChrome.DefaultHeight, MiniChrome.DesignHeight(0));
        Assert.Equal(MiniChrome.DefaultHeight, MiniChrome.DesignHeight(MiniChrome.DefaultHeight - 40));
        Assert.Equal(MiniChrome.DefaultHeight + 100, MiniChrome.DesignHeight(MiniChrome.DefaultHeight + 100));
    }

    [Fact]
    public void ShortWindowStillLayoutsTheFullCodexStack()
    {
        // Saved/default-old 460-tall window with three cards that measure ~640 including caption.
        const double contentW = MiniChrome.DefaultWidth;
        const double contentH = 640;
        const double windowW = MiniChrome.DefaultWidth;
        const double windowH = 460;
        var designH = MiniChrome.DesignHeight(contentH);
        var scale = MiniChrome.UniformScale(windowW, windowH, contentW, designH);
        var layout = MiniChrome.LayoutSize(windowW, windowH, scale);
        Assert.True(MiniChrome.LayoutContains(layout, contentW, contentH));
        Assert.Equal(windowH, layout.Height * scale, 6);
        Assert.True(layout.Height >= contentH);
        Assert.True(scale < 1);
    }

    [Fact]
    public void IconsStayDesignSizeAtTheDefaultWindow()
    {
        Assert.Equal(MiniChrome.DesignIconSize, MiniChrome.IconLayoutSize(MiniChrome.DefaultWidth, MiniChrome.DefaultHeight));
    }

    [Fact]
    public void IconsKeepDesignLayoutSizeOnASmallWindow()
    {
        Assert.Equal(MiniChrome.DesignIconSize, MiniChrome.IconLayoutSize(MiniChrome.DefaultWidth / 2, MiniChrome.DefaultHeight / 2));
        Assert.Equal(MiniChrome.DesignIconSize, MiniChrome.IconLayoutSize(MiniChrome.DefaultWidth / 2, MiniChrome.DefaultHeight));
    }

    [Fact]
    public void IconsGrowWhenOnlyTheWindowWidthGrows()
    {
        Assert.Equal(MiniChrome.DesignIconSize * 2, MiniChrome.IconLayoutSize(MiniChrome.DefaultWidth * 2, MiniChrome.DefaultHeight));
    }

    [Fact]
    public void IconsGrowWhenOnlyTheWindowHeightGrows()
    {
        Assert.Equal(MiniChrome.DesignIconSize * 2, MiniChrome.IconLayoutSize(MiniChrome.DefaultWidth, MiniChrome.DefaultHeight * 2));
    }

    [Fact]
    public void IconsKeepDesignLayoutSizeWhenBothSidesGrowTogether()
    {
        Assert.Equal(MiniChrome.DesignIconSize, MiniChrome.IconLayoutSize(MiniChrome.DefaultWidth * 2, MiniChrome.DefaultHeight * 2));
    }

    [Fact]
    public void IconsStillGrowWhenWideWindowIsSlightlyShorterThanDefaultHeight()
    {
        // E.g. 1080p at 125% DPI where max work-area height is 816 DIP (< DefaultHeight 840).
        var layout = MiniChrome.IconLayoutSize(MiniChrome.DefaultWidth * 1.5, MiniChrome.DefaultHeight - 24);
        Assert.Equal(MiniChrome.DesignIconSize * 1.5, layout, 6);
        var scale = MiniChrome.UniformScale(MiniChrome.DefaultWidth * 1.5, MiniChrome.DefaultHeight - 24);
        Assert.True(layout * scale > MiniChrome.DesignIconSize);
    }

    [Fact]
    public void DefaultHeightCoversThreeCompactCards()
    {
        // 460 clipped Codex at 1:1. New default must be tall enough that a typical
        // signed-in stack (caption + Cursor + Grok + Codex + countdown) is not cropped.
        Assert.True(MiniChrome.DefaultHeight >= 660);
        var typical = MiniChrome.ContentHeight(500);
        Assert.True(MiniChrome.DesignHeight(typical) >= typical);
    }

    [Fact]
    public void ComputeFit_ClosingWhitespaceVerticallyDoesNotShrinkElements()
    {
        // Two visible services (~260 DIP base height) in a tall wide window like BigBoy (592x858).
        const double baseHeight = 260;
        const int logos = 2;
        var tall = MiniChrome.ComputeFit(592, 858, baseHeight, logos);
        var medium = MiniChrome.ComputeFit(592, 560, baseHeight, logos);

        Assert.Equal(tall.Scale, medium.Scale, 6);
        Assert.Equal(tall.BrandIconSize, medium.BrandIconSize, 6);
        Assert.Equal(MiniChrome.MaxUniformScale, tall.Scale, 6);
        Assert.Equal(MiniChrome.MaxLogoRenderedSize, tall.BrandIconSize * tall.Scale, 6);
    }

    [Fact]
    public void ComputeFit_OnlyShrinksBelowOneWhenContentWouldOverflow()
    {
        const double baseHeight = 260;
        const int logos = 2;

        // Above base height: scale never drops below 1 even when height < DefaultHeight (840).
        var snug = MiniChrome.ComputeFit(592, 260, baseHeight, logos);
        Assert.Equal(1, snug.Scale, 6);
        Assert.Equal(MiniChrome.DesignIconSize, snug.BrandIconSize, 6);

        // Below base height: would overflow vertically, so shrinks just enough to fit.
        var shortWin = MiniChrome.ComputeFit(592, 200, baseHeight, logos);
        Assert.Equal(200.0 / baseHeight, shortWin.Scale, 6);
        Assert.Equal(MiniChrome.DesignIconSize, shortWin.BrandIconSize, 6);

        // Narrower than DefaultWidth: would overflow horizontally, so shrinks uniformly.
        var narrowWin = MiniChrome.ComputeFit(240, 400, baseHeight, logos);
        Assert.Equal(240.0 / MiniChrome.DefaultWidth, narrowWin.Scale, 6);
        Assert.Equal(MiniChrome.DesignIconSize, narrowWin.BrandIconSize, 6);
    }

    [Fact]
    public void ComputeFit_GrowsBothTextAndLogosIntoExtraSpaceWithoutOverflowing()
    {
        const double baseHeight = 260;
        const int logos = 2;

        // +80 DIP extra height grows both uniform scale (text/bars) and square logos (more prominently),
        // filling the exact window height without overflowing.
        var fit = MiniChrome.ComputeFit(592, 340, baseHeight, logos);
        Assert.True(fit.Scale > 1.1);
        Assert.True(fit.BrandIconSize * fit.Scale > MiniChrome.DesignIconSize * fit.Scale * 1.8);

        // Rendered content height never overflows across a sweep of heights.
        foreach (var h in new double[] { 200, 260, 300, 340, 416, 450, 528, 600, 858 })
        {
            var f = MiniChrome.ComputeFit(592, h, baseHeight, logos);
            var renderedHeight = f.Scale * (baseHeight + logos * (f.BrandIconSize - MiniChrome.DesignIconSize));
            Assert.True(renderedHeight <= h + 1e-6, $"Overflow at height {h}: rendered {renderedHeight}");
        }
    }

    [Fact]
    public void ComputeFit_CapsLogoWidthOnNarrowWindow()
    {
        const double baseHeight = 260;
        var fit = MiniChrome.ComputeFit(MiniChrome.DefaultWidth, 800, baseHeight, logoCount: 2);
        Assert.Equal(1, fit.Scale, 6);
        Assert.Equal(MiniChrome.DefaultWidth * MiniChrome.MaxLogoWidthFraction, fit.BrandIconSize, 6);
    }
}
