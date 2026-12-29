namespace UsageWidget;

public enum WidgetStatusIcon
{
    None,
    FiveHour,
    LongCalendar
}

/// <summary>One line of the glance widget (mini panel) and its preview. Mirrors Android <c>WidgetRow</c>.</summary>
public abstract record WidgetRow
{
    private WidgetRow() { }

    public sealed record Heading(string Title, bool Software = false, SoftwareSectionId? Section = null, string? AccessibilityLabel = null,
        WidgetStatusIcon StatusIcon = WidgetStatusIcon.None, bool StatusFirst = false, bool ShowStatusIcon = false) : WidgetRow;

    /// <summary>
    /// Compact reset caption, e.g. <c>Wed 1 PM · 1d 15h · [1] 12/10</c>: <paramref name="Label"/> (Plan, a spent
    /// 5-hour bar's name), the clock, the live countdown, then any manual-reset <paramref name="Credits"/>.
    /// </summary>
    public sealed record Reset(long At, string? Label = null, bool Indented = false, string? Credits = null) : WidgetRow
    {
        public string Title => Label is null ? NyTime.FormatResetTime(At) : $"{Label} {NyTime.FormatResetTime(At)}";
    }

    /// <summary><paramref name="ExpectedUsedPercent"/> is the even-pace marker; null for spending caps and unknown windows.</summary>
    public sealed record Meter(SoftwareSectionId Section, UsageMeter Value, string Title, bool Stale, bool Indented,
        long? SlackMs = null, int? WindowsNeeded = null, double? ExpectedUsedPercent = null,
        WidgetStatusIcon StatusIcon = WidgetStatusIcon.None,
        bool StatusFirst = false,
        bool ShowBrandIcon = true,
        bool ShowStatusIcon = true,
        bool IsOtherPool = false,
        string BarTooltip = "",
        string? OtherTooltip = null) : WidgetRow;

    /// <summary>Tappable warn row. <paramref name="WithSuffix"/> adds <c>· Sign in</c>; a section notice shows as is.</summary>
    public sealed record SignIn(string Title, ProviderId Provider, bool WithSuffix = true) : WidgetRow
    {
        public string Text => WithSuffix ? $"{Title} {WidgetRows.Delimiter} Sign in" : Title;
    }

    public sealed record Message(string Text) : WidgetRow;
}

/// <summary>Display settings that shape the widget rows (mirrors Android <c>DisplayPreferences</c>).</summary>
public sealed record WidgetDisplay(
    bool ShowCursorOnDemand = true,
    bool ShowGrokOnDemand = true,
    bool OnlyUsageRemaining = false,
    bool GroupByLimit = false,
    IReadOnlySet<string>? HiddenWidgetBars = null,
    IReadOnlyList<SoftwareSectionId>? WidgetSectionOrder = null,
    bool KeepResetTimes = false,
    bool ShortLimitsFirst = false);

/// <summary>
/// Everything the mini panel lists, built the same way as the Android home-screen widget
/// (<c>widgetRowsFor</c> / <c>widgetRows</c>): quota bars only, one compact reset caption under a run
/// of bars with the same reset (with manual-reset credits inline), slack and 5-hour window count on each
/// weekly bar, plan resets, and sign-in or notice rows.
/// The dashboard preview renders these rows too, so it always matches the mini panel.
/// </summary>
public static class WidgetRows
{
    /// <summary>On-demand toggles, per-bar visibility, software order, the usage-left filter, then <see cref="Build"/>.</summary>
    public static IReadOnlyList<WidgetRow> For(UsageSnapshot snapshot, WidgetDisplay display, PaceRates rates, long nowMs)
    {
        var usage = UsageSections.From(snapshot, nowMs);
        var sections = UsageRemaining.Apply(
            WidgetBars.Apply(
                OnDemandDisplay.Apply(usage, display.ShowCursorOnDemand, display.ShowGrokOnDemand),
                display.HiddenWidgetBars,
                display.WidgetSectionOrder,
                display.ShowCursorOnDemand,
                display.ShowGrokOnDemand),
            enabled: display.OnlyUsageRemaining,
            dropSpentCards: true,
            keepResetTimes: display.KeepResetTimes);
        return Build(sections, nowMs, display.GroupByLimit, pacingSections: usage, rates: rates,
            shortLimitsFirst: display.ShortLimitsFirst);
    }

