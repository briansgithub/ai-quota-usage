namespace UsageWidget;

public sealed record WidgetBarOption(SoftwareSectionId Section, string MeterId, string Label);

/// <summary>
/// Per-bar visibility on the glance surfaces (mini panel, tray popup). The full window
/// always shows every bar. Meters not in <see cref="Catalog"/> (e.g. extra Codex
/// limits) are never hidden.
/// </summary>
public static class WidgetBars
{
    public static IReadOnlyList<SoftwareSectionId> DefaultSectionOrder { get; } = SoftwareSectionIds.All;

    public static IReadOnlyList<WidgetBarOption> Catalog { get; } = new WidgetBarOption[]
    {
        new(SoftwareSectionId.Cursor, "cursor.models", "Models"),
        new(SoftwareSectionId.Cursor, "cursor.other", "Other models"),
        new(SoftwareSectionId.Cursor, "cursor.on_demand", "On-demand"),
        new(SoftwareSectionId.GrokBot, MeterIds.Grok, "Weekly"),
        new(SoftwareSectionId.GrokBot, MeterIds.GrokOnDemand, "On-demand"),
        new(SoftwareSectionId.Codex, "openai.five_hour", "5-hour"),
        new(SoftwareSectionId.Codex, "openai.weekly", "Weekly"),
        new(SoftwareSectionId.Codex, "openai.thirty_day", "30-day"),
        new(SoftwareSectionId.Codex, "openai.code_review", "Review"),
        new(SoftwareSectionId.Claude, ClaudeMeterIds.FiveHour, "Session"),
        new(SoftwareSectionId.Claude, ClaudeMeterIds.Weekly, "Weekly"),
        new(SoftwareSectionId.Claude, ClaudeMeterIds.WeeklySonnet, "Sonnet"),
        new(SoftwareSectionId.Claude, ClaudeMeterIds.WeeklyOpus, "Opus"),
        new(SoftwareSectionId.Gemini, "gemini.gemini-5h", "Gemini 5-hour"),
        new(SoftwareSectionId.Gemini, "gemini.gemini-weekly", "Gemini weekly"),
        new(SoftwareSectionId.Gemini, "gemini.3p-5h", "Third-party 5-hour"),
        new(SoftwareSectionId.Gemini, "gemini.3p-weekly", "Third-party weekly"),
        new(SoftwareSectionId.Gemini, "gemini.argon-weekly", "Argon weekly"),
        new(SoftwareSectionId.GeminiWeb, GeminiWebMeterIds.FiveHour, "5-hour"),
        new(SoftwareSectionId.GeminiWeb, GeminiWebMeterIds.Weekly, "Weekly"),
        new(SoftwareSectionId.Allmodels, AllmodelsMeterIds.Credits, "Credits"),
    };

    public static IReadOnlyList<SoftwareSectionId> NormalizeSectionOrder(IEnumerable<SoftwareSectionId>? order)
    {
        var result = new List<SoftwareSectionId>(DefaultSectionOrder.Count);
        var seen = new HashSet<SoftwareSectionId>();
        if (order is not null)
        {
            foreach (var id in order)
            {
                if (seen.Add(id)) result.Add(id);
            }
        }
        foreach (var id in DefaultSectionOrder)
        {
            if (seen.Add(id)) result.Add(id);
        }
        return result;
    }

