namespace UsageWidget;

public enum ResetUrgency { Relaxed, Soon, Near, Imminent }

public static class ResetEmphasis
{
    public const long RelaxedAfterMs = 48L * 60 * 60 * 1000;
    public const long SoonAfterMs = 24L * 60 * 60 * 1000;
    public const long ImminentAfterMs = 5L * 60 * 60 * 1000;

    public static ResetUrgency Of(long? resetAtEpochMs, long nowMs)
    {
        if (resetAtEpochMs is null) return ResetUrgency.Relaxed;
        var left = resetAtEpochMs.Value - nowMs;
        if (left <= ImminentAfterMs) return ResetUrgency.Imminent;
        if (left <= SoonAfterMs) return ResetUrgency.Near;
        if (left <= RelaxedAfterMs) return ResetUrgency.Soon;
        return ResetUrgency.Relaxed;
    }
}

public static class QuietHours
{
    public const int DefaultStartHour = 23;
    public const int DefaultEndHour = 8;

    public static bool IsQuiet(long nowMs, bool enabled, int startHour = DefaultStartHour, int endHour = DefaultEndHour)
    {
        if (!enabled) return false;
        var hour = NyTime.AtZone(nowMs).Hour;
        if (startHour == endHour) return true;
        if (startHour < endHour) return hour >= startHour && hour < endHour;
        return hour >= startHour || hour < endHour;
    }
}

public static class NotificationDedupe
{
    public const int MaxKeys = 80;

    public static bool ShouldNotify(IReadOnlyCollection<string> seen, string key) => !seen.Contains(key);

    public static List<string> Remember(IEnumerable<string> seen, string key)
    {
        var next = seen.Where(s => !string.IsNullOrWhiteSpace(s) && s != key).ToList();
        next.Add(key);
        while (next.Count > MaxKeys) next.RemoveAt(0);
        return next;
    }

    public static List<string> RememberAll(IEnumerable<string> seen, IEnumerable<string> keys)
    {
        var acc = seen.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        foreach (var key in keys) acc = Remember(acc, key);
        return acc;
    }
}

public enum RestoredKind { FiveHour, Weekly }
public enum RestoredReason { ResetTimePassed, RemainingJump }

public sealed record RestoredUsageEvent(
    string MeterId,
    string Group,
    string Title,
    RestoredKind Kind,
    string ServiceLabel,
    long? PreviousResetAt,
    double? NewRemaining,
    double? PreviousRemaining,
    RestoredReason Reason,
    string DedupeKey);

public sealed record GlobalResetEvent(
    string ProviderId,
    string MeterId,
    string MeterTitle,
    long ScheduledResetAt,
    double PreviousRemaining,
    double NewRemaining,
    string DedupeKey);

public sealed record ManualResetGrantedEvent(
    string ProviderId,
    int AddedCount,
    int TotalAvailable,
    string? CreditTitle,
    long? ExpiresAtEpochMs,
    string DedupeKey);

public static class ResetDetector
{
    public const double JumpThreshold = 15.0;
    public const long ScheduledResetToleranceMs = 5L * 60 * 1000;
    public const double FullRemainingThreshold = 99.5;
    private static readonly string[] Groups = { "codex.five_hour", "codex.weekly", "claude.five_hour", "claude.weekly", "gemini_web.five_hour", "gemini_web.weekly", "grok.weekly", "cursor.plan" };

