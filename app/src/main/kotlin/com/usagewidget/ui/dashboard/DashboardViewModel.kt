package com.usagewidget.ui.dashboard

import android.app.Application
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.usagewidget.data.UsageRepository
import com.usagewidget.domain.AdaptiveRefresh
import com.usagewidget.domain.AlertPreferences
import com.usagewidget.domain.DisplayPreferences
import com.usagewidget.widget.WidgetPublisher
import com.usagewidget.domain.PacingPolicy
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.QuotaThresholdPreferences
import com.usagewidget.domain.UsageHistoryPoint
import com.usagewidget.domain.UsageHistoryRange
import com.usagewidget.domain.UsageSnapshot
import com.usagewidget.refresh.AdaptiveRefreshScheduler
import com.usagewidget.refresh.UsageAlertNotifier
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch

class DashboardViewModel(application: Application) : AndroidViewModel(application) {
    private val repo = UsageRepository.get(application)

    val snapshot: StateFlow<UsageSnapshot> = repo.snapshot.stateIn(
        viewModelScope,
        SharingStarted.WhileSubscribed(5_000),
        repo.snapshot.value
    )

    val refreshing: StateFlow<Boolean> = repo.refreshing

    val nextRefreshAtEpochMs: StateFlow<Long> = repo.settings().nextRefreshAtEpochMs

    val alertPreferences: StateFlow<AlertPreferences> = repo.settings().alertPreferences

    val quotaPreferences: StateFlow<QuotaThresholdPreferences> = repo.settings().quotaPreferences

    val displayPreferences: StateFlow<DisplayPreferences> = repo.settings().displayPreferences

    val historyRevision: StateFlow<Long> = repo.history().revision

    fun historyPoints(range: UsageHistoryRange, nowMs: Long = System.currentTimeMillis()): List<UsageHistoryPoint> =
        repo.history().pointsSince(nowMs - range.durationMs)

    fun refresh() {
        viewModelScope.launch {
            val app = getApplication<Application>()
            val before = repo.snapshot.value
            val started = System.currentTimeMillis()
            repo.refresh(allowHtmlFallback = false)
            runCatching {
                AdaptiveRefreshScheduler.afterRound(app, before, repo.snapshot.value, AdaptiveRefresh.ALL_PROVIDERS, started)
                AdaptiveRefreshScheduler.arm(app)
            }
        }
    }

    fun signOut(provider: ProviderId) {
        repo.signOut(provider)
    }

    fun hasSession(provider: ProviderId): Boolean = repo.hasSession(provider)

    fun failureNotificationsEnabled(): Boolean = repo.settings().failureNotificationsEnabled

    fun setFailureNotificationsEnabled(enabled: Boolean) {
        repo.settings().failureNotificationsEnabled = enabled
        repo.syncNotifications()
    }

    fun wantsNotificationPermission(): Boolean = repo.settings().wantsNotificationPermission()

    fun setNotifyUsageRestored(enabled: Boolean) {
        repo.settings().notifyUsageRestored = enabled
    }

    fun setNotifyGlobalResets(enabled: Boolean) {
        repo.settings().notifyGlobalResets = enabled
    }

    fun setNotifyNewManualResets(enabled: Boolean) {
        repo.settings().notifyNewManualResets = enabled
    }

    fun setNotifyPacingReminders(enabled: Boolean) {
        repo.settings().notifyPacingReminders = enabled
    }

    fun setNotifyPacingMissed(enabled: Boolean) {
        repo.settings().notifyPacingMissed = enabled
    }

    fun setQuietHoursEnabled(enabled: Boolean) {
        repo.settings().quietHoursEnabled = enabled
    }

    fun setSectionAlertsEnabled(section: com.usagewidget.domain.SoftwareSectionId, enabled: Boolean) {
        repo.settings().setSectionAlertsEnabled(section, enabled)
        repo.syncNotifications()
    }