    public static IReadOnlyList<WidgetRow> Build(
        IReadOnlyList<SoftwareSection> sections,
        long nowMs,
        bool groupByLimit = false,
        IReadOnlyList<SoftwareSection>? pacingSections = null,
        PaceRates? rates = null,
        bool shortLimitsFirst = false)
    {
        var rows = new List<WidgetRow>();
        var paceRates = rates ?? new PaceRates();
        var visible = sections
            .Select(s => s with { Meters = s.MeterList.Where(m => m.HasUsageBar || m.SpentShortWindow).ToList() })
            .ToList();
        // Every weekly bar with a 5-hour partner gets its own slack and window count, from the
        // unfiltered sections so a hidden 5-hour bar still counts.
        var pacingByMeter = new Dictionary<string, PacingResult>();
        foreach (var section in pacingSections ?? sections)
        {
            foreach (var weeklyId in PacingPlanner.WeeklyMeterIds(section.Id))
            {
                if (PacingPlanner.ForWeeklyMeter(section, weeklyId, nowMs, paceRates) is { Kind: PaceKind.FiveAndWeekly } pacing)
                    pacingByMeter[weeklyId] = pacing;
            }
        }

        if (groupByLimit)
        {
            var creditMeterBySection = visible.ToDictionary(s => s.Id, s => CreditMeterId(s, nowMs));
            var sectionsById = sections.ToDictionary(s => s.Id);
            foreach (var group in LimitGrouping.Group(visible, nowMs, shortLimitsFirst, paceRates.Usable))
            {
                var groupMeters = group.Entries.SelectMany(e => e.Meters).ToList();
                var lengths = groupMeters.Select(LimitGrouping.WindowLengthMs).Distinct().ToList();
                var window = lengths.Count == 1 ? lengths[0] switch
                {
                    5L * 3_600_000 => "5hr",
                    24L * 3_600_000 => "Daily",
                    7L * 24 * 3_600_000 => "Weekly",
                    _ => null
                } : null;
                if (groupMeters.Count > 0)
                {
                    WidgetRow.Heading heading;
                    if (group.Kind == LimitKind.Short && window == "Daily")
                        heading = new WidgetRow.Heading("Daily", AccessibilityLabel: "Daily limits");
                    else if (group.Kind == LimitKind.Short)
                        heading = new WidgetRow.Heading(HeadingFiveHourLimits, AccessibilityLabel: HeadingFiveHourLimits);
                    else if (group.Kind == LimitKind.Long)
                        heading = new WidgetRow.Heading(HeadingLongLimits, AccessibilityLabel: HeadingLongLimits);
                    else
                        heading = new WidgetRow.Heading(group.Kind.Title(), AccessibilityLabel: group.Kind.Title());
                    rows.Add(heading);
                }
                foreach (var entry in group.Entries)
                {
                    var section = sectionsById[entry.Section.Id];
                    var creditMeter = creditMeterBySection[section.Id];
                    AddSection(rows, section, entry.Meters, window, entry.Primary, group.Kind, pacingByMeter, nowMs, paceRates.Usable, creditMeter,
                        showCredits: creditMeter is null ? entry.Primary : entry.Meters.Any(m => m.Id == creditMeter));
                }
            }
        }
        else
        {
            for (var i = 0; i < sections.Count; i++)
                AddSection(rows, sections[i], visible[i].MeterList, null, primary: true, groupKind: null, pacingByMeter, nowMs, paceRates.Usable,
                    CreditMeterId(visible[i], nowMs));
        }

        ConsolidateIconRails(rows, groupByLimit);

        var signInProviders = new HashSet<ProviderId>();
        foreach (var section in visible)
        {
            if (section.Status is ProviderStatus.Unsigned or ProviderStatus.NeedsSignIn)
            {
                if (signInProviders.Add(section.SignInProvider))
                {
                    var title = section.SignInProvider == ProviderId.Cursor ? "Cursor" : section.Id.Title();
                    rows.Add(new WidgetRow.SignIn(title, section.SignInProvider));
                }
            }
            else if (!string.IsNullOrWhiteSpace(section.Notice) && section.Status == ProviderStatus.Ok)
                // e.g. Gemini asking to sign in again so its own pools can load (Android 1.7.15).
                rows.Add(new WidgetRow.SignIn(section.Notice!, section.SignInProvider, WithSuffix: false));
            else if (section.MeterList.Count == 0 && section.Status == ProviderStatus.Error)
                rows.Add(new WidgetRow.Message($"{section.Id.Title()} unavailable"));
            else if (section.MeterList.Count == 0 && section.Status == ProviderStatus.Loading)
                rows.Add(new WidgetRow.Message($"{section.Id.Title()} loading"));
        }
        if (rows.Count == 0) rows.Add(new WidgetRow.Message("No visible limits"));
        return rows;
    }

