namespace UsageWidget;

public sealed record GlanceLine(
    string Label,
    int UsedPercent,
    double? ExpectedUsedPercent = null,
    bool IsCapBar = false,
    string? GroupTitle = null,
    bool ShortWindow = false,
    string? ResetHint = null,
    SoftwareSectionId Section = default,
    string? DisplayTitle = null,
    WidgetStatusIcon StatusIcon = WidgetStatusIcon.None,
    bool StatusFirst = false,
    bool ShowBrandIcon = true,
    bool ShowStatusIcon = true,
    bool IsOtherPool = false,
    string? BarTooltip = null,
    string? OtherTooltip = null)
{
    public string UsedLabel => $"{UsedPercent}% used";
}

public sealed record GlanceModel(IReadOnlyList<GlanceLine> Lines, string? EmptyMessage)
{
    public bool IsEmpty => Lines.Count == 0;

    public bool Equals(GlanceModel? other) =>
        other is not null &&
        EmptyMessage == other.EmptyMessage &&
        Lines.SequenceEqual(other.Lines);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(EmptyMessage);
        foreach (var line in Lines) hash.Add(line);
        return hash.ToHashCode();
    }
}

public static class GlanceUsage
{
    public const int TooltipMaxChars = 127;

    public static GlanceModel From(
        UsageSnapshot snapshot,
        long nowMs,
        bool showCursorOnDemand = true,
        bool showGrokOnDemand = true,
        IReadOnlySet<string>? hiddenBars = null,
        IReadOnlyList<SoftwareSectionId>? sectionOrder = null,
        bool groupByLimit = false,
        bool onlyUsageRemaining = false) =>
        From(snapshot, nowMs, new WidgetDisplay(
            ShowCursorOnDemand: showCursorOnDemand,
            ShowGrokOnDemand: showGrokOnDemand,
            OnlyUsageRemaining: onlyUsageRemaining,
            GroupByLimit: groupByLimit,
            HiddenWidgetBars: hiddenBars,
            WidgetSectionOrder: sectionOrder));

    public static GlanceModel From(UsageSnapshot snapshot, long nowMs, WidgetDisplay display, PaceRates? rates = null)
    {
        var rows = WidgetRows.For(snapshot, display, rates ?? new PaceRates(), nowMs);
        var lines = new List<GlanceLine>();
        string? groupTitle = null;
        WidgetRow.Heading? pendingBrand = null;
        foreach (var row in rows)
        {
            if (row is WidgetRow.Heading { Software: false } heading)
            {
                groupTitle = heading.Title;
                pendingBrand = null;
                continue;
            }
            if (row is WidgetRow.Heading { Software: true } brandHeading)
            {
                pendingBrand = brandHeading;
                continue;
            }

            if (row is not WidgetRow.Meter bar || bar.Value.DisplayUsedPercent is not { } used)
                continue;

            var meter = bar.Value;
            var expected = bar.ExpectedUsedPercent;
            var resetHint = WidgetRows.EffectiveResetAt(meter, nowMs) is { } resetAt
                ? NyTime.FormatResetDateTime(resetAt, nowMs)
                : null;
            var showBrand = pendingBrand is not null;
            var showStatus = !bar.StatusFirst && bar.ShowStatusIcon;
            pendingBrand = null;
            lines.Add(new GlanceLine(Label(bar.Section, meter), used, expected, meter.IsCapBar, groupTitle,
                LimitGrouping.Classify(meter) == LimitKind.Short, resetHint, bar.Section, bar.Title, bar.StatusIcon,
                bar.StatusFirst, showBrand, showStatus, bar.IsOtherPool, bar.BarTooltip, bar.OtherTooltip));
        }

        var emptyMessage = display.OnlyUsageRemaining ? "No visible limits" : "No usage data";
        return new GlanceModel(lines, lines.Count == 0 ? emptyMessage : null);
    }

    public static string Tooltip(GlanceModel model)
    {
        if (model.EmptyMessage is { } empty) return Truncate(empty, TooltipMaxChars);
        var text = string.Join(" · ", model.Lines.Select(l => $"{l.Label} {l.UsedPercent}%"));
        return Truncate(text, TooltipMaxChars);
    }

    public static string Label(SoftwareSectionId section, UsageMeter meter) => meter.Id switch
    {
        "cursor.models" => "Cursor Models",
        "cursor.other" => "Cursor Other",
        "cursor.on_demand" => "Cursor On-demand",
        "cursor.grok_bot" => "Grok Bot",
        "cursor.grok_on_demand" => "Grok On-demand",
        "openai.five_hour" => "Codex 5-hour",
        "openai.weekly" => "Codex Weekly",
        "openai.thirty_day" => "Codex 30-day",
        "openai.code_review" => "Codex code review",
        ClaudeMeterIds.FiveHour => "Claude Session",
        ClaudeMeterIds.Weekly => "Claude Weekly",
        ClaudeMeterIds.WeeklyOpus => "Claude Opus",
        ClaudeMeterIds.WeeklySonnet => "Claude Sonnet",
        AllmodelsMeterIds.Credits => "Allmodels",
        _ when section == SoftwareSectionId.Gemini => meter.Title,
        _ => string.IsNullOrWhiteSpace(meter.Title) ? section.Title() : $"{section.Title()} {meter.Title}"
    };

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max) return text;
        if (max <= 1) return text[..Math.Max(0, max)];
        return text[..(max - 1)] + "…";
    }
}
