package com.usagewidget.widget

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.util.Log
import androidx.glance.appwidget.GlanceAppWidgetManager
import androidx.glance.appwidget.state.updateAppWidgetState
import androidx.glance.appwidget.updateAll
import com.usagewidget.data.AppSettings
import com.usagewidget.data.UsageRepository
import com.usagewidget.domain.UsageSnapshot

/**
 * Writes the latest snapshot into Glance's per-instance DataStore, then
 * awaits [androidx.glance.appwidget.updateAll] so every home-screen tile
 * recomposes from that state instead of a one-shot provideGlance capture.
 */
object WidgetPublisher {
    const val TAG = "UsageWidget"
    private const val ACTION_SPINNER_TIMEOUT = "com.usagewidget.action.WIDGET_SPINNER_TIMEOUT"

    /**
     * [refreshing]: true or false sets the loading spinner; null leaves it as it is, except
     * that a spinner past its cap is cleared (a refresh that died with its process).
     */
    suspend fun push(
        context: Context,
        snapshot: UsageSnapshot? = null,
        nextRefreshAt: Long? = null,
        refreshing: Boolean? = null
    ) {
        val app = context.applicationContext
        val snap = snapshot ?: UsageRepository.get(app).snapshot.value
        val settings = AppSettings.get(app)
        val next = nextRefreshAt ?: settings.nextRefreshAtEpochMs.value
        val manager = GlanceAppWidgetManager(app)
        val ids = runCatching { manager.getGlanceIds(UsageGlanceWidget::class.java) }
            .getOrElse { emptyList() }
        val now = System.currentTimeMillis()
        val live = UsageRepository.get(app).refreshing.value
        var recheckAt: Long? = null
        for (id in ids) {
            updateAppWidgetState(app, id) { prefs ->
                WidgetGlanceState.write(prefs, snap, next)
                if (refreshing != null) WidgetGlanceState.setRefreshing(prefs, refreshing, now)
                recheckAt = earliest(recheckAt, WidgetGlanceState.expireSpinner(prefs, now, live))
            }
        }
        scheduleSpinnerTimeout(app, recheckAt)
        updateViews(app, snap.takeIf { ids.isNotEmpty() }, settings)
        Log.i(
            TAG,
            "updateAll widgets=${ids.size} fetchedAt=${snap.fetchedAtEpochMs} next=$next spinner=${recheckAt != null}"
        )
    }

    /**
     * Shows the loading spinner on every home-screen tile without touching usage data. Cleared
     * by the [push] that ends the refresh, or by the timeout alarm if that never comes.
     */
    suspend fun showRefreshing(context: Context) {
        val app = context.applicationContext
        val ids = runCatching { GlanceAppWidgetManager(app).getGlanceIds(UsageGlanceWidget::class.java) }
            .getOrElse { emptyList() }
        if (ids.isEmpty()) return
        val now = System.currentTimeMillis()
        val live = UsageRepository.get(app).refreshing.value
        var recheckAt: Long? = null
        for (id in ids) {
            updateAppWidgetState(app, id) { prefs ->
                WidgetGlanceState.setRefreshing(prefs, true, now)
                recheckAt = earliest(recheckAt, WidgetGlanceState.expireSpinner(prefs, now, live))
            }
        }
        scheduleSpinnerTimeout(app, recheckAt)
        UsageGlanceWidget().updateAll(app)
    }

    /** Rebind presentation without replacing the cached usage snapshot or starting a fetch. */
    suspend fun rebindCountdowns(context: Context) {
        val manager = GlanceAppWidgetManager(context)
        val ids = manager.getGlanceIds(UsageGlanceWidget::class.java)
        val now = System.currentTimeMillis()
        val live = ids.isNotEmpty() && UsageRepository.get(context).refreshing.value
        var recheckAt: Long? = null
        for (id in ids) {
            updateAppWidgetState(context, id) { prefs ->
                WidgetGlanceState.invalidate(prefs)
                recheckAt = earliest(recheckAt, WidgetGlanceState.expireSpinner(prefs, now, live))
            }
        }
        scheduleSpinnerTimeout(context, recheckAt)
        val snapshot = if (ids.isEmpty()) null else UsageRepository.get(context).snapshot.value
        updateViews(context, snapshot, AppSettings.get(context))
    }

    private suspend fun updateViews(context: Context, snapshot: UsageSnapshot?, settings: AppSettings) {
        val now = System.currentTimeMillis()
        val transition = snapshot?.let {
            val rows = widgetRowsFor(it, settings.displayPreferences.value, settings.alertPreferencesValue().paceRates(), now)
            ResetCountdown.nextTransition(rows.asSequence().filterIsInstance<WidgetRow.Reset>().map { row -> row.at }, now)
        }
        ResetCountdown.schedule(context, transition)
        UsageGlanceWidget().updateAll(context)
    }

    private fun earliest(a: Long?, b: Long?): Long? = if (a == null) b else if (b == null) a else minOf(a, b)

    /**
     * Repaints the widget when a spinner's cap runs out, so it stops even if the refresh died
     * with its process: the alarm restarts the app, and [rebindCountdowns] clears the flag.
     */
    private fun scheduleSpinnerTimeout(context: Context, atMs: Long?) {
        val alarm = context.getSystemService(AlarmManager::class.java) ?: return
        val pending = PendingIntent.getBroadcast(
            context,
            0,
            Intent(context, ResetCountdownReceiver::class.java).setAction(ACTION_SPINNER_TIMEOUT),
            PendingIntent.FLAG_IMMUTABLE
        )
        if (atMs == null) alarm.cancel(pending) else alarm.set(AlarmManager.RTC, atMs, pending)
    }
}