    fun setPercentPerWindow(value: Double) {
        repo.settings().percentPerFiveHourWindow = PacingPolicy.clampPercentPerWindow(value)
        repo.settings().relearnPaceRates(repo.snapshot.value)
        viewModelScope.launch {
            runCatching { WidgetPublisher.push(getApplication()) }
        }
    }

    fun setLearnPaceRate(enabled: Boolean) {
        repo.settings().learnPaceRate = enabled
        viewModelScope.launch {
            runCatching { WidgetPublisher.push(getApplication()) }
        }
    }

    fun setShowRecentPaceRate(enabled: Boolean) {
        repo.settings().showRecentPaceRate = enabled
    }

    fun paceEstimates(): List<com.usagewidget.domain.PaceEstimate> =
        repo.settings().paceEstimates(repo.snapshot.value)

    fun setQuotaAlertsEnabled(enabled: Boolean) {
        repo.settings().quotaAlertsEnabled = enabled
    }

    fun setQuotaGrokWeeklyEnabled(enabled: Boolean) {
        repo.settings().quotaGrokWeeklyEnabled = enabled
    }

    fun setQuotaCursorModelsEnabled(enabled: Boolean) {
        repo.settings().quotaCursorModelsEnabled = enabled
    }

    fun setQuotaCodexFiveHourEnabled(enabled: Boolean) {
        repo.settings().quotaCodexFiveHourEnabled = enabled
    }

    fun setQuotaCodexWeeklyEnabled(enabled: Boolean) {
        repo.settings().quotaCodexWeeklyEnabled = enabled
    }

    fun setQuotaClaudeFiveHourEnabled(enabled: Boolean) {
        repo.settings().quotaClaudeFiveHourEnabled = enabled
    }

    fun setQuotaGeminiEnabled(enabled: Boolean) { repo.settings().quotaGeminiEnabled = enabled }

    fun setQuotaGeminiWebEnabled(enabled: Boolean) { repo.settings().quotaGeminiWebEnabled = enabled }

    fun setQuotaAllmodelsEnabled(enabled: Boolean) { repo.settings().quotaAllmodelsEnabled = enabled }

    fun setQuotaClaudeWeeklyEnabled(enabled: Boolean) {
        repo.settings().quotaClaudeWeeklyEnabled = enabled
    }

    fun setQuotaThresholdsCsv(csv: String) {
        repo.settings().quotaThresholdsCsv = csv
    }

    fun setWidgetBarVisible(meterId: String, visible: Boolean) {
        repo.settings().setWidgetBarVisible(meterId, visible)
        pushWidget()
    }

    fun moveWidgetSection(section: com.usagewidget.domain.SoftwareSectionId, delta: Int) {
        repo.settings().moveWidgetSection(section, delta)
        pushWidget()
    }

    fun setOnlyUsageRemaining(enabled: Boolean) {
        repo.settings().onlyUsageRemaining = enabled
        pushWidget()
    }

    fun setKeepResetTimes(enabled: Boolean) {
        repo.settings().keepResetTimes = enabled
        pushWidget()
    }

    fun setGroupByLimit(enabled: Boolean) {
        repo.settings().groupByLimit = enabled
        pushWidget()
    }

    fun setShortLimitsFirst(enabled: Boolean) {
        repo.settings().shortLimitsFirst = enabled
        pushWidget()
    }

    fun setExcludeOvernightHours(enabled: Boolean) {
        repo.settings().excludeOvernightHours = enabled
        pushWidget()
    }

    fun setShowCursorOnDemand(enabled: Boolean) {
        repo.settings().showCursorOnDemand = enabled
        pushWidget()
    }

    fun setShowGrokOnDemand(enabled: Boolean) {
        repo.settings().showGrokOnDemand = enabled
        pushWidget()
    }

    private fun pushWidget() {
        viewModelScope.launch {
            runCatching { WidgetPublisher.push(getApplication()) }
        }
    }

    fun sendTestNotification() {
        UsageAlertNotifier(getApplication()).postTest()
    }
}