    public static IReadOnlyList<RestoredUsageEvent> Detect(UsageSnapshot previous, UsageSnapshot current, long nowMs)
    {
        var prevMeters = Flatten(previous);
        var currMeters = Flatten(current);
        if (prevMeters.Count == 0 || currMeters.Count == 0) return Array.Empty<RestoredUsageEvent>();

        var events = new List<RestoredUsageEvent>();
        foreach (var group in Groups)
        {
            var ids = MeterIdsFor(group);
            var prev = ids.Select(id => prevMeters.GetValueOrDefault(id)).Where(m => m is not null).Cast<UsageMeter>().ToList();
            var curr = ids.Select(id => currMeters.GetValueOrDefault(id)).Where(m => m is not null).Cast<UsageMeter>().ToList();
            if (prev.Count == 0 || curr.Count == 0) continue;

            var resetPassed = prev.Any(meter =>
                meter.ResetsAtEpochMs is { } resetAt && resetAt > previous.FetchedAtEpochMs && resetAt <= nowMs);

            (string Id, double Before, double After)? jumpedPair = null;
            foreach (var id in ids)
            {
                var before = RemainingOf(prevMeters.GetValueOrDefault(id));
                var after = RemainingOf(currMeters.GetValueOrDefault(id));
                if (before is { } b && after is { } a && a - b >= JumpThreshold)
                {
                    jumpedPair = (id, b, a);
                    break;
                }
            }
            if (!resetPassed && jumpedPair is null) continue;

            var representative = curr[0];
            var prevReset = prev.Select(m => m.ResetsAtEpochMs).Where(ms => ms.HasValue).Select(ms => ms!.Value).DefaultIfEmpty().Min();
            long? prevResetN = prev.Any(m => m.ResetsAtEpochMs.HasValue) ? prevReset : null;
            var currReset = curr.Where(m => m.ResetsAtEpochMs.HasValue).Select(m => m.ResetsAtEpochMs!.Value).DefaultIfEmpty().Min();
            long? currResetN = curr.Any(m => m.ResetsAtEpochMs.HasValue) ? currReset : null;
            var cycleId = prevResetN ?? currResetN ?? HourBucket(nowMs);
            var remaining = jumpedPair?.After ?? RemainingOf(representative);
            var previousRemaining = jumpedPair?.Before ?? RemainingOf(prev[0]);
            events.Add(new RestoredUsageEvent(
                representative.Id, group, TitleFor(group), KindFor(group), ServiceFor(group),
                prevResetN, remaining, previousRemaining,
                resetPassed ? RestoredReason.ResetTimePassed : RestoredReason.RemainingJump,
                $"restored:{group}:{cycleId}"));
        }
        return events;
    }

    public static string? NotifyGroup(string meterId) => meterId switch
    {
        "openai.five_hour" => "codex.five_hour",
        "openai.weekly" => "codex.weekly",
        ClaudeMeterIds.FiveHour => "claude.five_hour",
        ClaudeMeterIds.Weekly => "claude.weekly",
        GeminiWebMeterIds.FiveHour => "gemini_web.five_hour",
        GeminiWebMeterIds.Weekly => "gemini_web.weekly",
        "cursor.grok_bot" => "grok.weekly",
        "cursor.models" or "cursor.plan_reset" => "cursor.plan",
        _ => null
    };

    private static IReadOnlyList<string> MeterIdsFor(string group) => group switch
    {
        "codex.five_hour" => new[] { "openai.five_hour" },
        "codex.weekly" => new[] { "openai.weekly" },
        "claude.five_hour" => new[] { ClaudeMeterIds.FiveHour },
        "claude.weekly" => new[] { ClaudeMeterIds.Weekly },
        "gemini_web.five_hour" => new[] { GeminiWebMeterIds.FiveHour },
        "gemini_web.weekly" => new[] { GeminiWebMeterIds.Weekly },
        "grok.weekly" => new[] { "cursor.grok_bot" },
        "cursor.plan" => new[] { "cursor.models", "cursor.plan_reset" },
        _ => Array.Empty<string>()
    };

    private static string TitleFor(string group) => group switch
    {
        "codex.five_hour" => "Codex 5-hour usage is back",
        "codex.weekly" => "Codex weekly usage is back",
        "claude.five_hour" => "Claude session usage is back",
        "claude.weekly" => "Claude weekly usage is back",
        "gemini_web.five_hour" => "Gemini Web 5-hour usage is back",
        "gemini_web.weekly" => "Gemini Web weekly usage is back",
        "grok.weekly" => "Grok Bot weekly usage is back",
        "cursor.plan" => "Cursor usage is back",
        _ => "Usage is back"
    };