    /// <summary>Quiet separator between values on one widget line (Android <c>WIDGET_DELIMITER</c>).</summary>
    public const string Delimiter = "·";
    public const string HeadingFiveHourLimits = "5hr Limits";
    public const string HeadingLongLimits = "Long Limits";

    public static bool IsOtherPoolMeter(string meterId) =>
        meterId is "cursor.other" or "gemini.3p-5h" or "gemini.3p-weekly";

    public static string OtherPoolTooltip(string meterId) =>
        meterId == "cursor.other" ? "Other models (non-Cursor)" : "3rd-party models (Claude / GPT)";

    public static string BrandTooltip(SoftwareSectionId section) => section switch
    {
        SoftwareSectionId.Cursor => "Cursor",
        SoftwareSectionId.GrokBot => "Grok Bot (xAI)",
        SoftwareSectionId.Codex => "Codex (OpenAI)",
        SoftwareSectionId.Claude => "Claude (Anthropic)",
        SoftwareSectionId.Gemini => "Gemini (Antigravity)",
        SoftwareSectionId.GeminiWeb => "Gemini (Web)",
        SoftwareSectionId.Allmodels => "Allmodels",
        _ => section.Title()
    };

    public static string? StatusIconTooltip(WidgetStatusIcon icon) => icon switch
    {
        WidgetStatusIcon.FiveHour => "5-hour session",
        WidgetStatusIcon.LongCalendar => "Long limit (weekly / monthly)",
        _ => null
    };

    private static string BuildBarTooltip(
        SoftwareSectionId section,
        UsageMeter meter,
        bool stale,
        bool isShort,
        bool isActiveShort,
        long? effectiveReset,
        PacingResult? pace)
    {
        var pool = meter.Id switch
        {
            "cursor.models" => "Cursor Models",
            "cursor.other" => "Cursor Other models",
            "cursor.on_demand" => "Cursor On-demand",
            "cursor.grok_bot" => "Grok Bot Weekly",
            "cursor.grok_on_demand" => "Grok Bot On-demand",
            "openai.five_hour" => "Codex 5-hour",
            "openai.weekly" => "Codex Weekly",
            "openai.thirty_day" => "Codex 30-day",
            "openai.code_review" => "Codex Code review",
            ClaudeMeterIds.FiveHour => "Claude 5-hour",
            ClaudeMeterIds.Weekly => "Claude Weekly",
            ClaudeMeterIds.WeeklySonnet => "Claude Sonnet Weekly",
            ClaudeMeterIds.WeeklyOpus => "Claude Opus Weekly",
            "gemini.gemini-5h" => "Antigravity Gemini 5-hour",
            "gemini.gemini-weekly" => "Antigravity Gemini Weekly",
            "gemini.3p-5h" => "Antigravity 3rd-party 5-hour",
            "gemini.3p-weekly" => "Antigravity 3rd-party Weekly",
            "gemini.argon-weekly" => "Antigravity Argon Weekly",
            GeminiWebMeterIds.FiveHour => "Gemini Web 5-hour",
            GeminiWebMeterIds.Weekly => "Gemini Web Weekly",
            AllmodelsMeterIds.Credits => string.IsNullOrWhiteSpace(meter.Title) ? "Allmodels" : $"Allmodels {Delimiter} {meter.Title}",
            _ => string.IsNullOrWhiteSpace(meter.Title) ? section.Title() : $"{section.Title()} {meter.Title}"
        };
        var parts = new List<string> { pool };
        if (meter.DisplayUsedPercent is { } pct)
            parts.Add((stale ? "~" : "") + $"{pct}% used");
        if (isShort)
            parts.Add(isActiveShort ? "Active" : "Idle");
        if (pace is not null) parts.Add(PacingPlanner.FormatSlackWithWindows(pace.SlackMs, pace.WindowsNeeded));
        if (effectiveReset is { } reset) parts.Add($"Resets {NyTime.FormatResetTime(reset)}");
        return string.Join($" {Delimiter} ", parts);
    }

