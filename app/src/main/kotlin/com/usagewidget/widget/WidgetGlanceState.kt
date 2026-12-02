package com.usagewidget.widget

import androidx.datastore.preferences.core.MutablePreferences
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.longPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import com.usagewidget.domain.UsageSnapshot
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json

object WidgetGlanceState {
    val SNAPSHOT_JSON = stringPreferencesKey("usage_snapshot_json")
    val NEXT_REFRESH_AT = longPreferencesKey("next_refresh_epoch_ms")

    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }

    fun forWidget(snapshot: UsageSnapshot): UsageSnapshot = snapshot.copy(
        attemptLog = emptyList(),
        providers = snapshot.providers.map { it.copy(diagnosticJson = null) },
        sectionHealth = snapshot.sectionHealth.map { it.copy(lastGoodDiagnosticJson = null) }
    )

    fun encodeSnapshot(snapshot: UsageSnapshot): String =
        json.encodeToString(UsageSnapshot.serializer(), forWidget(snapshot))

    fun decodeSnapshot(raw: String?): UsageSnapshot? {
        if (raw.isNullOrBlank()) return null
        return runCatching { json.decodeFromString(UsageSnapshot.serializer(), raw) }.getOrNull()
    }

    fun write(prefs: MutablePreferences, snapshot: UsageSnapshot, nextRefreshAt: Long) {
        prefs[SNAPSHOT_JSON] = encodeSnapshot(snapshot)
        prefs[NEXT_REFRESH_AT] = nextRefreshAt
        invalidate(prefs)
    }

    fun invalidate(prefs: MutablePreferences) {
        // Display settings live in AppSettings, not here; a fresh stamp on every push makes
        // the Glance session see a state change and recompose, so settings apply at once.
        prefs[PUSHED_AT] = System.nanoTime()
    }

    val PUSHED_AT = longPreferencesKey("pushed_at_nanos")

    fun snapshotOf(prefs: Preferences): UsageSnapshot? = decodeSnapshot(prefs[SNAPSHOT_JSON])

    fun nextRefreshOf(prefs: Preferences): Long? =
        if (NEXT_REFRESH_AT in prefs) prefs[NEXT_REFRESH_AT] else null

    /** When the widget's loading spinner started, or 0 when idle. */
    val REFRESHING_SINCE = longPreferencesKey("refreshing_since_ms")

    /**
     * A spinner with no refresh running in this process (a tap waiting for its worker, or a
     * refresh that died with its process) stops after this long.
     */
    const val ORPHANED_SPINNER_MAX_MS = 60_000L

    /** Hard cap: even a refresh that is still running never spins the widget longer than this. */
    const val SPINNER_MAX_MS = 3 * 60_000L

    fun refreshingSince(prefs: Preferences): Long = prefs[REFRESHING_SINCE] ?: 0L

    fun spinnerEndsAt(sinceMs: Long, refreshLive: Boolean): Long =
        sinceMs + if (refreshLive) SPINNER_MAX_MS else ORPHANED_SPINNER_MAX_MS

    /** [refreshLive]: a refresh is running in this process right now. */
    fun showsSpinner(sinceMs: Long, nowMs: Long, refreshLive: Boolean): Boolean =
        sinceMs > 0L && nowMs >= sinceMs && nowMs < spinnerEndsAt(sinceMs, refreshLive)

    fun setRefreshing(prefs: MutablePreferences, refreshing: Boolean, nowMs: Long) {
        prefs[REFRESHING_SINCE] = if (refreshing) nowMs else 0L
        invalidate(prefs)
    }

    /**
     * Clears a spinner flag that has outlived its cap (or a clock change) so it can never stick.
     * Returns when a still-showing spinner must be checked again, or null when none is showing:
     * first at the orphan cap even while a refresh runs (its process may die before then), and
     * only after that at the hard cap.
     */
    fun expireSpinner(prefs: MutablePreferences, nowMs: Long, refreshLive: Boolean): Long? {
        val since = refreshingSince(prefs)
        if (since == 0L) return null
        if (!showsSpinner(since, nowMs, refreshLive)) {
            setRefreshing(prefs, false, nowMs)
            return null
        }
        val orphanCheck = spinnerEndsAt(since, refreshLive = false)
        return if (nowMs < orphanCheck) orphanCheck else spinnerEndsAt(since, refreshLive = true)
    }
}