    private static string ServiceFor(string group) => group switch
    {
        "codex.five_hour" or "codex.weekly" => "Codex",
        "claude.five_hour" or "claude.weekly" => "Claude",
        "gemini_web.five_hour" or "gemini_web.weekly" => "Gemini Web",
        "grok.weekly" => "Grok Bot",
        "cursor.plan" => "Cursor",
        _ => "Usage"
    };

    private static RestoredKind KindFor(string group) =>
        group is "codex.five_hour" or "claude.five_hour" or "gemini_web.five_hour" ? RestoredKind.FiveHour : RestoredKind.Weekly;

    internal static Dictionary<string, UsageMeter> Flatten(UsageSnapshot snapshot)
    {
        var outMap = new Dictionary<string, UsageMeter>();
        foreach (var provider in snapshot.ProviderList)
        foreach (var meter in provider.MeterList)
            outMap[meter.Id] = meter;
        return outMap;
    }

    private static double? RemainingOf(UsageMeter? meter) => meter?.RemainingAmount();
    private static long HourBucket(long nowMs) => nowMs / 3_600_000L * 3_600_000L;

    public static IReadOnlyList<GlobalResetEvent> DetectGlobalResets(UsageSnapshot previous, UsageSnapshot current, long nowMs)
    {
        var prevById = previous.ProviderList.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var events = new List<GlobalResetEvent>();
        foreach (var currProvider in current.ProviderList)
        {
            if (!prevById.TryGetValue(currProvider.Id, out var prevProvider)) continue;
            var prevAvailable = prevProvider.ManualResets?.AvailableCreditCount ?? 0;
            var currAvailable = currProvider.ManualResets?.AvailableCreditCount ?? 0;
            // Spending a banked manual reset credit restores usage early by user action, not a global reset.
            if (prevAvailable > currAvailable) continue;

            var prevMeters = prevProvider.MeterList.ToDictionary(m => m.Id, StringComparer.Ordinal);
            var prevPlanReset = prevMeters.GetValueOrDefault("cursor.plan_reset")?.ResetsAtEpochMs;
            foreach (var currMeter in currProvider.MeterList)
            {
                if (!currMeter.HasUsageBar || currMeter.IsCapBar) continue;
                if (!prevMeters.TryGetValue(currMeter.Id, out var prevMeter)) continue;
                var prevRemaining = RemainingOf(prevMeter);
                var currRemaining = RemainingOf(currMeter);
                if (prevRemaining is null || currRemaining is null) continue;
                if (prevRemaining.Value >= FullRemainingThreshold || currRemaining.Value < FullRemainingThreshold) continue;
                var prevReset = prevMeter.ResetsAtEpochMs
                    ?? (currProvider.Id.Equals("cursor", StringComparison.OrdinalIgnoreCase) && currMeter.Id != "cursor.grok_bot"
                        ? prevPlanReset
                        : null);
                if (prevReset is null || nowMs >= prevReset.Value - ScheduledResetToleranceMs) continue;
                events.Add(new GlobalResetEvent(
                    currProvider.Id,
                    currMeter.Id,
                    currMeter.Title,
                    prevReset.Value,
                    prevRemaining.Value,
                    currRemaining.Value,
                    $"global-reset:{currMeter.Id}:{prevReset.Value}"));
            }
        }
        return events;
    }