    private static void ConsolidateIconRails(List<WidgetRow> rows, bool groupByLimit)
    {
        SoftwareSectionId? lastBrand = null;
        int? pendingHeadingIndex = null;
        for (var i = 0; i < rows.Count; i++)
        {
            switch (rows[i])
            {
                case WidgetRow.Heading h when !h.Software:
                    lastBrand = null;
                    pendingHeadingIndex = null;
                    break;
                case WidgetRow.Heading { Software: true } h:
                    pendingHeadingIndex = i;
                    if (!groupByLimit)
                        lastBrand = h.Section;
                    break;
                case WidgetRow.Meter m:
                    if (groupByLimit)
                    {
                        var showBrand = m.Section != lastBrand;
                        lastBrand = m.Section;
                        if (pendingHeadingIndex is { } hIdx)
                        {
                            var h = (WidgetRow.Heading)rows[hIdx];
                            if (!showBrand && h.Title.Length == 0)
                            {
                                rows.RemoveAt(hIdx);
                                i--;
                            }
                            else
                            {
                                rows[hIdx] = h with { StatusIcon = WidgetStatusIcon.None, StatusFirst = true, ShowStatusIcon = false };
                            }
                            pendingHeadingIndex = null;
                        }
                        rows[i] = m with { StatusFirst = true, ShowStatusIcon = false, ShowBrandIcon = false };
                    }
                    else
                    {
                        lastBrand = m.Section;
                        pendingHeadingIndex = null;
                        var showStatus = m.StatusIcon != WidgetStatusIcon.None;
                        rows[i] = m with { StatusFirst = false, ShowBrandIcon = false, ShowStatusIcon = showStatus };
                    }
                    break;
                case WidgetRow.Reset:
                    if (groupByLimit && pendingHeadingIndex is { } rIdx)
                    {
                        var h = (WidgetRow.Heading)rows[rIdx];
                        rows[rIdx] = h with { StatusFirst = true, StatusIcon = WidgetStatusIcon.None, ShowStatusIcon = false };
                        pendingHeadingIndex = null;
                    }
                    break;
            }
        }
    }

    private static void AddSection(
        List<WidgetRow> rows,
        SoftwareSection section,
        IReadOnlyList<UsageMeter> meters,
        string? window,
        bool primary,
        LimitKind? groupKind,
        IReadOnlyDictionary<string, PacingResult> pacingByMeter,
        long nowMs,
        UsableHours hours,
        string? creditMeterId,
        bool showCredits = true)
    {
        var provider = section.Id.Title();
        var names = meters.Select(m => MeterName(m, provider, window, groupKind)).ToList();
        var credits = showCredits ? Credits(section.ManualResets) : null;
        long? plan = null;
        if (primary &&
            section.MeterList.FirstOrDefault(m => m.Id == "cursor.plan_reset")?.ResetsAtEpochMs is { } at &&
            !section.MeterList.Any(m => (m.HasUsageBar || m.SpentShortWindow) && m.ResetsAtEpochMs == at))
            plan = at;
        // With no weekly or 5-hour caption (and no plan caption) to carry them, credits go on the heading.
        var headingCredits = creditMeterId is null && plan is null ? credits : null;
        var softwareHeading = meters.Count > 0 || plan is not null || headingCredits is not null;
        if (softwareHeading)
        {
            rows.Add(new WidgetRow.Heading(
                headingCredits ?? "",
                Software: true,
                Section: section.Id,
                AccessibilityLabel: headingCredits is null ? provider : $"{provider} {Delimiter} {headingCredits}",
                StatusFirst: groupKind is not null));
        }

        string? creditsForCaption = null;
        for (var index = 0; index < meters.Count; index++)
        {
            var meter = meters[index];
            var name = names[index];
            if (meter.Id == creditMeterId) creditsForCaption = credits;
            if (meter.SpentShortWindow)
            {
                // Spent 5-hour window with "only usage remaining": no bar, just when it frees up.
                if (meter.ResetsAtEpochMs is { } freeAt)
                    rows.Add(new WidgetRow.Reset(freeAt, Label: name.Length == 0 ? null : name, Indented: true, Credits: creditsForCaption));
                creditsForCaption = null;
                continue;
            }
            var isShort = !meter.IsCapBar && LimitGrouping.Classify(meter) == LimitKind.Short;
            var isActiveShort = isShort && LimitGrouping.IsShortWindowActive(meter, nowMs);
            var statusIcon = groupKind is not null
                ? WidgetStatusIcon.None
                : isShort
                    ? WidgetStatusIcon.FiveHour
                    : !meter.IsCapBar
                        ? WidgetStatusIcon.LongCalendar
                        : WidgetStatusIcon.None;
            var otherPool = IsOtherPoolMeter(meter.Id);
            var displayTitle = otherPool || meter.Id == "cursor.models" ? "" : name;
            pacingByMeter.TryGetValue(meter.Id, out var pace);
            var effectiveReset = EffectiveResetAt(meter, nowMs);
            rows.Add(new WidgetRow.Meter(section.Id, meter, displayTitle, section.StaleValue.IsStale, softwareHeading,
                SlackMs: pace?.SlackMs, WindowsNeeded: pace?.WindowsNeeded,
                ExpectedUsedPercent: meter.IsCapBar ? null : PaceWindows.ExpectedUsedPercent(meter, nowMs, hours),
                StatusIcon: statusIcon,
                StatusFirst: groupKind is not null,
                IsOtherPool: otherPool,
                BarTooltip: BuildBarTooltip(section.Id, meter, section.StaleValue.IsStale, isShort, isActiveShort, effectiveReset, pace),
                OtherTooltip: otherPool ? OtherPoolTooltip(meter.Id) : null));
            // One caption beneath a run of bars with the same reset, in pace order.
            var next = index + 1 < meters.Count && !meters[index + 1].SpentShortWindow
                ? EffectiveResetAt(meters[index + 1], nowMs)
                : null;
            if (effectiveReset is { } reset && reset != next)
            {
                rows.Add(new WidgetRow.Reset(reset, Indented: softwareHeading, Credits: creditsForCaption));
                creditsForCaption = null;
            }
        }
        if (plan is { } planAt)
            rows.Add(new WidgetRow.Reset(planAt, Label: "Plan", Indented: softwareHeading, Credits: creditMeterId is null ? credits : null));
    }

