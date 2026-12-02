namespace UsageWidget;

/// <summary>One line of the glance widget (mini panel) and its preview. Mirrors Android <c>WidgetRow</c>.</summary>
public abstract record WidgetRow
{
    private WidgetRow() { }

    public sealed record Heading(string Title, bool Software = false) : WidgetRow;
    public sealed record Reset(long At, string? Label = null, bool Indented = false) : WidgetRow;
    public sealed record Manual(string Text, bool Indented) : WidgetRow;
    public sealed record Meter(SoftwareSectionId Section, UsageMeter Value, string Title, bool Stale, bool Indented,
        long? SlackMs = null) : WidgetRow;
    public sealed record SignIn(string Title, ProviderId Provider) : WidgetRow;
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
    bool KeepResetTimes = false);

/// <summary>
/// Everything the mini panel lists, built the same way as the Android home-screen widget
/// (<c>widgetRowsFor</c> / <c>widgetRows</c>): quota bars only, one compact reset caption under a run
/// of bars with the same reset, weekly pacing slack on the weekly bar, manual resets and plan resets.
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
                display.WidgetSectionOrder),
            enabled: display.OnlyUsageRemaining,
            dropSpentCards: true,
            keepResetTimes: display.KeepResetTimes);
        return Build(sections, nowMs, display.GroupByLimit, pacingSections: usage, rates: rates);
    }

    public static IReadOnlyList<WidgetRow> Build(
        IReadOnlyList<SoftwareSection> sections,
        long nowMs,
        bool groupByLimit = false,
        IReadOnlyList<SoftwareSection>? pacingSections = null,
        PaceRates? rates = null)
    {
        var rows = new List<WidgetRow>();
        var paceRates = rates ?? new PaceRates();
        var visible = sections
            .Select(s => s with { Meters = s.MeterList.Where(m => m.HasUsageBar || m.SpentShortWindow).ToList() })
            .ToList();
        var slackBySection = new Dictionary<SoftwareSectionId, long>();
        foreach (var section in pacingSections ?? sections)
        {
            if (WeeklyMeterId(section.Id) is null) continue;
            var pacing = PacingPlanner.ForSection(section, nowMs, paceRates);
            if (pacing is { Kind: PaceKind.FiveAndWeekly }) slackBySection[section.Id] = pacing.SlackMs;
        }
        long? SlackFor(SoftwareSectionId id) => slackBySection.TryGetValue(id, out var v) ? v : null;

        if (groupByLimit)
        {
            var manualMeterBySection = visible.ToDictionary(
                s => s.Id,
                s => (s.MeterList.FirstOrDefault(m => m.Id == WeeklyMeterId(s.Id))
                      ?? s.MeterList.FirstOrDefault(m => m.Id == FiveHourMeterId(s.Id)))?.Id);
            var sectionsById = sections.ToDictionary(s => s.Id);
            foreach (var group in LimitGrouping.Group(visible, nowMs))
            {
                var lengths = group.Entries.SelectMany(e => e.Meters).Select(LimitGrouping.WindowLengthMs).Distinct().ToList();
                var window = lengths.Count == 1 ? lengths[0] switch
                {
                    5L * 3_600_000 => "5hr",
                    24L * 3_600_000 => "Daily",
                    7L * 24 * 3_600_000 => "Weekly",
                    _ => null
                } : null;
                if (group.Entries.Any(e => e.Meters.Count > 0)) rows.Add(new WidgetRow.Heading(window ?? group.Kind.Title()));
                foreach (var entry in group.Entries)
                {
                    var section = sectionsById[entry.Section.Id];
                    var manualMeter = manualMeterBySection[section.Id];
                    AddSection(rows, section, entry.Meters, window, entry.Primary, SlackFor(section.Id),
                        showManual: manualMeter is null ? entry.Primary : entry.Meters.Any(m => m.Id == manualMeter));
                }
            }
        }
        else
        {
            for (var i = 0; i < sections.Count; i++)
                AddSection(rows, sections[i], visible[i].MeterList, null, primary: true, SlackFor(sections[i].Id));
        }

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
            else if (section.MeterList.Count == 0 && section.Status == ProviderStatus.Error)
                rows.Add(new WidgetRow.Message($"{section.Id.Title()} unavailable"));
            else if (section.MeterList.Count == 0 && section.Status == ProviderStatus.Loading)
                rows.Add(new WidgetRow.Message($"{section.Id.Title()} loading"));
        }
        if (rows.Count == 0) rows.Add(new WidgetRow.Message("No visible limits"));
        return rows;
    }

    private static void AddSection(
        List<WidgetRow> rows,
        SoftwareSection section,
        IReadOnlyList<UsageMeter> meters,
        string? window,
        bool primary,
        long? slackMs,
        bool showManual = true)
    {
        var provider = section.Id.Title();
        var names = meters.Select(m => MeterName(m, provider, window)).ToList();
        var manual = showManual ? ManualLine(section.ManualResets) : null;
        long? plan = null;
        if (primary &&
            section.MeterList.FirstOrDefault(m => m.Id == "cursor.plan_reset")?.ResetsAtEpochMs is { } at &&
            !section.MeterList.Any(m => m.HasUsageBar && m.ResetsAtEpochMs == at))
            plan = at;
        var softwareHeading = meters.Count > 1 || names.Any(n => n.StartsWith("3rd-party", StringComparison.Ordinal)) ||
            meters.Any(m => m.SpentShortWindow) || (meters.Count == 0 && (plan is not null || manual is not null));
        if (softwareHeading) rows.Add(new WidgetRow.Heading(provider, Software: true));

        var weeklyMeterId = WeeklyMeterId(section.Id);
        for (var index = 0; index < meters.Count; index++)
        {
            var meter = meters[index];
            var name = names[index];
            if (meter.SpentShortWindow)
            {
                // Spent 5-hour window with "only usage remaining": no bar, just when it frees up.
                if (meter.ResetsAtEpochMs is { } freeAt)
                    rows.Add(new WidgetRow.Reset(freeAt, Label: name.Length == 0 ? null : name, Indented: true));
                continue;
            }
            var title = softwareHeading
                ? (name.Length > 0 ? name : section.Id == SoftwareSectionId.Gemini ? "Google" : "All")
                : name.Length == 0 ? provider : $"{provider} {name}";
            rows.Add(new WidgetRow.Meter(section.Id, meter, title, section.StaleValue.IsStale, softwareHeading,
                SlackMs: meter.Id == weeklyMeterId ? slackMs : null));
            // One caption beneath a run of bars with the same reset, in pace order.
            var next = index + 1 < meters.Count && !meters[index + 1].SpentShortWindow ? meters[index + 1].ResetsAtEpochMs : null;
            if (meter.ResetsAtEpochMs is { } reset && reset != next)
                rows.Add(new WidgetRow.Reset(reset, Indented: softwareHeading));
        }
        if (plan is { } planAt) rows.Add(new WidgetRow.Reset(planAt, Label: "Plan", Indented: softwareHeading));
        if (manual is not null) rows.Add(new WidgetRow.Manual(manual, softwareHeading));
    }

    private static string? WeeklyMeterId(SoftwareSectionId id) => id switch
    {
        SoftwareSectionId.Codex => "openai.weekly",
        SoftwareSectionId.Claude => ClaudeMeterIds.Weekly,
        _ => null
    };

    private static string? FiveHourMeterId(SoftwareSectionId id) => id switch
    {
        SoftwareSectionId.Codex => "openai.five_hour",
        SoftwareSectionId.Claude => ClaudeMeterIds.FiveHour,
        _ => null
    };

    public static string MeterName(UsageMeter meter, string provider, string? window)
    {
        var label = WidgetBars.Catalog.FirstOrDefault(o => o.MeterId == meter.Id)?.Label ?? meter.Title;
        var name = label.Replace("5-hour", "5hr", StringComparison.OrdinalIgnoreCase)
            .Replace("Third-party", "3rd-party", StringComparison.OrdinalIgnoreCase);
        if (name.StartsWith(provider + " ", StringComparison.Ordinal)) name = name[(provider.Length + 1)..];
        name = name.Trim();
        if (window is not null)
        {
            name = string.Join(' ', name.Split(' ').Where(w => !w.Equals(window, StringComparison.OrdinalIgnoreCase)));
            if (window == "5hr" && name == "Session") name = "";
        }
        return name;
    }

    public static string? ManualLine(ManualResets? resets)
    {
        if (resets is null) return null;
        var count = resets.AvailableCreditCount;
        if (count <= 0) return null;
        var dates = resets.AvailableExpiryTimes().Select(NyTime.FormatMonthDay).ToList();
        if (dates.Count == 0) return $"Manual [{count}]";
        var unknown = count > dates.Count ? ", ?" : "";
        return $"Manual [{count}]  {string.Join(", ", dates)}{unknown}";
    }
}