    public static IReadOnlyList<ManualResetGrantedEvent> DetectNewManualResets(UsageSnapshot previous, UsageSnapshot current, long nowMs)
    {
        var prevById = previous.ProviderList.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var events = new List<ManualResetGrantedEvent>();
        foreach (var currProvider in current.ProviderList)
        {
            var currManuals = currProvider.ManualResets;
            if (currManuals is null) continue;
            var currCount = currManuals.AvailableCreditCount;
            if (currCount <= 0) continue;
            if (!prevById.TryGetValue(currProvider.Id, out var prevProvider)) continue;
            if (prevProvider.MeterList.Count == 0 && prevProvider.ManualResets is null) continue;

            var prevManuals = prevProvider.ManualResets;
            var prevCount = prevManuals?.AvailableCreditCount ?? 0;
            var prevCredits = prevManuals?.CreditList.Where(c => c.IsAvailable).ToList() ?? new List<ManualResetCredit>();
            var currCredits = currManuals.CreditList.Where(c => c.IsAvailable).ToList();

            var remainingPrev = new Dictionary<(long?, string), int>();
            foreach (var credit in prevCredits)
            {
                var key = (credit.ExpiresAtEpochMs, credit.ResetType ?? "");
                remainingPrev[key] = remainingPrev.GetValueOrDefault(key) + 1;
            }
            var newCredits = new List<ManualResetCredit>();
            foreach (var credit in currCredits)
            {
                var key = (credit.ExpiresAtEpochMs, credit.ResetType ?? "");
                var existing = remainingPrev.GetValueOrDefault(key);
                if (existing > 0) remainingPrev[key] = existing - 1;
                else newCredits.Add(credit);
            }

            var countDelta = Math.Max(0, currCount - prevCount);
            var added = Math.Max(countDelta, prevCredits.Count > 0 && currCredits.Count > 0 ? newCredits.Count : 0);
            if (added <= 0) continue;

            var sample = newCredits.FirstOrDefault() ?? currCredits.OrderByDescending(c => c.ExpiresAtEpochMs ?? long.MinValue).FirstOrDefault();
            var expiriesKey = string.Join(",", newCredits.Where(c => c.ExpiresAtEpochMs.HasValue).Select(c => c.ExpiresAtEpochMs!.Value).OrderBy(x => x));
            var keySuffix = string.IsNullOrEmpty(expiriesKey)
                ? $"{currCount}:{sample?.ExpiresAtEpochMs ?? HourBucket(nowMs)}"
                : expiriesKey;
            events.Add(new ManualResetGrantedEvent(
                currProvider.Id,
                added,
                currCount,
                sample?.Title,
                sample?.ExpiresAtEpochMs,
                $"manual-reset-granted:{currProvider.Id}:{keySuffix}"));
        }
        return events;
    }
}

public sealed record AlertPreferences(
    double PercentPerWindow = PacingPolicy.DefaultPercentPerWindow,
    bool NotifyStaleFailures = true,
    bool NotifyUsageRestored = true,
    bool NotifyPacingReminders = true,
    bool NotifyPacingMissed = true,
    bool QuietHoursEnabled = false,
    int QuietHoursStartHour = QuietHours.DefaultStartHour,
    int QuietHoursEndHour = QuietHours.DefaultEndHour,
    bool NotifyGlobalResets = true,
    bool NotifyNewManualResets = true,
    IReadOnlyDictionary<string, double>? LearnedRates = null,
    bool ExcludeOvernightHours = false,
    IReadOnlySet<SoftwareSectionId>? MutedAlertSections = null)
{
    /// <summary>
    /// Per-model rates: learned (<see cref="RatioLearner"/>) where known, else <see cref="PercentPerWindow"/>,
    /// plus the 1–10 AM exclusion (<see cref="UsableHours"/>) when <see cref="ExcludeOvernightHours"/> is on.
    /// </summary>
    public PaceRates Rates => new(PercentPerWindow, LearnedRates, UsableHours.Of(ExcludeOvernightHours));
}

public enum AlertChannel { Restored, Pacing, Quota }

public sealed record AlertToPost(
    AlertChannel Channel,
    string Title,
    string Body,
    string DedupeKey,
    int NotificationId,
    SoftwareSectionId? Section = null,
    string? MeterId = null);
public sealed record ScheduledWake(
    string UniqueName,
    long AtEpochMs,
    SoftwareSectionId? Section = null,
    string? MeterId = null);
/// <param name="ClearedNotificationIds">5-hour notification slots whose window reset; their old notices no longer apply.</param>
public sealed record UsageAlertPlan(
    IReadOnlyList<AlertToPost> Alerts,
    IReadOnlyList<ScheduledWake> Wakes,
    IReadOnlyCollection<string> NewSeenKeys,
    IReadOnlySet<int>? ClearedNotificationIds = null)
{
    public IReadOnlySet<int> ClearedNotificationIds { get; init; } = ClearedNotificationIds ?? new HashSet<int>();
}

public static class UsageAlertEngine
{
    public const long ResetWakePaddingMs = 5_000L;
    public const long MaxWakeAheadMs = 7L * 24 * 60 * 60 * 1000;

