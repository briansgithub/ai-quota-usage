package com.usagewidget.widget

import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.Context
import android.content.Intent
import android.util.Log
import com.usagewidget.data.AppSettings
import com.usagewidget.data.PromptTableMetric
import com.usagewidget.refresh.UsageRefreshWorker
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/**
 * Native Android AppWidgetProvider backed by 5 pre-loaded ListViews (one per metric) plus an
 * in-widget metric selector panel so opening the selector and switching metrics happen in ~1-2ms
 * via `partiallyUpdateAppWidget` with zero Glance or ListView re-binding overhead.
 */
class DispatchPromptWidgetReceiver : AppWidgetProvider() {

    override fun onReceive(context: Context, intent: Intent) {
        val action = intent.action
        if (action == ACTION_TOGGLE_METRIC_PICKER) {
            val t0 = System.nanoTime()
            val app = context.applicationContext
            DispatchPromptWidgetPublisher.toggleMetricPickerSync(app)
            val elapsedMs = (System.nanoTime() - t0) / 1_000_000.0
            Log.i(TAG, "Metric picker toggle in ${"%.2f".format(elapsedMs)} ms")
            return
        }
        if (action == ACTION_SELECT_METRIC) {
            val t0 = System.nanoTime()
            val app = context.applicationContext
            val metric = PromptTableMetric.fromKey(intent.getStringExtra(EXTRA_METRIC))
            AppSettings.get(app).dispatchPromptMetric = metric.key
            DispatchPromptWidgetPublisher.pushMetricSelectionSync(app, metric)
            val elapsedMs = (System.nanoTime() - t0) / 1_000_000.0
            Log.i(TAG, "Instant metric select -> ${metric.key} in ${"%.2f".format(elapsedMs)} ms")
            return
        }
        if (action == ACTION_TOGGLE_LIMIT_BASIS) {
            val t0 = System.nanoTime()
            val app = context.applicationContext
            val settings = AppSettings.get(app)
            val nextMetric = if (settings.dispatchPromptMetric == PromptTableMetric.FIVE_H.key) {
                PromptTableMetric.LONG
            } else {
                PromptTableMetric.FIVE_H
            }
            settings.dispatchPromptMetric = nextMetric.key
            DispatchPromptWidgetPublisher.pushMetricSelectionSync(app, nextMetric)
            val elapsedMs = (System.nanoTime() - t0) / 1_000_000.0
            Log.i(TAG, "Instant Long/5h toggle -> ${nextMetric.key} in ${"%.2f".format(elapsedMs)} ms")
            return
        }
        if (action == ACTION_REFRESH) {
            val app = context.applicationContext
            DispatchPromptWidgetPublisher.showSyncingStatusSync(app)
            val pending = goAsync()
            CoroutineScope(SupervisorJob() + Dispatchers.IO).launch {
                try {
                    runCatching { DispatchPromptWidgetPublisher.refreshAndPush(app) }
                } finally {
                    pending.finish()
                }
            }
            return
        }
        super.onReceive(context, intent)
    }

    override fun onEnabled(context: Context) {
        super.onEnabled(context)
        UsageRefreshWorker.enqueuePeriodic(context)
        UsageRefreshWorker.enqueueOnce(context)
        val app = context.applicationContext
        val pending = goAsync()
        CoroutineScope(SupervisorJob() + Dispatchers.IO).launch {
            try {
                runCatching { DispatchPromptWidgetPublisher.refreshAndPush(app) }
            } finally {
                pending.finish()
            }
        }
    }

    override fun onUpdate(
        context: Context,
        appWidgetManager: AppWidgetManager,
        appWidgetIds: IntArray
    ) {
        super.onUpdate(context, appWidgetManager, appWidgetIds)
        DispatchPromptWidgetPublisher.pushSync(context.applicationContext, appWidgetIds)
    }

    companion object {
        const val TAG = "DispatchWidget"
        const val ACTION_TOGGLE_METRIC_PICKER = "com.usagewidget.action.DISPATCH_TOGGLE_METRIC_PICKER"
        const val ACTION_SELECT_METRIC = "com.usagewidget.action.DISPATCH_SELECT_METRIC"
        const val EXTRA_METRIC = "metric_key"
        const val ACTION_TOGGLE_LIMIT_BASIS = "com.usagewidget.action.DISPATCH_TOGGLE_LIMIT_BASIS"
        const val ACTION_REFRESH = "com.usagewidget.action.DISPATCH_REFRESH"
    }
}