    public static IReadOnlyList<SoftwareSectionId> ParseSectionOrder(IEnumerable<string>? wireNames)
    {
        if (wireNames is null) return NormalizeSectionOrder(null);
        var parsed = new List<SoftwareSectionId>();
        foreach (var raw in wireNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var trimmed = raw.Trim();
            foreach (var candidate in SoftwareSectionIds.All)
            {
                if (string.Equals(candidate.Wire(), trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    parsed.Add(candidate);
                    break;
                }
            }
        }
        return NormalizeSectionOrder(parsed);
    }

    public static IReadOnlyList<SoftwareSectionId> MoveSection(
        IEnumerable<SoftwareSectionId>? order,
        SoftwareSectionId section,
        int delta)
    {
        var normalized = NormalizeSectionOrder(order).ToList();
        var index = normalized.IndexOf(section);
        if (index < 0 || delta == 0) return normalized;
        var target = Math.Clamp(index + delta, 0, normalized.Count - 1);
        if (target == index) return normalized;
        normalized.RemoveAt(index);
        normalized.Insert(target, section);
        return normalized;
    }

    private static bool IsBarHidden(
        string? meterId,
        IReadOnlySet<string>? hidden,
        bool showCursorOnDemand,
        bool showGrokOnDemand)
    {
        if (string.IsNullOrWhiteSpace(meterId)) return false;
        if (!showCursorOnDemand && string.Equals(meterId, OnDemandDisplay.CursorMeter, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!showGrokOnDemand && string.Equals(meterId, OnDemandDisplay.GrokMeter, StringComparison.OrdinalIgnoreCase))
            return true;
        return hidden is not null && hidden.Contains(meterId);
    }

    /// <summary>
    /// True when every catalogued bar for <paramref name="section"/> is hidden (including
    /// on-demand bars disabled via the global toggles).
    /// </summary>
    public static bool IsSectionHidden(
        SoftwareSectionId? section,
        IReadOnlySet<string>? hidden,
        bool showCursorOnDemand = true,
        bool showGrokOnDemand = true)
    {
        if (section is not { } id) return false;
        var hasCatalogBars = false;
        foreach (var option in Catalog)
        {
            if (option.Section != id) continue;
            hasCatalogBars = true;
            if (!IsBarHidden(option.MeterId, hidden, showCursorOnDemand, showGrokOnDemand)) return false;
        }
        return hasCatalogBars;
    }

    /// <summary>True when a specific bar is hidden on the widget.</summary>
    public static bool IsMeterHidden(
        string? meterId,
        IReadOnlySet<string>? hidden,
        bool showCursorOnDemand = true,
        bool showGrokOnDemand = true) =>
        IsBarHidden(meterId, hidden, showCursorOnDemand, showGrokOnDemand);

    /// <summary>True when every section belonging to <paramref name="provider"/> is hidden.</summary>
    public static bool IsProviderHidden(
        ProviderId provider,
        IReadOnlySet<string>? hidden,
        bool showCursorOnDemand = true,
        bool showGrokOnDemand = true) =>
        SnapshotMerger.SectionsOf(provider).All(s => IsSectionHidden(s, hidden, showCursorOnDemand, showGrokOnDemand));

    /// <summary>Providers that have at least one displayed section/bar.</summary>
    public static IReadOnlyList<ProviderId> DisplayedProviders(
        IReadOnlySet<string>? hidden,
        bool showCursorOnDemand = true,
        bool showGrokOnDemand = true) =>
        new[] { ProviderId.Cursor, ProviderId.OpenAi, ProviderId.Gemini, ProviderId.Claude, ProviderId.GeminiWeb, ProviderId.Allmodels }
            .Where(p => !IsProviderHidden(p, hidden, showCursorOnDemand, showGrokOnDemand))
            .ToList();

    /// <summary>
    /// Suppresses notifications for hidden providers/bars, except reset notifications
    /// (<see cref="AlertChannel.Restored"/>) on displayed providers so resets always notify.
    /// </summary>
    public static bool ShouldNotify(
        AlertToPost alert,
        IReadOnlySet<string>? hidden,
        bool showCursorOnDemand = true,
        bool showGrokOnDemand = true)
    {
        if (IsSectionHidden(alert.Section, hidden, showCursorOnDemand, showGrokOnDemand))
            return false;
        if (alert.Channel == AlertChannel.Restored)
            return true;
        return !IsMeterHidden(alert.MeterId, hidden, showCursorOnDemand, showGrokOnDemand);
    }

    /// <summary>Skips scheduled wakes for hidden providers/bars (reset wakes stay active for displayed providers).</summary>
    public static bool ShouldScheduleWake(
        ScheduledWake wake,
        IReadOnlySet<string>? hidden,
        bool showCursorOnDemand = true,
        bool showGrokOnDemand = true)
    {
        if (IsSectionHidden(wake.Section, hidden, showCursorOnDemand, showGrokOnDemand))
            return false;
        return wake.MeterId is null || !IsMeterHidden(wake.MeterId, hidden, showCursorOnDemand, showGrokOnDemand);
    }

    /// <summary>
    /// Drops hidden bars and applies custom software ordering. A card whose bars were all
    /// hidden is dropped too, so a service you switched off entirely leaves no empty card;
    /// cards that never had a bar (sign-in prompts, "Waiting for data") stay.
    /// </summary>
    public static IReadOnlyList<SoftwareSection> Apply(
        IReadOnlyList<SoftwareSection> sections,
        IReadOnlySet<string>? hidden,
        IReadOnlyList<SoftwareSectionId>? sectionOrder = null,
        bool showCursorOnDemand = true,
        bool showGrokOnDemand = true)
    {
        IReadOnlyList<SoftwareSection> filtered;
        if ((hidden is null || hidden.Count == 0) && showCursorOnDemand && showGrokOnDemand)
        {
            filtered = sections;
        }
        else
        {
            var result = new List<SoftwareSection>();
            foreach (var section in sections)
            {
                var kept = section.MeterList
                    .Where(m => !IsBarHidden(m.Id, hidden, showCursorOnDemand, showGrokOnDemand))
                    .ToList();
                var allHidden = IsSectionHidden(section.Id, hidden, showCursorOnDemand, showGrokOnDemand);
                if (kept.Count == section.MeterList.Count)
                {
                    if (allHidden && section.MeterList.Count > 0 && !kept.Any(m => m.HasUsageBar))
                        continue;
                    result.Add(section);
                    continue;
                }
                if (!kept.Any(m => m.HasUsageBar) && allHidden)
                    continue;
                result.Add(section with { Meters = kept });
            }
            filtered = result;
        }

        if (sectionOrder is null || sectionOrder.Count == 0) return filtered;
        var normalized = NormalizeSectionOrder(sectionOrder);
        var rank = new Dictionary<SoftwareSectionId, int>(normalized.Count);
        for (var i = 0; i < normalized.Count; i++) rank[normalized[i]] = i;
        return filtered.OrderBy(s => rank.TryGetValue(s.Id, out var r) ? r : int.MaxValue).ToList();
    }
}