    public static UsageAlertPlan Evaluate(
        UsageSnapshot previous,
        UsageSnapshot current,
        long nowMs,
        AlertPreferences prefs,
        IReadOnlyCollection<string> seenKeys)
    {
        var restored = prefs.NotifyUsageRestored ? ResetDetector.Detect(previous, current, nowMs) : Array.Empty<RestoredUsageEvent>();
        var sections = UsageSections.From(current, nowMs);
        var pacing = sections.Select(s => PacingPlanner.ForSection(s, nowMs, prefs.Rates)).Where(p => p is not null).Cast<PacingResult>().ToList();

        var candidates = new List<AlertToPost>();
        if (prefs.NotifyUsageRestored)
            candidates.AddRange(restored.Select(RestoredAlert));
        if (prefs.NotifyGlobalResets)
            candidates.AddRange(ResetDetector.DetectGlobalResets(previous, current, nowMs).Select(GlobalResetAlert));
        if (prefs.NotifyNewManualResets)
            candidates.AddRange(ResetDetector.DetectNewManualResets(previous, current, nowMs).Select(ManualResetGrantedAlert));
        foreach (var result in pacing)
        {
            var section = SectionFromWire(result.SectionId);
            candidates.AddRange(PacingAlerts(result, nowMs, prefs).Select(a =>
                a.Section is not null ? a : a with { Section = section, MeterId = result.WeeklyMeterId }));
        }

        var quiet = QuietHours.IsQuiet(nowMs, prefs.QuietHoursEnabled, prefs.QuietHoursStartHour, prefs.QuietHoursEndHour);
        var muted = prefs.MutedAlertSections;
        var toPost = quiet
            ? new List<AlertToPost>()
            : candidates
                .Where(a => a.Section is not { } sec || muted is null || !muted.Contains(sec))
                .Where(a => NotificationDedupe.ShouldNotify(seenKeys, a.DedupeKey))
                .ToList();
        IReadOnlyCollection<string> newSeen = quiet ? seenKeys.ToList() : NotificationDedupe.RememberAll(seenKeys, toPost.Select(a => a.DedupeKey));

        var wakes = new List<ScheduledWake>();
        wakes.AddRange(ResetWakes(current, nowMs));
        if (prefs.NotifyPacingReminders || prefs.NotifyPacingMissed) wakes.AddRange(PacingWakes(pacing, nowMs));

        return new UsageAlertPlan(toPost, wakes.DistinctBy(w => w.UniqueName).ToList(), newSeen,
            FiveHourResetSlots(previous, current, nowMs));
    }

    /// <summary>
    /// Notification slots of 5-hour meters whose window reset between the two snapshots
    /// (scheduled reset time passed, or remaining jumped up by <see cref="ResetDetector.JumpThreshold"/>).
    /// Independent of alert preferences and quiet hours: clearing a stale notice is silent.
    /// </summary>
    public static IReadOnlySet<int> FiveHourResetSlots(UsageSnapshot previous, UsageSnapshot current, long nowMs)
    {
        var prevMeters = ResetDetector.Flatten(previous);
        var currMeters = ResetDetector.Flatten(current);
        var slots = new HashSet<int>();
        foreach (var rule in QuotaRuleIds.All)
        {
            var meterId = rule.MeterId();
            if (QuotaRuleIds.FiveHourNotificationId(meterId) is not { } slot) continue;
            if (!prevMeters.TryGetValue(meterId, out var before) || !currMeters.TryGetValue(meterId, out var after)) continue;
            var resetPassed = before.ResetsAtEpochMs is { } resetAt && resetAt > previous.FetchedAtEpochMs && resetAt <= nowMs;
            var jumped = before.RemainingAmount() is { } b && after.RemainingAmount() is { } a && a - b >= ResetDetector.JumpThreshold;
            if (resetPassed || jumped) slots.Add(slot);
        }
        return slots;
    }

