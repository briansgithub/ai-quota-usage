using UsageWidget;
using Xunit;

namespace UsageWidget.Tests;

public class UsageAlertEngineTest
{
    private const long Now = 2_000_000_000_000L;
    private const long Hour = 3_600_000L;
    private static readonly AlertPreferences Prefs = new();

    [Fact]
    public void RestoredEventIsDedupedOnSecondEvaluate()
    {
        var prevReset = Now - 20_000L;
        var previous = OpenaiSnapshot(Now - Hour, 3.0, prevReset, 80.0, Now + 40 * Hour);
        var current = OpenaiSnapshot(Now, 100.0, Now + 5 * Hour, 80.0, Now + 40 * Hour);
        var first = UsageAlertEngine.Evaluate(previous, current, Now, Prefs, Array.Empty<string>());
        Assert.Equal(1, first.Alerts.Count(a => a.Channel == AlertChannel.Restored));
        Assert.Contains("5-hour", first.Alerts.First(a => a.Channel == AlertChannel.Restored).Title);
        var second = UsageAlertEngine.Evaluate(previous, current, Now, Prefs, first.NewSeenKeys);
        Assert.DoesNotContain(second.Alerts, a => a.Channel == AlertChannel.Restored);
    }

    [Fact]
    public void FiveHourResetSharesTheThresholdNotificationSlot()
    {
        var previous = OpenaiSnapshot(Now - Hour, 3.0, Now - 20_000L, 5.0, Now - 20_000L);
        var current = OpenaiSnapshot(Now, 100.0, Now + 5 * Hour, 100.0, Now + 160 * Hour);
        var alerts = UsageAlertEngine.Evaluate(previous, current, Now, Prefs, Array.Empty<string>())
            .Alerts.Where(a => a.Channel == AlertChannel.Restored).ToList();
        var five = Assert.Single(alerts, a => a.Body.Contains("5-hour"));
        var weekly = Assert.Single(alerts, a => a.Body.Contains("weekly"));
        Assert.Equal(QuotaRuleId.CodexFiveHour.NotificationId(), five.NotificationId);
        Assert.NotEqual(QuotaRuleId.CodexWeekly.NotificationId(), weekly.NotificationId);
    }

    [Fact]
    public void FiveHourResetClearsItsSlotEvenWithResetAlertsOff()
    {
        var previous = OpenaiSnapshot(Now - Hour, 3.0, Now - 20_000L, 5.0, Now - 20_000L);
        var current = OpenaiSnapshot(Now, 100.0, Now + 5 * Hour, 100.0, Now + 160 * Hour);
        var plan = UsageAlertEngine.Evaluate(previous, current, Now, Prefs with { NotifyUsageRestored = false }, Array.Empty<string>());
        Assert.Equal(new[] { QuotaRuleId.CodexFiveHour.NotificationId() }, plan.ClearedNotificationIds);

        var unchanged = OpenaiSnapshot(Now - Hour, 3.0, Now + Hour, 5.0, Now + 40 * Hour);
        var sameWindow = OpenaiSnapshot(Now, 2.0, Now + Hour, 5.0, Now + 40 * Hour);
        Assert.Empty(UsageAlertEngine.Evaluate(unchanged, sameWindow, Now, Prefs, Array.Empty<string>()).ClearedNotificationIds);
    }

    [Fact]
    public void LatestPerNotificationDropsSupersededAlertsInTheSameBatch()
    {
        static AlertToPost A(int id, string body) => new(AlertChannel.Quota, "t", body, body, id);
        var kept = UsageAlertEngine.LatestPerNotification(new[]
        {
            A(6405, "Claude reset"), A(6406, "weekly"), A(6405, "Claude: 20% session quota used")
        });
        Assert.Equal(new[] { "weekly", "Claude: 20% session quota used" }, kept.Select(a => a.Body));
    }

    [Fact]
    public void QuietHoursSuppressAlertsButKeepWakesAndDoNotDedupe()
    {
        var local = DateTime.SpecifyKind(new DateTime(2026, 11, 6, 1, 0, 0), DateTimeKind.Unspecified);
        var epoch = NyTime.ToUnixMs(TimeZoneInfo.ConvertTimeToUtc(local, NyTime.Zone));
        var prevReset = epoch - 10_000L;
        var previous = OpenaiSnapshot(epoch - Hour, 1.0, prevReset, 48.0, epoch + 30 * Hour);
        var current = OpenaiSnapshot(epoch, 100.0, epoch + 5 * Hour, 48.0, epoch + 30 * Hour);
        var plan = UsageAlertEngine.Evaluate(previous, current, epoch, Prefs with { QuietHoursEnabled = true }, Array.Empty<string>());
        Assert.Empty(plan.Alerts);
        Assert.Empty(plan.NewSeenKeys);
        Assert.Contains(plan.Wakes, w => w.UniqueName.StartsWith("timed-reset-"));
    }

