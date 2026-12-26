package com.usagewidget.widget

import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.util.Log
import com.usagewidget.data.AppSettings
import com.usagewidget.refresh.UsageRefreshWorker
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

class UsageWidgetReceiver : AppWidgetProvider() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == UsageWidgetViews.ACTION_REFRESH) {
            UsageRefreshWorker.enqueueExpedited(context)
            // Spinner at once, before the worker starts; quick (a state write and a redraw).
            runAsync { WidgetPublisher.showRefreshing(context) }
            return
        }
        if (intent.action == UsageWidgetViews.ACTION_TOGGLE_GROUP_BY_LIMIT) {
            val settings = AppSettings.get(context)
            settings.groupByLimit = !settings.groupByLimit
            runAsync { WidgetPublisher.rebindCountdowns(context) }
            return
        }
        super.onReceive(context, intent)
    }

    override fun onUpdate(context: Context, appWidgetManager: AppWidgetManager, appWidgetIds: IntArray) {
        runAsync { WidgetPublisher.render(context) }
    }

    override fun onAppWidgetOptionsChanged(context: Context, appWidgetManager: AppWidgetManager, appWidgetId: Int, newOptions: Bundle) {
        runAsync { WidgetPublisher.render(context) }
    }

    override fun onDisabled(context: Context) {
        super.onDisabled(context)
        ResetCountdown.schedule(context, null)
    }

    override fun onEnabled(context: Context) {
        super.onEnabled(context)
        UsageRefreshWorker.enqueuePeriodic(context)
        UsageRefreshWorker.enqueueOnce(context)
    }

    private fun runAsync(block: suspend () -> Unit) {
        val pending = goAsync()
        CoroutineScope(SupervisorJob() + Dispatchers.Default).launch {
            try {
                block()
            } catch (t: Throwable) {
                Log.w(WidgetPublisher.TAG, "usage widget update failed", t)
            } finally {
                pending.finish()
            }
        }
    }
}