    public static long? EffectiveResetAt(UsageMeter meter, long nowMs)
    {
        if (meter.ResetsAtEpochMs is not { } reset) return null;
        if (!meter.IsCapBar && LimitGrouping.Classify(meter) == LimitKind.Short && !LimitGrouping.IsShortWindowActive(meter, nowMs))
            return null;
        return reset;
    }

    /// <summary>The weekly bar (else the 5-hour bar) whose reset caption carries the manual-reset credits.</summary>
    private static string? CreditMeterId(SoftwareSection section, long nowMs) =>
        new[] { WeeklyMeterId(section.Id), FiveHourMeterId(section.Id) }
            .FirstOrDefault(id => id is not null && section.MeterList.Any(m => m.Id == id && EffectiveResetAt(m, nowMs) is not null));

    private static string? WeeklyMeterId(SoftwareSectionId id) => id switch
    {
        SoftwareSectionId.Codex => "openai.weekly",
        SoftwareSectionId.Claude => ClaudeMeterIds.Weekly,
        SoftwareSectionId.GeminiWeb => GeminiWebMeterIds.Weekly,
        _ => null
    };

    private static string? FiveHourMeterId(SoftwareSectionId id) => id switch
    {
        SoftwareSectionId.Codex => "openai.five_hour",
        SoftwareSectionId.Claude => ClaudeMeterIds.FiveHour,
        SoftwareSectionId.GeminiWeb => GeminiWebMeterIds.FiveHour,
        _ => null
    };

    public static string MeterName(UsageMeter meter, string provider, string? window, LimitKind? groupKind = null)
    {
        if (meter.Id == AllmodelsMeterIds.Credits && !string.IsNullOrWhiteSpace(meter.Title))
            return meter.Title;
        var label = WidgetBars.Catalog.FirstOrDefault(o => o.MeterId == meter.Id)?.Label ?? meter.Title;
        var name = label.Replace("5-hour", "5hr", StringComparison.OrdinalIgnoreCase)
            .Replace("Third-party", "3rd-party", StringComparison.OrdinalIgnoreCase)
            .Replace("Other models", "Other", StringComparison.OrdinalIgnoreCase);
        if (name.StartsWith(provider + " ", StringComparison.Ordinal)) name = name[(provider.Length + 1)..];
        name = name.Trim();
        var stripWindow = window ?? groupKind switch
        {
            LimitKind.Short => "5hr",
            LimitKind.Long => "Weekly",
            _ => meter.IsCapBar ? null
                : LimitGrouping.Classify(meter) == LimitKind.Short ? "5hr"
                : "Weekly"
        };
        if (stripWindow is not null)
        {
            name = string.Join(' ', name.Split(' ').Where(w => !w.Equals(stripWindow, StringComparison.OrdinalIgnoreCase)));
            if (stripWindow == "5hr" && name == "Session") name = "";
        }
        return name.Trim();
    }

    /// <summary>Available manual-reset credits for a caption or heading: <c>[2] 11/11, 11/11</c>, or <c>[1]</c> without dates.</summary>
    public static string? Credits(ManualResets? resets)
    {
        if (resets is null) return null;
        var count = resets.AvailableCreditCount;
        if (count <= 0) return null;
        var dates = resets.AvailableExpiryTimes().Select(NyTime.FormatMonthDay).ToList();
        return dates.Count == 0 ? $"[{count}]" : $"[{count}] {string.Join(", ", dates)}";
    }
}
