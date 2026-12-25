package com.usagewidget.data

import android.content.Context
import com.usagewidget.domain.AlertPreferences
import com.usagewidget.domain.DisplayPreferences
import com.usagewidget.domain.PaceEstimate
import com.usagewidget.domain.PaceSample
import com.usagewidget.domain.PacingPolicy
import com.usagewidget.domain.RatioLearner
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.domain.QuietHours
import com.usagewidget.domain.QuotaRuleId
import com.usagewidget.domain.QuotaThresholdPreferences
import com.usagewidget.domain.QuotaThresholdState
import com.usagewidget.domain.QuotaThresholds
import com.usagewidget.domain.RefreshSchedule
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.encodeToString
import com.usagewidget.domain.ProviderCadence
import com.usagewidget.domain.ProviderId
import kotlinx.serialization.json.Json

class AppSettings private constructor(context: Context) {
    private val prefs = context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
    private val _nextRefreshAtEpochMs = MutableStateFlow(prefs.getLong(KEY_NEXT_REFRESH, 0L))
    val nextRefreshAtEpochMs: StateFlow<Long> = _nextRefreshAtEpochMs
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }
    private val _alertPreferences = MutableStateFlow(readAlertPreferences())
    val alertPreferences: StateFlow<AlertPreferences> = _alertPreferences.asStateFlow()
    private val _quotaPreferences = MutableStateFlow(readQuotaPreferences())
    val quotaPreferences: StateFlow<QuotaThresholdPreferences> = _quotaPreferences.asStateFlow()
    private val _displayPreferences = MutableStateFlow(readDisplayPreferences())
    val displayPreferences: StateFlow<DisplayPreferences> = _displayPreferences.asStateFlow()

    var failureNotificationsEnabled: Boolean
        get() = prefs.getBoolean(KEY_NOTIFY, true)
        set(value) {
            prefs.edit().putBoolean(KEY_NOTIFY, value).apply()
            publishAlerts()
        }

    var percentPerFiveHourWindow: Double
        get() = PacingPolicy.clampPercentPerWindow(
            prefs.getFloat(KEY_PACE_PCT, PacingPolicy.DEFAULT_PERCENT_PER_WINDOW.toFloat()).toDouble()
        )
        set(value) {
            prefs.edit().putFloat(KEY_PACE_PCT, PacingPolicy.clampPercentPerWindow(value).toFloat()).apply()
            publishAlerts()
        }

    /** Learn each model's weekly % per 5-hour window from usage ([RatioLearner]). */
    var learnPaceRate: Boolean
        get() = prefs.getBoolean(KEY_PACE_LEARN, true)
        set(value) {
            prefs.edit().putBoolean(KEY_PACE_LEARN, value).apply()
            publishAlerts()
        }

    /** Also show each model's rolling last-3-windows (15-hour) ratio next to the blended rate. */
    var showRecentPaceRate: Boolean
        get() = prefs.getBoolean(KEY_PACE_SHOW_RECENT, false)
        set(value) {
            prefs.edit().putBoolean(KEY_PACE_SHOW_RECENT, value).apply()
            publishAlerts()
        }

    /** Treat 1–10 AM as unusable: even pace and slack count only usable hours ([com.usagewidget.domain.UsableHours]). */
    var excludeOvernightHours: Boolean
        get() = prefs.getBoolean(KEY_EXCLUDE_OVERNIGHT, false)
        set(value) {
            prefs.edit().putBoolean(KEY_EXCLUDE_OVERNIGHT, value).apply()
            publishAlerts()
        }

    fun paceSamples(): List<PaceSample> {
        val raw = prefs.getString(KEY_PACE_SAMPLES, "") ?: ""
        if (raw.isBlank()) return emptyList()
        return runCatching { json.decodeFromString<List<PaceSample>>(raw) }.getOrDefault(emptyList())
    }

    @Volatile private var cachedLearnedRates: Map<String, Double>? = null

    private fun learnedRatesStored(): Map<String, Double> {
        cachedLearnedRates?.let { return it }
        val raw = prefs.getString(KEY_PACE_LEARNED, "") ?: ""
        val parsed = if (raw.isBlank()) {
            emptyMap()
        } else {
            runCatching { json.decodeFromString<Map<String, Double>>(raw) }.getOrDefault(emptyMap())
        }
        cachedLearnedRates = parsed
        return parsed
    }

    /** Called after every refresh: adds this round's usage, then re-learns the per-model rates. */
    fun recordPaceSamples(previous: UsageSnapshot, current: UsageSnapshot, nowMs: Long) {
        val samples = RatioLearner.observe(paceSamples(), previous, current, nowMs)
        prefs.edit().putString(KEY_PACE_SAMPLES, json.encodeToString(samples)).apply()
        relearnPaceRates(current, nowMs)
    }

    /** Recomputes the learned rates (e.g. after the starting guess changed). */
    fun relearnPaceRates(snapshot: UsageSnapshot, nowMs: Long = System.currentTimeMillis()) {
        val learned = RatioLearner.learnedRates(paceSamples(), snapshot, percentPerFiveHourWindow, nowMs)
        cachedLearnedRates = learned
        prefs.edit().putString(KEY_PACE_LEARNED, json.encodeToString(learned)).apply()
        publishAlerts()
    }

    fun paceEstimates(snapshot: UsageSnapshot, nowMs: Long = System.currentTimeMillis()): List<PaceEstimate> =
        RatioLearner.estimates(paceSamples(), snapshot, percentPerFiveHourWindow, nowMs)

    var notifyUsageRestored: Boolean
        get() = prefs.getBoolean(KEY_NOTIFY_RESTORED, true)
        set(value) {
            prefs.edit().putBoolean(KEY_NOTIFY_RESTORED, value).apply()
            publishAlerts()
        }

    var notifyGlobalResets: Boolean
        get() = prefs.getBoolean(KEY_NOTIFY_GLOBAL_RESETS, true)
        set(value) {
            prefs.edit().putBoolean(KEY_NOTIFY_GLOBAL_RESETS, value).apply()
            publishAlerts()
        }

    var notifyNewManualResets: Boolean
        get() = prefs.getBoolean(KEY_NOTIFY_NEW_MANUAL_RESETS, true)
        set(value) {
            prefs.edit().putBoolean(KEY_NOTIFY_NEW_MANUAL_RESETS, value).apply()
            publishAlerts()
        }

    var notifyPacingReminders: Boolean
        get() = prefs.getBoolean(KEY_NOTIFY_PACE, true)
        set(value) {
            prefs.edit().putBoolean(KEY_NOTIFY_PACE, value).apply()
            publishAlerts()
        }

    var notifyPacingMissed: Boolean
        get() = prefs.getBoolean(KEY_NOTIFY_MISSED, true)
        set(value) {
            prefs.edit().putBoolean(KEY_NOTIFY_MISSED, value).apply()
            publishAlerts()
        }

    val mutedAlertSections: Set<com.usagewidget.domain.SoftwareSectionId>
        get() = prefs.getStringSet(KEY_MUTED_ALERT_SECTIONS, emptySet())
            ?.mapNotNull { wire -> runCatching { com.usagewidget.domain.SoftwareSectionId.fromWire(wire) }.getOrNull() }
            ?.toSet()
            .orEmpty()

    fun setSectionAlertsEnabled(section: com.usagewidget.domain.SoftwareSectionId, enabled: Boolean) {
        val current = mutedAlertSections
        val next = if (enabled) current - section else current + section
        if (next == current) return
        prefs.edit().putStringSet(KEY_MUTED_ALERT_SECTIONS, next.map { it.wireName }.toSet()).apply()
        publishAlerts()
        publishQuota()
    }

    var quietHoursEnabled: Boolean
        get() = prefs.getBoolean(KEY_QUIET, false)
        set(value) {
            prefs.edit().putBoolean(KEY_QUIET, value).apply()
            publishAlerts()
        }

    var quietHoursStartHour: Int
        get() = prefs.getInt(KEY_QUIET_START, QuietHours.DEFAULT_START_HOUR)
        set(value) {
            prefs.edit().putInt(KEY_QUIET_START, value).apply()
            publishAlerts()
        }

    var quietHoursEndHour: Int
        get() = prefs.getInt(KEY_QUIET_END, QuietHours.DEFAULT_END_HOUR)
        set(value) {
            prefs.edit().putInt(KEY_QUIET_END, value).apply()
            publishAlerts()
        }

    var lastPeriodicRunEpochMs: Long
        get() = prefs.getLong(KEY_LAST_PERIODIC, 0L)
        private set(value) {
            prefs.edit().putLong(KEY_LAST_PERIODIC, value).apply()
        }

    var enqueuedPeriodicIntervalMs: Long
        get() = prefs.getLong(KEY_PERIODIC_INTERVAL, 0L)
        set(value) {
            prefs.edit().putLong(KEY_PERIODIC_INTERVAL, value).apply()
        }

    fun lastNotifiedAt(sectionId: String): Long = prefs.getLong(notifyKey(sectionId), 0L)

    fun markNotified(sectionId: String, atEpochMs: Long) {
        prefs.edit().putLong(notifyKey(sectionId), atEpochMs).apply()
    }

    fun clearNotified(sectionId: String) {
        prefs.edit().remove(notifyKey(sectionId)).apply()
    }

    fun onPeriodicRun(nowMs: Long) {
        lastPeriodicRunEpochMs = nowMs
        setNextRefreshAt(nowMs + RefreshSchedule.INTERVAL_MS)
    }

    fun armNextRefreshFromNow(nowMs: Long) {
        setNextRefreshAt(nowMs + RefreshSchedule.INTERVAL_MS)
    }

    fun armNextRefreshIfUnarmed(nowMs: Long) {
        if (_nextRefreshAtEpochMs.value <= 0L) {
            armNextRefreshFromNow(nowMs)
        }
    }

    var quotaAlertsEnabled: Boolean
        get() = prefs.getBoolean(KEY_QUOTA_MASTER, true)
        set(value) {
            prefs.edit().putBoolean(KEY_QUOTA_MASTER, value).apply()
            publishQuota()
        }

    var quotaThresholdsCsv: String
        get() = prefs.getString(KEY_QUOTA_THRESHOLDS, null) ?: QuotaThresholds.DEFAULT_CSV
        set(value) {
            prefs.edit().putString(KEY_QUOTA_THRESHOLDS, QuotaThresholds.toCsv(QuotaThresholds.parseCsv(value))).apply()
            publishQuota()
        }

    var quotaGrokWeeklyEnabled: Boolean
        get() = prefs.getBoolean(KEY_QUOTA_GROK, QuotaRuleId.GROK_WEEKLY.defaultEnabled)
        set(value) {
            prefs.edit().putBoolean(KEY_QUOTA_GROK, value).apply()
            publishQuota()
        }

    var quotaCursorModelsEnabled: Boolean
        get() = prefs.getBoolean(KEY_QUOTA_MODELS, QuotaRuleId.CURSOR_MODELS.defaultEnabled)
        set(value) {
            prefs.edit().putBoolean(KEY_QUOTA_MODELS, value).apply()
            publishQuota()
        }

    var quotaCodexFiveHourEnabled: Boolean
        get() = prefs.getBoolean(KEY_QUOTA_CODEX_FIVE, QuotaRuleId.CODEX_FIVE_HOUR.defaultEnabled)
        set(value) {
            prefs.edit().putBoolean(KEY_QUOTA_CODEX_FIVE, value).apply()
            publishQuota()
        }

    var quotaCodexWeeklyEnabled: Boolean
        get() = prefs.getBoolean(KEY_QUOTA_CODEX_WEEKLY, QuotaRuleId.CODEX_WEEKLY.defaultEnabled)
        set(value) {
            prefs.edit().putBoolean(KEY_QUOTA_CODEX_WEEKLY, value).apply()
            publishQuota()
        }

    var quotaClaudeFiveHourEnabled: Boolean
        get() = prefs.getBoolean(KEY_QUOTA_CLAUDE_FIVE, QuotaRuleId.CLAUDE_FIVE_HOUR.defaultEnabled)
        set(value) {
            prefs.edit().putBoolean(KEY_QUOTA_CLAUDE_FIVE, value).apply()
            publishQuota()
        }

    var quotaGeminiEnabled: Boolean
        get() = prefs.getBoolean("quota_gemini_enabled", false)
        set(value) { prefs.edit().putBoolean("quota_gemini_enabled", value).apply(); publishQuota() }

    var quotaGeminiWebEnabled: Boolean
        get() = prefs.getBoolean("quota_gemini_web_enabled", false)
        set(value) { prefs.edit().putBoolean("quota_gemini_web_enabled", value).apply(); publishQuota() }

    var quotaAllmodelsEnabled: Boolean
        get() = prefs.getBoolean("quota_allmodels_enabled", false)
        set(value) { prefs.edit().putBoolean("quota_allmodels_enabled", value).apply(); publishQuota() }

    var quotaClaudeWeeklyEnabled: Boolean
        get() = prefs.getBoolean(KEY_QUOTA_CLAUDE_WEEKLY, QuotaRuleId.CLAUDE_WEEKLY.defaultEnabled)
        set(value) {
            prefs.edit().putBoolean(KEY_QUOTA_CLAUDE_WEEKLY, value).apply()
            publishQuota()
        }

    var showCursorOnDemand: Boolean
        get() = prefs.getBoolean(KEY_SHOW_CURSOR_ON_DEMAND, true)
        set(value) {
            prefs.edit().putBoolean(KEY_SHOW_CURSOR_ON_DEMAND, value).apply()
            publishDisplay()
        }

    var showGrokOnDemand: Boolean
        get() = prefs.getBoolean(KEY_SHOW_GROK_ON_DEMAND, true)
        set(value) {
            prefs.edit().putBoolean(KEY_SHOW_GROK_ON_DEMAND, value).apply()
            publishDisplay()
        }

    /** Hide bars whose weekly/monthly quota is spent (see [com.usagewidget.domain.UsageRemaining]). */
    var onlyUsageRemaining: Boolean
        get() = prefs.getBoolean(KEY_ONLY_USAGE_REMAINING, false)
        set(value) {
            prefs.edit().putBoolean(KEY_ONLY_USAGE_REMAINING, value).apply()
            publishDisplay()
        }

    /** With [onlyUsageRemaining]: keep reset times for the models it hides (see [com.usagewidget.domain.UsageRemaining]). */
    var keepResetTimes: Boolean
        get() = prefs.getBoolean(KEY_KEEP_RESET_TIMES, false)
        set(value) {
            prefs.edit().putBoolean(KEY_KEEP_RESET_TIMES, value).apply()
            publishDisplay()
        }

    /** Widget only: group bars by limit length, then by software (see [com.usagewidget.domain.LimitGrouping]). */
    var groupByLimit: Boolean
        get() = prefs.getBoolean(KEY_GROUP_BY_LIMIT, false)
        set(value) {
            prefs.edit().putBoolean(KEY_GROUP_BY_LIMIT, value).apply()
            publishDisplay()
        }

    /** Widget only, with [groupByLimit]: list short (5-hr) limits above long ones. */
    var shortLimitsFirst: Boolean
        get() = prefs.getBoolean(KEY_SHORT_LIMITS_FIRST, false)
        set(value) {
            prefs.edit().putBoolean(KEY_SHORT_LIMITS_FIRST, value).apply()
            publishDisplay()
        }

    val hiddenWidgetBars: Set<String>
        get() = prefs.getStringSet(KEY_HIDDEN_WIDGET_BARS, emptySet())?.toSet().orEmpty()

    fun setWidgetBarVisible(meterId: String, visible: Boolean) {
        val current = hiddenWidgetBars
        val next = if (visible) current - meterId else current + meterId
        if (next == current) return
        prefs.edit().putStringSet(KEY_HIDDEN_WIDGET_BARS, next).apply()
        publishDisplay()
    }

    val widgetSectionOrder: List<com.usagewidget.domain.SoftwareSectionId>
        get() {
            val raw = prefs.getString(KEY_WIDGET_SECTION_ORDER, null)
            return com.usagewidget.domain.WidgetBars.parseSectionOrder(raw?.split(','))
        }

    fun setWidgetSectionOrder(order: List<com.usagewidget.domain.SoftwareSectionId>) {
        val next = com.usagewidget.domain.WidgetBars.normalizeSectionOrder(order)
        if (next == widgetSectionOrder && prefs.contains(KEY_WIDGET_SECTION_ORDER)) return
        prefs.edit().putString(KEY_WIDGET_SECTION_ORDER, next.joinToString(",") { it.wireName }).apply()
        publishDisplay()
    }

    fun moveWidgetSection(section: com.usagewidget.domain.SoftwareSectionId, delta: Int) {
        val current = widgetSectionOrder
        val next = com.usagewidget.domain.WidgetBars.moveSection(current, section, delta)
        if (next == current) return
        prefs.edit().putString(KEY_WIDGET_SECTION_ORDER, next.joinToString(",") { it.wireName }).apply()
        publishDisplay()
    }

    fun wantsNotificationPermission(): Boolean =
        failureNotificationsEnabled || notifyUsageRestored || notifyGlobalResets ||
            notifyNewManualResets || notifyPacingReminders ||
            notifyPacingMissed || quotaAlertsEnabled

    fun seenAlertKeys(): LinkedHashSet<String> {
        val raw = prefs.getString(KEY_SEEN_ALERTS, "") ?: ""
        if (raw.isBlank()) return LinkedHashSet()
        return raw.split('\n').filter { it.isNotBlank() }.toCollection(LinkedHashSet())
    }

    fun replaceSeenAlertKeys(keys: Set<String>) {
        prefs.edit().putString(KEY_SEEN_ALERTS, keys.joinToString("\n")).apply()
    }

    fun quotaFiredStates(): Map<String, QuotaThresholdState> {
        val raw = prefs.getString(KEY_QUOTA_STATES, "") ?: ""
        if (raw.isBlank()) return emptyMap()
        return runCatching {
            json.decodeFromString<Map<String, QuotaThresholdState>>(raw)
        }.getOrDefault(emptyMap())
    }

    fun replaceQuotaFiredStates(states: Map<String, QuotaThresholdState>) {
        prefs.edit().putString(KEY_QUOTA_STATES, json.encodeToString(states)).apply()
    }

    fun quotaPreferencesValue(): QuotaThresholdPreferences = _quotaPreferences.value

    fun alertPreferencesValue(): AlertPreferences = _alertPreferences.value

    private fun readAlertPreferences(): AlertPreferences = AlertPreferences(
        percentPerWindow = percentPerFiveHourWindow,
        learnedRates = if (learnPaceRate) learnedRatesStored() else emptyMap(),
        learnPaceRate = learnPaceRate,
        showRecentPaceRate = showRecentPaceRate,
        notifyStaleFailures = failureNotificationsEnabled,
        notifyUsageRestored = notifyUsageRestored,
        notifyPacingReminders = notifyPacingReminders,
        notifyPacingMissed = notifyPacingMissed,
        quietHoursEnabled = quietHoursEnabled,
        quietHoursStartHour = quietHoursStartHour,
        quietHoursEndHour = quietHoursEndHour,
        notifyGlobalResets = notifyGlobalResets,
        notifyNewManualResets = notifyNewManualResets,
        excludeOvernightHours = excludeOvernightHours,
        mutedAlertSections = mutedAlertSections
    )

    private fun readQuotaPreferences(): QuotaThresholdPreferences {
        val enabled = buildSet {
            if (quotaGrokWeeklyEnabled) add(QuotaRuleId.GROK_WEEKLY.wire)
            if (quotaCursorModelsEnabled) add(QuotaRuleId.CURSOR_MODELS.wire)
            if (quotaCodexFiveHourEnabled) add(QuotaRuleId.CODEX_FIVE_HOUR.wire)
            if (quotaCodexWeeklyEnabled) add(QuotaRuleId.CODEX_WEEKLY.wire)
            if (quotaClaudeFiveHourEnabled) add(QuotaRuleId.CLAUDE_FIVE_HOUR.wire)
            if (quotaClaudeWeeklyEnabled) add(QuotaRuleId.CLAUDE_WEEKLY.wire)
            if (quotaGeminiEnabled) addAll(QuotaRuleId.entries.filter { it.section == com.usagewidget.domain.SoftwareSectionId.GEMINI }.map { it.wire })
            if (quotaGeminiWebEnabled) addAll(QuotaRuleId.entries.filter { it.section == com.usagewidget.domain.SoftwareSectionId.GEMINI_WEB }.map { it.wire })
            if (quotaAllmodelsEnabled) add(QuotaRuleId.ALLMODELS_CREDITS.wire)
        }
        return QuotaThresholdPreferences(
            masterEnabled = quotaAlertsEnabled,
            thresholds = QuotaThresholds.parseCsv(quotaThresholdsCsv),
            enabledRules = enabled,
            mutedAlertSections = mutedAlertSections
        )
    }

    private fun publishAlerts() {
        _alertPreferences.value = readAlertPreferences()
    }

    private fun publishQuota() {
        _quotaPreferences.value = readQuotaPreferences()
    }

    private fun readDisplayPreferences(): DisplayPreferences = DisplayPreferences(
        showCursorOnDemand = showCursorOnDemand,
        showGrokOnDemand = showGrokOnDemand,
        hiddenWidgetBars = hiddenWidgetBars,
        widgetSectionOrder = widgetSectionOrder,
        onlyUsageRemaining = onlyUsageRemaining,
        keepResetTimes = keepResetTimes,
        groupByLimit = groupByLimit,
        shortLimitsFirst = shortLimitsFirst
    )

    private fun publishDisplay() {
        _displayPreferences.value = readDisplayPreferences()
    }

    var dispatchHubUrl: String
        get() = prefs.getString(KEY_DISPATCH_HUB_URL, DEFAULT_DISPATCH_HUB_URL) ?: DEFAULT_DISPATCH_HUB_URL
        set(value) {
            prefs.edit().putString(KEY_DISPATCH_HUB_URL, value.trim().trimEnd('/')).apply()
        }

    fun dispatchPromptsCacheJson(source: String, onlyDispatched: Boolean): String =
        prefs.getString(dispatchPromptsCacheKey(source, onlyDispatched), null)
            ?: prefs.getString(KEY_DISPATCH_CACHE_JSON, "").orEmpty()

    fun saveDispatchPromptsCache(source: String, onlyDispatched: Boolean, json: String) {
        prefs.edit().putString(dispatchPromptsCacheKey(source, onlyDispatched), json).apply()
    }

    private fun dispatchPromptsCacheKey(source: String, onlyDispatched: Boolean): String =
        if (source == "all" && !onlyDispatched) KEY_DISPATCH_CACHE_JSON
        else "${KEY_DISPATCH_CACHE_JSON}_${source}_$onlyDispatched"

    var dispatchPromptsFetchedAtMs: Long
        get() = prefs.getLong(KEY_DISPATCH_FETCHED_MS, 0L)
        set(value) {
            prefs.edit().putLong(KEY_DISPATCH_FETCHED_MS, value).apply()
        }

    var dispatchPromptsError: String?
        get() = prefs.getString(KEY_DISPATCH_ERROR, null)
        set(value) {
            prefs.edit().putString(KEY_DISPATCH_ERROR, value).apply()
        }

    /** Active widget display metric ordered by utility: "mpg" (default), "tax", "per_sub", "long", "five_h". */
    var dispatchPromptMetric: String
        get() = prefs.getString(KEY_DISPATCH_METRIC, "mpg") ?: "mpg"
        set(value) {
            val norm = value.lowercase()
            prefs.edit()
                .putString(KEY_DISPATCH_METRIC, norm)
                .putBoolean(KEY_DISPATCH_USE_LONG_LIMITS, norm != "five_h")
                .apply()
        }

    /** True = show per-prompt quota as % of long (weekly/monthly) limits; false = % of 5-hour limits. */
    var dispatchPromptUseLongLimits: Boolean
        get() = prefs.getBoolean(KEY_DISPATCH_USE_LONG_LIMITS, true)
        set(value) {
            prefs.edit().putBoolean(KEY_DISPATCH_USE_LONG_LIMITS, value).apply()
        }

    /** Source filter for the prompt widget: "all", "codex", "antigravity", or "dispatch". */
    var dispatchPromptSourceFilter: String
        get() = prefs.getString(KEY_DISPATCH_SOURCE_FILTER, "all") ?: "all"
        set(value) {
            prefs.edit().putString(KEY_DISPATCH_SOURCE_FILTER, value.lowercase()).apply()
        }

    /** True = only show prompts that invoked agent-dispatch (⚡). */
    var dispatchPromptOnlyDispatched: Boolean
        get() = prefs.getBoolean(KEY_DISPATCH_ONLY_DISPATCHED, false)
        set(value) {
            prefs.edit().putBoolean(KEY_DISPATCH_ONLY_DISPATCHED, value).apply()
        }

    /** True = show tiny ·CX / ·AG origin tag next to the date in the widget table. */
    var dispatchPromptShowOriginTag: Boolean
        get() = prefs.getBoolean(KEY_DISPATCH_SHOW_ORIGIN, true)
        set(value) {
            prefs.edit().putBoolean(KEY_DISPATCH_SHOW_ORIGIN, value).apply()
        }

    /** Maximum number of prompt rows to fetch & display (10..50). */
    var dispatchPromptMaxRows: Int
        get() = prefs.getInt(KEY_DISPATCH_MAX_ROWS, 25).coerceIn(5, 50)
        set(value) {
            prefs.edit().putInt(KEY_DISPATCH_MAX_ROWS, value.coerceIn(5, 50)).apply()
        }

    /** Model column keys hidden in the prompt table: subset of {"gemini","codex","claude","grok","cursor"}. */
    var dispatchPromptHiddenModels: Set<String>
        get() = prefs.getStringSet(KEY_DISPATCH_HIDDEN_MODELS, emptySet())?.toSet() ?: emptySet()
        set(value) {
            prefs.edit().putStringSet(KEY_DISPATCH_HIDDEN_MODELS, value.toSet()).apply()
        }

    /** Totals row time window: "5h" (default), "24h", "7d", or "all". */
    var dispatchPromptTotalsPeriod: String
        get() = prefs.getString(KEY_DISPATCH_TOTALS_PERIOD, "5h") ?: "5h"
        set(value) {
            prefs.edit().putString(KEY_DISPATCH_TOTALS_PERIOD, value.lowercase()).apply()
        }

    var efficiencyAnalyticsCacheJson: String
        get() = prefs.getString(KEY_EFFICIENCY_CACHE_JSON, "") ?: ""
        set(value) {
            prefs.edit().putString(KEY_EFFICIENCY_CACHE_JSON, value).apply()
        }

    var rankedPromptsCacheJson: String
        get() = prefs.getString(KEY_RANKED_PROMPTS_CACHE_JSON, "") ?: ""
        set(value) {
            prefs.edit().putString(KEY_RANKED_PROMPTS_CACHE_JSON, value).apply()
        }

    fun learnedLongLimitRatio(pool: String): Double {
        val learned = learnedRatesStored()
        val p = pool.lowercase()
        return when {
            p == "gemini" -> (learned["gemini:main"] ?: 25.0) / 100.0
            p == "codex" -> (learned["codex"] ?: 15.0) / 100.0
            p == "claude" -> (learned["claude"] ?: 12.0) / 100.0
            p == "cursor-grok" || p == "grok" || p == "cursor-models" || p == "cursor" -> 1.0
            p == "shell" -> 0.0
            else -> 0.20
        }
    }

    /** Per-provider adaptive refresh state (see [AdaptiveRefresh]). */
    fun refreshCadence(): Map<ProviderId, ProviderCadence> {
        val raw = prefs.getString(KEY_REFRESH_CADENCE, null) ?: return emptyMap()
        return runCatching {
            json.decodeFromString<Map<String, ProviderCadence>>(raw)
                .mapNotNull { (k, v) -> runCatching { ProviderId.fromWire(k) }.getOrNull()?.let { it to v } }
                .toMap()
        }.getOrDefault(emptyMap())
    }

    fun saveRefreshCadence(cadence: Map<ProviderId, ProviderCadence>) {
        val wire = cadence.mapKeys { it.key.wireName }
        prefs.edit().putString(KEY_REFRESH_CADENCE, json.encodeToString(wire)).apply()
    }

    /** The dashboard's "Next refresh" time: the earlier of the adaptive check and the periodic run. */
    fun showNextRefreshAt(epochMs: Long) = setNextRefreshAt(epochMs)

    private fun setNextRefreshAt(epochMs: Long) {
        prefs.edit().putLong(KEY_NEXT_REFRESH, epochMs).apply()
        _nextRefreshAtEpochMs.value = epochMs
    }

    private fun notifyKey(sectionId: String) = "notified.$sectionId"

    companion object {
        private const val PREFS = "usage_widget_settings"
        private const val KEY_NOTIFY = "failure_notifications"
        private const val KEY_LAST_PERIODIC = "last_periodic_run_epoch_ms"
        private const val KEY_NEXT_REFRESH = "next_refresh_epoch_ms"
        private const val KEY_PERIODIC_INTERVAL = "enqueued_periodic_interval_ms"
        private const val KEY_PACE_PCT = "percent_per_five_hour_window"
        private const val KEY_PACE_LEARN = "pace_rate_learn"
        private const val KEY_PACE_SHOW_RECENT = "pace_rate_show_recent"
        private const val KEY_PACE_SAMPLES = "pace_rate_samples"
        private const val KEY_REFRESH_CADENCE = "adaptive_refresh_cadence"
        private const val KEY_PACE_LEARNED = "pace_rate_learned"
        private const val KEY_NOTIFY_RESTORED = "notify_usage_restored"
        private const val KEY_NOTIFY_GLOBAL_RESETS = "notify_global_resets"
        private const val KEY_NOTIFY_NEW_MANUAL_RESETS = "notify_new_manual_resets"
        private const val KEY_NOTIFY_PACE = "notify_pacing_reminders"
        private const val KEY_NOTIFY_MISSED = "notify_pacing_missed"
        private const val KEY_QUIET = "quiet_hours_enabled"
        private const val KEY_MUTED_ALERT_SECTIONS = "muted_alert_sections"
        private const val KEY_QUIET_START = "quiet_hours_start_hour"
        private const val KEY_QUIET_END = "quiet_hours_end_hour"
        private const val KEY_SEEN_ALERTS = "seen_alert_keys"
        private const val KEY_QUOTA_MASTER = "quota_alerts_enabled"
        private const val KEY_QUOTA_THRESHOLDS = "quota_thresholds_csv"
        private const val KEY_QUOTA_GROK = "quota_grok_weekly_enabled"
        private const val KEY_QUOTA_MODELS = "quota_cursor_models_enabled"
        private const val KEY_QUOTA_CODEX_FIVE = "quota_codex_five_hour_enabled"
        private const val KEY_QUOTA_CODEX_WEEKLY = "quota_codex_weekly_enabled"
        private const val KEY_HIDDEN_WIDGET_BARS = "hidden_widget_bars"
        private const val KEY_WIDGET_SECTION_ORDER = "widget_section_order"
        private const val KEY_ONLY_USAGE_REMAINING = "only_usage_remaining"
        private const val KEY_KEEP_RESET_TIMES = "keep_reset_times"
        private const val KEY_GROUP_BY_LIMIT = "group_by_limit"
        private const val KEY_SHORT_LIMITS_FIRST = "short_limits_first"
        private const val KEY_EXCLUDE_OVERNIGHT = "pace_exclude_overnight"
        private const val KEY_QUOTA_CLAUDE_FIVE = "quota_claude_five_hour_enabled"
        private const val KEY_QUOTA_CLAUDE_WEEKLY = "quota_claude_weekly_enabled"
        private const val KEY_QUOTA_STATES = "quota_fired_states"
        private const val KEY_SHOW_CURSOR_ON_DEMAND = "show_cursor_on_demand"
        private const val KEY_SHOW_GROK_ON_DEMAND = "show_grok_on_demand"
        private const val KEY_DISPATCH_HUB_URL = "dispatch_hub_url"
        private const val KEY_DISPATCH_CACHE_JSON = "dispatch_prompts_cache_json"
        private const val KEY_DISPATCH_FETCHED_MS = "dispatch_prompts_fetched_ms"
        private const val KEY_DISPATCH_ERROR = "dispatch_prompts_error"
        private const val KEY_DISPATCH_METRIC = "dispatch_prompt_metric"
        private const val KEY_DISPATCH_USE_LONG_LIMITS = "dispatch_prompt_use_long_limits"
        private const val KEY_DISPATCH_SOURCE_FILTER = "dispatch_prompt_source_filter"
        private const val KEY_DISPATCH_ONLY_DISPATCHED = "dispatch_prompt_only_dispatched"
        private const val KEY_DISPATCH_SHOW_ORIGIN = "dispatch_prompt_show_origin"
        private const val KEY_DISPATCH_MAX_ROWS = "dispatch_prompt_max_rows"
        private const val KEY_DISPATCH_HIDDEN_MODELS = "dispatch_prompt_hidden_models"
        private const val KEY_DISPATCH_TOTALS_PERIOD = "dispatch_prompt_totals_period"
        private const val KEY_EFFICIENCY_CACHE_JSON = "efficiency_analytics_cache_json"
        private const val KEY_RANKED_PROMPTS_CACHE_JSON = "ranked_prompts_cache_json"
        const val DEFAULT_DISPATCH_HUB_URL = "http://100.99.98.52:8780"

        @Volatile private var instance: AppSettings? = null
        fun get(context: Context): AppSettings {
            instance?.let { return it }
            return synchronized(this) {
                instance ?: AppSettings(context.applicationContext).also { instance = it }
            }
        }
    }
}
