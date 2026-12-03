package com.usagewidget.widget

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.util.Log
import android.appwidget.AppWidgetManager
import com.usagewidget.data.AppSettings
import com.usagewidget.data.UsageRepository
import com.usagewidget.domain.UsageSnapshot

/**
 * Writes the latest snapshot into [UsageWidgetStore], then redraws every home-screen tile from
 * it with [UsageWidgetViews].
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
        val ids = UsageWidgetViews.ids(app)
        val now = System.currentTimeMillis()
        val live = UsageRepository.get(app).refreshing.value
        var recheckAt: Long? = null
        if (ids.isNotEmpty()) {
            UsageWidgetStore.edit(app) { prefs ->
                WidgetGlanceState.write(prefs, snap, next)
                if (refreshing != null) WidgetGlanceState.setRefreshing(prefs, refreshing, now)
                recheckAt = WidgetGlanceState.expireSpinner(prefs, now, live)
            }
        }
        scheduleSpinnerTimeout(app, recheckAt)
        updateViews(app, snap.takeIf { ids.isNotEmpty() }, settings)
        Log.i(
            TAG,
            "render widgets=${ids.size} fetchedAt=${snap.fetchedAtEpochMs} next=$next spinner=${recheckAt != null}"
        )
    }

    /**
     * Shows the loading spinner on every home-screen tile without touching usage data. Cleared
     * by the [push] that ends the refresh, or by the timeout alarm if that never comes.
     */
    suspend fun showRefreshing(context: Context) {
        val app = context.applicationContext
        if (UsageWidgetViews.ids(app).isEmpty()) return
        val now = System.currentTimeMillis()
        val live = UsageRepository.get(app).refreshing.value
        var recheckAt: Long? = null
        UsageWidgetStore.edit(app) { prefs ->
            WidgetGlanceState.setRefreshing(prefs, true, now)
            recheckAt = WidgetGlanceState.expireSpinner(prefs, now, live)
        }
        scheduleSpinnerTimeout(app, recheckAt)
        render(app)
    }

    /** Rebind presentation without replacing the cached usage snapshot or starting a fetch. */
    suspend fun rebindCountdowns(context: Context) {
        val ids = UsageWidgetViews.ids(context)
        val now = System.currentTimeMillis()
        val live = ids.isNotEmpty() && UsageRepository.get(context).refreshing.value
        var recheckAt: Long? = null
        if (ids.isNotEmpty()) {
            UsageWidgetStore.edit(context) { prefs ->
                WidgetGlanceState.invalidate(prefs)
                recheckAt = WidgetGlanceState.expireSpinner(prefs, now, live)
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
        render(context)
    }

    /** Redraws every tile from [UsageWidgetStore] (falling back to the repository's snapshot). */
    suspend fun render(context: Context) {
        val app = context.applicationContext
        val ids = UsageWidgetViews.ids(app)
        if (ids.isEmpty()) return
        val prefs = UsageWidgetStore.read(app)
        val repository = UsageRepository.get(app)
        val snapshot = WidgetGlanceState.snapshotOf(prefs) ?: repository.snapshot.value
        val now = System.currentTimeMillis()
        val refreshing = WidgetGlanceState.showsSpinner(WidgetGlanceState.refreshingSince(prefs), now, repository.refreshing.value)
        val manager = AppWidgetManager.getInstance(app)
        for (id in ids) {
            manager.updateAppWidget(id, UsageWidgetViews.build(app, snapshot, refreshing, manager.getAppWidgetOptions(id), now))
        }
    }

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