    [Fact]
    public void RemainingJumpOverThresholdNotifiesWeekly()
    {
        var previous = OpenaiSnapshot(Now - Hour, 50.0, Now + 2 * Hour, 10.0, Now + 4 * Hour);
        var current = OpenaiSnapshot(Now, 50.0, Now + 2 * Hour, 100.0, Now + 7 * 24 * Hour);
        var plan = UsageAlertEngine.Evaluate(previous, current, Now, Prefs, Array.Empty<string>());
        Assert.Contains(plan.Alerts, a => a.Title.Contains("weekly", StringComparison.OrdinalIgnoreCase));
        Assert.All(plan.Alerts, a => Assert.Equal(SoftwareSectionId.Codex, a.Section));
    }

    [Theory]
    [InlineData("openai", "openai.weekly", SoftwareSectionId.Codex)]
    [InlineData("claude", "", SoftwareSectionId.Claude)]
    [InlineData("cursor", "cursor.models", SoftwareSectionId.Cursor)]
    [InlineData("cursor", "cursor.grok_bot", SoftwareSectionId.GrokBot)]
    [InlineData("gemini", "gemini.gemini-weekly", SoftwareSectionId.Gemini)]
    public void AlertsMapToTheirServiceForToastLogos(string provider, string meter, SoftwareSectionId expected)
    {
        Assert.Equal(expected, UsageAlertEngine.SectionForMeter(provider, meter));
        Assert.Null(UsageAlertEngine.SectionForMeter("unknown", ""));
        Assert.Equal(SoftwareSectionId.Claude, UsageAlertEngine.SectionForGroup("claude.weekly"));
        Assert.Equal(SoftwareSectionId.GrokBot, UsageAlertEngine.SectionForGroup("grok.weekly"));
        Assert.Null(UsageAlertEngine.SectionForGroup("other.thing"));
    }

    [Fact]
    public void ComfortableStartReminderUsesOneHourTwentyCopy()
    {
        var weekly = Now + 30 * Hour;
        var latestFirst = weekly - 20 * Hour;
        var comfortable = latestFirst - PacingPolicy.ComfortableLeadMs;
        var previous = OpenaiSnapshot(comfortable - Hour, 100.0, comfortable + 5 * Hour, 48.0, weekly);
        var current = OpenaiSnapshot(comfortable, 100.0, comfortable + 5 * Hour, 48.0, weekly);
        var plan = UsageAlertEngine.Evaluate(previous, current, comfortable + 1_000L, Prefs, Array.Empty<string>());
        var reminder = plan.Alerts.First(a => a.DedupeKey.Contains("comfortable"));
        Assert.Contains("to stay on pace", reminder.Body);
        Assert.True(reminder.Body.Contains("1h 20m") || reminder.Body.Contains("1h"));
        Assert.Equal(AlertChannel.Pacing, reminder.Channel);
    }

    [Fact]
    public void MissedWindowAlertAndDisabledTypeIsSkipped()
    {
        var weekly = Now + 30 * Hour;
        var afterMiss = weekly - 20 * Hour + 2_000L;
        var current = OpenaiSnapshot(afterMiss, 100.0, afterMiss + 5 * Hour, 48.0, weekly);
        var previous = current with { FetchedAtEpochMs = afterMiss - Hour };
        var on = UsageAlertEngine.Evaluate(previous, current, afterMiss, Prefs, Array.Empty<string>());
        Assert.Contains(on.Alerts, a => a.DedupeKey.StartsWith("pace-missed:"));
        var off = UsageAlertEngine.Evaluate(previous, current, afterMiss, Prefs with { NotifyPacingMissed = false }, Array.Empty<string>());
        Assert.DoesNotContain(off.Alerts, a => a.DedupeKey.StartsWith("pace-missed:"));
    }

