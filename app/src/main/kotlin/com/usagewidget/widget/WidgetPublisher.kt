package com.usagewidget.widget

import android.content.Context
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

    suspend fun push(
        context: Context,
        snapshot: UsageSnapshot? = null,
        nextRefreshAt: Long? = null
    ) {
        val app = context.applicationContext
        val snap = snapshot ?: UsageRepository.get(app).snapshot.value
        val settings = AppSettings.get(app)
        val next = nextRefreshAt ?: settings.nextRefreshAtEpochMs.value
        val refreshing = UsageRepository.get(app).refreshing.value
        val now = System.currentTimeMillis()
        val manager = GlanceAppWidgetManager(app)
        val ids = runCatching { manager.getGlanceIds(UsageGlanceWidget::class.java) }
            .getOrElse { emptyList() }
        for (id in ids) {
            updateAppWidgetState(app, id) { prefs ->
                WidgetGlanceState.write(prefs, snap, next)
                WidgetGlanceState.setRefreshing(prefs, refreshing, now)
            }
        }
        updateViews(app, snap.takeIf { ids.isNotEmpty() }, settings)
        Log.i(
            TAG,
            "updateAll widgets=${ids.size} fetchedAt=${snap.fetchedAtEpochMs} next=$next"
        )
    }

    /** Shows or hides the loading spinner on every home-screen tile, without touching usage data. */
    suspend fun setRefreshing(context: Context, refreshing: Boolean) {
        val app = context.applicationContext
        val ids = runCatching { GlanceAppWidgetManager(app).getGlanceIds(UsageGlanceWidget::class.java) }
            .getOrElse { emptyList() }
        if (ids.isEmpty()) return
        val now = System.currentTimeMillis()
        for (id in ids) {
            updateAppWidgetState(app, id) { prefs -> WidgetGlanceState.setRefreshing(prefs, refreshing, now) }
        }
        UsageGlanceWidget().updateAll(app)
    }

    /** Rebind presentation without replacing the cached usage snapshot or starting a fetch. */
    suspend fun rebindCountdowns(context: Context) {
        val manager = GlanceAppWidgetManager(context)
        val ids = manager.getGlanceIds(UsageGlanceWidget::class.java)
        for (id in ids) {
            updateAppWidgetState(context, id) { prefs ->
                WidgetGlanceState.invalidate(prefs)
            }
        }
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
}