    private static AlertToPost RestoredAlert(RestoredUsageEvent e)
    {
        var remaining = e.NewRemaining is { } r ? $"{100 - (int)Math.Round(r, MidpointRounding.AwayFromZero)}% used" : "ready to use";
        var body = e.Group switch
        {
            "codex.five_hour" => $"Codex 5-hour limit has reset ({remaining}).",
            "codex.weekly" => $"Codex weekly limit has reset ({remaining}).",
            "claude.five_hour" => $"Claude session limit has reset ({remaining}).",
            "claude.weekly" => $"Claude weekly limit has reset ({remaining}).",
            "gemini_web.five_hour" => $"Gemini Web 5-hour limit has reset ({remaining}).",
            "gemini_web.weekly" => $"Gemini Web weekly limit has reset ({remaining}).",
            "grok.weekly" => $"Grok Bot weekly limit has reset ({remaining}).",
            "cursor.plan" => $"Cursor plan usage has reset ({remaining}).",
            _ => $"{e.ServiceLabel} usage has reset ({remaining})."
        };
        return new AlertToPost(AlertChannel.Restored, e.Title, body, e.DedupeKey,
            QuotaRuleIds.FiveHourNotificationId(e.MeterId) ?? NotificationId(AlertChannel.Restored, e.DedupeKey), SectionForGroup(e.Group));
    }

    private static AlertToPost GlobalResetAlert(GlobalResetEvent e)
    {
        var service = ServiceLabelFor(e.ProviderId, e.MeterId);
        var label = MeterLabel(service, e.MeterTitle);
        var body = $"{label} returned to 100% before its scheduled reset ({NyTime.FormatQuotaReset(e.ScheduledResetAt)}).";
        return new AlertToPost(AlertChannel.Restored, $"Global reset: {label}", body, e.DedupeKey,
            QuotaRuleIds.FiveHourNotificationId(e.MeterId) ?? NotificationId(AlertChannel.Restored, e.DedupeKey), SectionForMeter(e.ProviderId, e.MeterId));
    }