    [Fact]
    public void SchedulesResetWakeShortlyAfterKnownResetTime()
    {
        var resetAt = Now + 90 * 60_000L;
        var current = OpenaiSnapshot(Now, 10.0, resetAt, 80.0, Now + 40 * Hour);
        var plan = UsageAlertEngine.Evaluate(UsageSnapshot.Empty(Now - Hour), current, Now, Prefs, Array.Empty<string>());
        var wake = plan.Wakes.First(w => w.UniqueName == "timed-reset-codex.five_hour");
        Assert.Equal(resetAt + UsageAlertEngine.ResetWakePaddingMs, wake.AtEpochMs);
    }

    [Fact]
    public void SchedulesResetWakesEvenWhenRestoredAlertsDisabledAndIncludesGemini()
    {
        var resetAt = Now + 60 * 60_000L;
        var current = new UsageSnapshot(Now, Providers: new[]
        {
            new ProviderSnapshot("openai", "ChatGPT / Codex", "OK", Meters: new[]
            {
                new UsageMeter("openai.five_hour", "5-hour", UsedPercent: 50, RemainingPercent: 50, ResetsAtEpochMs: resetAt)
            }),
            new ProviderSnapshot("gemini", "Gemini", "OK", Meters: new[]
            {
                new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: 40, RemainingPercent: 60, ResetsAtEpochMs: resetAt)
            })
        });
        var plan = UsageAlertEngine.Evaluate(UsageSnapshot.Empty(Now - Hour), current, Now, Prefs with { NotifyUsageRestored = false }, Array.Empty<string>());
        Assert.Contains(plan.Wakes, w => w.UniqueName == "timed-reset-codex.five_hour");
        Assert.Contains(plan.Wakes, w => w.UniqueName == "timed-reset-gemini.gemini-5h");
    }

    [Fact]
    public void NotificationDedupeDropsOldestAfterCap()
    {
        var seen = Enumerable.Range(1, NotificationDedupe.MaxKeys).Select(i => $"k{i}").ToList();
        var next = NotificationDedupe.Remember(seen, "new");
        Assert.Equal(NotificationDedupe.MaxKeys, next.Count);
        Assert.Contains("new", next);
        Assert.DoesNotContain("k1", next);
        Assert.False(NotificationDedupe.ShouldNotify(next, "new"));
        Assert.True(NotificationDedupe.ShouldNotify(next, "k1"));
    }

    [Fact]
    public void ExpiringManualResetPostsPacingAlert()
    {
        var current = OpenaiSnapshot(Now, 100.0, Now + 5 * Hour, 10.0, Now + 40 * Hour);
        var openai = current.ProviderList[0] with
        {
            ManualResets = new ManualResets(1, new[] { new ManualResetCredit(Now + 8 * Hour, "available") })
        };
        current = current with { Providers = new[] { openai } };
        var plan = UsageAlertEngine.Evaluate(current with { FetchedAtEpochMs = Now - Hour }, current, Now, Prefs, Array.Empty<string>());
        Assert.Contains(plan.Alerts, a => a.DedupeKey.StartsWith("pace-expire:"));
    }

    [Fact]
    public void GlobalResetAlertsWhenAnyModelReturnsTo100BeforeScheduledReset()
    {
        var scheduled = Now + 24 * Hour;
        var previous = new UsageSnapshot(Now - Hour, Providers: new[]
        {
            new ProviderSnapshot("gemini", "Gemini", "OK", Meters: new[]
            {
                new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: 40, RemainingPercent: 60, ResetsAtEpochMs: scheduled)
            }),
            new ProviderSnapshot("openai", "ChatGPT / Codex", "OK", Meters: new[]
            {
                new UsageMeter("openai.weekly", "Weekly", UsedPercent: 10, RemainingPercent: 90, ResetsAtEpochMs: scheduled)
            })
        });
        var current = new UsageSnapshot(Now, Providers: new[]
        {
            new ProviderSnapshot("gemini", "Gemini", "OK", Meters: new[]
            {
                new UsageMeter("gemini.gemini-5h", "Gemini 5-hour", UsedPercent: 0, RemainingPercent: 100, ResetsAtEpochMs: scheduled + 5 * Hour)
            }),
            new ProviderSnapshot("openai", "ChatGPT / Codex", "OK", Meters: new[]
            {
                new UsageMeter("openai.weekly", "Weekly", UsedPercent: 0, RemainingPercent: 100, ResetsAtEpochMs: scheduled + 7 * 24 * Hour)
            })
        });

        var plan = UsageAlertEngine.Evaluate(previous, current, Now, Prefs, Array.Empty<string>());
        var globals = plan.Alerts.Where(a => a.DedupeKey.StartsWith("global-reset:")).ToList();
        Assert.Equal(2, globals.Count);
        Assert.Contains(globals, a => a.Title == "Global reset: Gemini 5-hour");
        Assert.Contains(globals, a => a.Title == "Global reset: Codex Weekly");

        var disabled = UsageAlertEngine.Evaluate(previous, current, Now, Prefs with { NotifyGlobalResets = false }, Array.Empty<string>());
        Assert.DoesNotContain(disabled.Alerts, a => a.DedupeKey.StartsWith("global-reset:"));

        var withManualPrev = previous with
        {
            Providers = previous.ProviderList.Select(p => p.Id == "openai" ? p with { ManualResets = new ManualResets(1) } : p).ToList()
        };
        var withManualCurr = current with
        {
            Providers = current.ProviderList.Select(p => p.Id == "openai" ? p with { ManualResets = new ManualResets(0) } : p).ToList()
        };
        var manualPlan = UsageAlertEngine.Evaluate(withManualPrev, withManualCurr, Now, Prefs, Array.Empty<string>());
        Assert.DoesNotContain(manualPlan.Alerts, a => a.DedupeKey.StartsWith("global-reset:openai."));

        var atScheduled = UsageAlertEngine.Evaluate(previous, current, scheduled, Prefs, Array.Empty<string>());
        Assert.DoesNotContain(atScheduled.Alerts, a => a.DedupeKey.StartsWith("global-reset:"));
    }

    [Fact]
    public void NewManualResetGrantAlertsWhenAddedForAnyModel()
    {
        var previous = OpenaiSnapshot(Now - Hour, 50.0, Now + 2 * Hour, 40.0, Now + 40 * Hour);
        var expiry = Now + 30 * 24 * Hour;
        var openai = previous.ProviderList[0] with
        {
            ManualResets = new ManualResets(1, new[] { new ManualResetCredit(expiry, "available", "Full reset (Weekly + 5 hr)") })
        };
        var current = previous with { FetchedAtEpochMs = Now, Providers = new[] { openai } };

        var first = UsageAlertEngine.Evaluate(previous, current, Now, Prefs, Array.Empty<string>());
        var granted = Assert.Single(first.Alerts, a => a.DedupeKey.StartsWith("manual-reset-granted:"));
        Assert.Equal("New Codex manual reset", granted.Title);
        Assert.Contains("Full reset (Weekly + 5 hr)", granted.Body);

        var deduped = UsageAlertEngine.Evaluate(previous, current, Now, Prefs, first.NewSeenKeys);
        Assert.DoesNotContain(deduped.Alerts, a => a.DedupeKey.StartsWith("manual-reset-granted:"));

        var disabled = UsageAlertEngine.Evaluate(previous, current, Now, Prefs with { NotifyNewManualResets = false }, Array.Empty<string>());
        Assert.DoesNotContain(disabled.Alerts, a => a.DedupeKey.StartsWith("manual-reset-granted:"));

        var initial = UsageAlertEngine.Evaluate(UsageSnapshot.Empty(Now - Hour), current, Now, Prefs, Array.Empty<string>());
        Assert.DoesNotContain(initial.Alerts, a => a.DedupeKey.StartsWith("manual-reset-granted:"));
    }

    [Fact]
    public void SlackAlertRequiresKnownWeeklyRemaining()
    {
        var missing = ClaudeSlackPlan();
        var unknown = ClaudeSlackPlan(new UsageMeter("claude.weekly", "Weekly", ResetsAtEpochMs: Now + Hour));

        foreach (var plan in new[] { missing, unknown })
        {
            Assert.DoesNotContain(plan.Alerts, a => a.DedupeKey.StartsWith("pace-critical:"));
            Assert.DoesNotContain(plan.NewSeenKeys, k => k.StartsWith("pace-critical:"));
        }
    }

    [Fact]
    public void SlackAlertSkipsDepletedWeeklyQuota()
    {
        var plan = ClaudeSlackPlan(
            new UsageMeter("claude.five_hour", "Session", RemainingPercent: 0.0, ResetsAtEpochMs: Now + 5 * Hour),
            new UsageMeter("claude.weekly", "Weekly", RemainingPercent: 0.0, ResetsAtEpochMs: Now + Hour));

        Assert.DoesNotContain(plan.Alerts, a => a.DedupeKey.StartsWith("pace-critical:"));
        Assert.DoesNotContain(plan.NewSeenKeys, k => k.StartsWith("pace-critical:"));
    }

    [Fact]
    public void SlackAlertPostsWithPositiveWeeklyQuotaEvenWithoutSessionData()
    {
        var plan = ClaudeSlackPlan(new UsageMeter("claude.weekly", "Weekly", UsedPercent: 88.0, ResetsAtEpochMs: Now + Hour));

        var alert = Assert.Single(plan.Alerts, a => a.DedupeKey.StartsWith("pace-critical:"));
        Assert.Contains(alert.DedupeKey, plan.NewSeenKeys);
    }

    [Fact]
    public void SlackAlertDoesNotUseOpusQuotaForClaudeSharedLimit()
    {
        var plan = ClaudeSlackPlan(
            new UsageMeter("claude.weekly", "Weekly", RemainingPercent: 0.0, ResetsAtEpochMs: Now + Hour),
            new UsageMeter("claude.weekly_opus", "Weekly Opus", RemainingPercent: 12.0, ResetsAtEpochMs: Now + Hour));

        Assert.DoesNotContain(plan.Alerts, a => a.DedupeKey.StartsWith("pace-critical:"));
    }

    [Fact]
    public void MutedAlertSectionsSuppressUsageAndQuotaAlertsForThatModelOnly()
    {
        var scheduled = Now + 24 * Hour;
        var previous = new UsageSnapshot(Now - Hour, Providers: new[]
        {
            new ProviderSnapshot("claude", "Claude", "OK", Meters: new[]
            {
                new UsageMeter("claude.weekly", "Weekly", UsedPercent: 40, RemainingPercent: 60, ResetsAtEpochMs: scheduled)
            }),
            new ProviderSnapshot("openai", "ChatGPT / Codex", "OK", Meters: new[]
            {
                new UsageMeter("openai.weekly", "Weekly", UsedPercent: 40, RemainingPercent: 60, ResetsAtEpochMs: scheduled)
            })
        });
        var current = new UsageSnapshot(Now, Providers: new[]
        {
            new ProviderSnapshot("claude", "Claude", "OK", Meters: new[]
            {
                new UsageMeter("claude.weekly", "Weekly", UsedPercent: 0, RemainingPercent: 100, ResetsAtEpochMs: scheduled + 7 * 24 * Hour)
            }),
            new ProviderSnapshot("openai", "ChatGPT / Codex", "OK", Meters: new[]
            {
                new UsageMeter("openai.weekly", "Weekly", UsedPercent: 0, RemainingPercent: 100, ResetsAtEpochMs: scheduled + 7 * 24 * Hour)
            })
        });

        var muted = new HashSet<SoftwareSectionId> { SoftwareSectionId.Claude };
        var plan = UsageAlertEngine.Evaluate(previous, current, Now, Prefs with { MutedAlertSections = muted }, Array.Empty<string>());
        Assert.DoesNotContain(plan.Alerts, a => a.Section == SoftwareSectionId.Claude);
        Assert.Contains(plan.Alerts, a => a.Section == SoftwareSectionId.Codex);

        var quotaPrefs = new QuotaThresholdPreferences(
            MasterEnabled: true,
            EnabledRules: new HashSet<string> { QuotaRuleId.ClaudeWeekly.Wire() },
            MutedAlertSections: muted);
        Assert.False(quotaPrefs.IsRuleEnabled(QuotaRuleId.ClaudeWeekly));
    }

    private static UsageAlertPlan ClaudeSlackPlan(params UsageMeter[] meters)
    {
        var current = new UsageSnapshot(
            Now,
            Providers: new[] { new ProviderSnapshot("claude", "Claude", "OK", Meters: meters) });
        return UsageAlertEngine.Evaluate(current, current, Now, Prefs, Array.Empty<string>());
    }

    private static UsageSnapshot OpenaiSnapshot(long fetchedAt, double fiveRemaining, long fiveReset, double weeklyRemaining, long weeklyReset) => new(
        fetchedAt,
        Providers: new[]
        {
            new ProviderSnapshot(
                "openai",
                "ChatGPT / Codex",
                "OK",
                Meters: new[]
                {
                    new UsageMeter("openai.five_hour", "5-hour", RemainingPercent: fiveRemaining, UsedPercent: 100.0 - fiveRemaining, ResetsAtEpochMs: fiveReset),
                    new UsageMeter("openai.weekly", "Weekly", RemainingPercent: weeklyRemaining, UsedPercent: 100.0 - weeklyRemaining, ResetsAtEpochMs: weeklyReset)
                })
        });
}