    private static AlertToPost ManualResetGrantedAlert(ManualResetGrantedEvent e)
    {
        var service = ServiceLabelFor(e.ProviderId, "");
        var title = e.AddedCount == 1 ? $"New {service} manual reset" : $"{e.AddedCount} new {service} manual resets";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(e.CreditTitle)) parts.Add(e.CreditTitle!);
        if (e.ExpiresAtEpochMs is { } exp) parts.Add($"expires {NyTime.FormatMonthDay(exp)}");
        var detailPart = parts.Count == 0 ? "" : $" ({string.Join(", ", parts)})";
        var noun = e.AddedCount == 1 ? $"a new {service} manual reset" : $"{e.AddedCount} new {service} manual resets";
        var body = $"You received {noun}{detailPart}. Total available: {e.TotalAvailable}.";
        return new AlertToPost(AlertChannel.Restored, title, body, e.DedupeKey, NotificationId(AlertChannel.Restored, e.DedupeKey), SectionForMeter(e.ProviderId, ""));
    }

    private static string MeterLabel(string service, string meterTitle) =>
        string.IsNullOrWhiteSpace(meterTitle) || meterTitle.Equals(service, StringComparison.OrdinalIgnoreCase) ? service
        : meterTitle.StartsWith(service, StringComparison.OrdinalIgnoreCase) ? meterTitle
        : $"{service} {meterTitle}";

    private static string ServiceLabelFor(string providerId, string meterId) =>
        SectionForMeter(providerId, meterId)?.Title() ?? providerId;

    /// <summary>Service a provider meter belongs to (Grok Bot is a Cursor meter); null when unknown.</summary>
    public static SoftwareSectionId? SectionForMeter(string providerId, string meterId) =>
        meterId == "cursor.grok_bot" ? SoftwareSectionId.GrokBot
        : providerId.Equals("openai", StringComparison.OrdinalIgnoreCase) ? SoftwareSectionId.Codex
        : providerId.Equals("claude", StringComparison.OrdinalIgnoreCase) ? SoftwareSectionId.Claude
        : providerId.Equals("cursor", StringComparison.OrdinalIgnoreCase) ? SoftwareSectionId.Cursor
        : providerId.Equals("gemini", StringComparison.OrdinalIgnoreCase) ? SoftwareSectionId.Gemini
        : providerId.Equals("gemini_web", StringComparison.OrdinalIgnoreCase) ? SoftwareSectionId.GeminiWeb
        : providerId.Equals("allmodels", StringComparison.OrdinalIgnoreCase) ? SoftwareSectionId.Allmodels
        : null;

    /// <summary>Service of a reset-notify group such as "claude.weekly"; null when unknown.</summary>
    public static SoftwareSectionId? SectionForGroup(string group) =>
        (group.Split('.')[0].ToLowerInvariant()) switch
        {
            "codex" => SoftwareSectionId.Codex,
            "claude" => SoftwareSectionId.Claude,
            "grok" => SoftwareSectionId.GrokBot,
            "cursor" => SoftwareSectionId.Cursor,
            "gemini" => SoftwareSectionId.Gemini,
            "gemini_web" => SoftwareSectionId.GeminiWeb,
            "allmodels" => SoftwareSectionId.Allmodels,
            _ => null
        };

    private static IEnumerable<AlertToPost> PacingAlerts(PacingResult result, long nowMs, AlertPreferences prefs)
    {
        var name = DisplayName(result.SectionId);
        if (prefs.NotifyPacingReminders &&
            result.Kind == PaceKind.FiveAndWeekly &&
            result.FiveHourState == FiveHourWindowState.Available &&
            result.ExtraWindowsNeeded > 0 &&
            result.NextLatestStartEpochMs is { } latest && latest > nowMs)
        {
            var until = latest - nowMs;
            var comfortable = result.ComfortableStartEpochMs;
            var feasible = result.FeasibleStartEpochMs;
            if (comfortable is { } c && nowMs >= c && nowMs < (feasible ?? latest))
            {
                yield return Alert(AlertChannel.Pacing, $"Start a {name} session",
                    $"Start a {name} session within {NyTime.FormatDuration(until)} to stay on pace.",
                    $"pace-start:{result.SectionId}:{latest}:comfortable");
            }
            if (feasible is { } f && nowMs >= f && nowMs < latest)
            {
                yield return Alert(AlertChannel.Pacing, $"Last chance for this {name} window",
                    $"Start a {name} session within {NyTime.FormatDuration(until)} — latest start is now.",
                    $"pace-start:{result.SectionId}:{latest}:feasible");
            }
        }

        if (prefs.NotifyPacingMissed && result.MissedWindow)
        {
            var slack = result.SlackMs;
            var body = result.Urgency switch
            {
                PaceUrgency.Impossible =>
                    $"Missed a {name} window. You can no longer use everything (~{(int)Math.Round(result.WeeklyLostPercent, MidpointRounding.AwayFromZero)}% weekly will likely be lost).",
                PaceUrgency.Critical or PaceUrgency.Tight =>
                    $"Missed a {name} window. Cutting it close — {NyTime.FormatDuration(Math.Max(0, slack))} float left.",
                _ =>
                    $"Missed a {name} window. {NyTime.FormatDuration(Math.Max(0, slack))} float left before it becomes critical."
            };
            yield return Alert(AlertChannel.Pacing, $"Missed a {name} window", body,
                $"pace-missed:{result.SectionId}:{result.NextLatestStartEpochMs}");
        }

        if (prefs.NotifyPacingMissed &&
            result.Kind == PaceKind.FiveAndWeekly &&
            result.WeeklyRemaining > 0.0 &&
            (result.Urgency is PaceUrgency.Critical or PaceUrgency.Impossible) &&
            !result.MissedWindow)
        {
            var body = result.Urgency == PaceUrgency.Impossible
                ? $"{name} slack is gone. About {(int)Math.Round(result.WeeklyLostPercent, MidpointRounding.AwayFromZero)}% weekly will likely be left unused."
                : $"{name} slack is down to {NyTime.FormatDuration(Math.Max(0, result.SlackMs))}.";
            yield return Alert(AlertChannel.Pacing, $"{name} pacing is {result.Urgency.ToString().ToLowerInvariant()}", body,
                $"pace-critical:{result.SectionId}:{result.WeeklyResetEpochMs}");
        }

        if (prefs.NotifyPacingReminders && result.Kind == PaceKind.WeeklyOnly && result.ShouldWarnUnused)
        {
            yield return Alert(AlertChannel.Pacing, $"{name} usage is ahead of the clock",
                $"{(int)Math.Round(result.WasteGap, MidpointRounding.AwayFromZero)}% more remaining than even pace — on track to leave usage unused.",
                $"pace-weekly:{result.SectionId}:{result.WeeklyResetEpochMs}");
        }

        if (prefs.NotifyPacingMissed)
        {
            foreach (var manual in result.ManualList.Where(m => m.WillExpireUnused && m.Warning is not null))
            {
                yield return new AlertToPost(AlertChannel.Pacing, "Codex manual reset expiring unused", manual.Warning!,
                    $"pace-expire:{manual.ExpiresAtEpochMs}", NotificationId(AlertChannel.Pacing, $"pace-expire:{manual.ExpiresAtEpochMs}"),
                    SectionFromWire(result.SectionId));
            }
        }
    }

    private static IEnumerable<ScheduledWake> ResetWakes(UsageSnapshot current, long nowMs)
    {
        foreach (var provider in current.ProviderList)
        foreach (var meter in provider.MeterList)
        {
            var group = ResetDetector.NotifyGroup(meter.Id) ?? (meter.Id.StartsWith("gemini.", StringComparison.Ordinal) ? meter.Id : null);
            if (group is null || meter.ResetsAtEpochMs is null) continue;
            var at = meter.ResetsAtEpochMs.Value + ResetWakePaddingMs;
            if (at <= nowMs || at - nowMs > MaxWakeAheadMs) continue;
            var section = SectionForGroup(group) ?? SectionForMeter(provider.Id, meter.Id);
            yield return new ScheduledWake($"timed-reset-{group}", at, section);
        }
    }

    private static IEnumerable<ScheduledWake> PacingWakes(IEnumerable<PacingResult> results, long nowMs)
    {
        foreach (var result in results)
        {
            if (result.Kind != PaceKind.FiveAndWeekly || result.NextLatestStartEpochMs is not { } latest) continue;
            var section = SectionFromWire(result.SectionId);
            if (result.ComfortableStartEpochMs is { } c && c > nowMs && c - nowMs <= MaxWakeAheadMs)
                yield return new ScheduledWake($"timed-pace-{result.SectionId}-comfortable", c, section, result.WeeklyMeterId);
            if (result.FeasibleStartEpochMs is { } f && f > nowMs && f - nowMs <= MaxWakeAheadMs)
                yield return new ScheduledWake($"timed-pace-{result.SectionId}-feasible", f, section, result.WeeklyMeterId);
            var missedAt = latest + ResetWakePaddingMs;
            if (missedAt > nowMs && missedAt - nowMs <= MaxWakeAheadMs)
                yield return new ScheduledWake($"timed-pace-{result.SectionId}-missed", missedAt, section, result.WeeklyMeterId);
        }
    }

    private static AlertToPost Alert(AlertChannel channel, string title, string body, string key) =>
        new(channel, title, body, key, NotificationId(channel, key));

    /// <summary>
    /// Alerts sharing a notification id replace each other once posted; within one batch only
    /// the last one (the most up-to-date figure) is worth sending at all.
    /// </summary>
    public static IReadOnlyList<AlertToPost> LatestPerNotification(IReadOnlyList<AlertToPost> alerts) =>
        alerts.Where((alert, i) => !alerts.Skip(i + 1).Any(later => later.NotificationId == alert.NotificationId)).ToList();

    public static int NotificationId(AlertChannel channel, string key)
    {
        var baseId = channel == AlertChannel.Restored ? 4200 : 5300;
        return baseId + (key.GetHashCode() & 0x3FF);
    }

    private static SoftwareSectionId? SectionFromWire(string sectionId)
    {
        try { return SoftwareSectionIds.FromWire(sectionId); }
        catch { return null; }
    }

    private static string DisplayName(string sectionId)
    {
        try { return SoftwareSectionIds.FromWire(sectionId).Title(); }
        catch { return sectionId; }
    }
}
