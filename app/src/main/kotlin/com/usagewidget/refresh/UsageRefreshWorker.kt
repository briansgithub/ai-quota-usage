package com.usagewidget.refresh

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.OutOfQuotaPolicy
import androidx.work.workDataOf
import androidx.work.ExistingWorkPolicy
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.usagewidget.data.AppSettings
import com.usagewidget.data.PromptHistorySync
import com.usagewidget.data.UsageRepository
import com.usagewidget.domain.AdaptiveRefresh
import com.usagewidget.domain.RefreshSchedule
import com.usagewidget.widget.DispatchPromptWidgetPublisher
import com.usagewidget.widget.WidgetPublisher
import java.util.concurrent.TimeUnit

class UsageRefreshWorker(
    appContext: Context,
    params: WorkerParameters
) : CoroutineWorker(appContext, params) {
    override suspend fun doWork(): Result {
        if (PERIODIC_TAG in tags) {
            val settings = AppSettings.get(applicationContext)
            settings.onPeriodicRun(System.currentTimeMillis())
            runCatching { WidgetPublisher.push(applicationContext) }
        }
        val app = applicationContext
        // Started by the adaptive alarm or screen wake: fetch only the providers that are due, without the spinner.
        val adaptive = AdaptiveRefreshScheduler.WORK_TAG in tags
        val wake = WAKE_TAG in tags
        val quiet = adaptive || wake
        val started = System.currentTimeMillis()
        val only = when {
            adaptive -> AdaptiveRefreshScheduler.dueProviders(app, started)
            wake -> AdaptiveRefreshScheduler.wakeDueProviders(app, started)
            else -> null
        }
        val repo = UsageRepository.get(app)
        val before = repo.snapshot.value
        val fetches = only == null || only.isNotEmpty()
        val result = if (!fetches) Result.success() else try {
            repo.refresh(
                allowHtmlFallback = inputData.getBoolean(KEY_HTML_FALLBACK, true),
                only = only,
                quiet = quiet
            )
            runCatching { DispatchPromptWidgetPublisher.refreshAndPush(app) }
            Result.success()
        } catch (_: Exception) {
            // The adaptive schedule backs off by itself; only full refreshes use WorkManager's retry.
            if (quiet) Result.success() else Result.retry()
        }
        if (fetches) {
            runCatching {
                AdaptiveRefreshScheduler.afterRound(app, before, repo.snapshot.value, only ?: AdaptiveRefresh.ALL_PROVIDERS, started)
            }
        }
        // Agents working at the hub (any PC) move idle providers up, then the next alarm is set.
        runCatching {
            AdaptiveRefreshScheduler.onActivity(app, PromptHistorySync.recentActivity(app, AdaptiveRefresh.ACTIVE_WINDOW_MS))
        }
        runCatching { AdaptiveRefreshScheduler.arm(app) }
        // Keep the phone's full copy of every PC's prompts current (throttled inside). Runs even
        // when the quota refresh failed: the hub is a different server.
        runCatching { PromptHistorySync.sync(app) }
        runCatching { NotificationDismissSync.applyRemote(app) }
        return result
    }

    companion object {
        const val PERIODIC_NAME = "usage-widget-periodic"
        const val PERIODIC_TAG = "usage-widget-periodic-tag"
        const val ONCE_NAME = "usage-widget-once"
        const val EXPEDITED_NAME = "usage-widget-expedited"
        const val WAKE_NAME = "usage-widget-wake"
        const val WAKE_TAG = "usage-widget-wake-tag"
        private const val KEY_HTML_FALLBACK = "html_fallback"

        fun enqueuePeriodic(
            context: Context,
            policy: ExistingPeriodicWorkPolicy = ExistingPeriodicWorkPolicy.KEEP
        ) {
            val settings = AppSettings.get(context)
            val resolved = if (settings.enqueuedPeriodicIntervalMs != RefreshSchedule.INTERVAL_MS) {
                ExistingPeriodicWorkPolicy.UPDATE
            } else {
                policy
            }
            val request = PeriodicWorkRequestBuilder<UsageRefreshWorker>(
                RefreshSchedule.INTERVAL_MS,
                TimeUnit.MILLISECONDS
            )
                .addTag(PERIODIC_TAG)
                // Without a network the run only records a failure and waits another
                // period; with the constraint it fires as soon as the network is back.
                .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                .build()
            WorkManager.getInstance(context).enqueueUniquePeriodicWork(
                PERIODIC_NAME,
                resolved,
                request
            )
            settings.enqueuedPeriodicIntervalMs = RefreshSchedule.INTERVAL_MS
            val now = System.currentTimeMillis()
            if (resolved == ExistingPeriodicWorkPolicy.UPDATE) {
                settings.armNextRefreshFromNow(now)
            } else {
                settings.armNextRefreshIfUnarmed(now)
            }
        }

        fun enqueueOnce(context: Context) {
            val request = OneTimeWorkRequestBuilder<UsageRefreshWorker>().build()
            WorkManager.getInstance(context).enqueueUniqueWork(
                ONCE_NAME,
                ExistingWorkPolicy.REPLACE,
                request
            )
        }

        /**
         * Immediate refresh for the widget's refresh button.
         * Runs as expedited work (no network in a broadcast receiver, so no ANR; not
         * held back by Doze/standby job deferral) and does not use the hidden WebView,
         * like the in-app refresh. KEEP: a tap while one is running does not restart it.
         */
        fun enqueueExpedited(context: Context) {
            val request = OneTimeWorkRequestBuilder<UsageRefreshWorker>()
                .setExpedited(OutOfQuotaPolicy.RUN_AS_NON_EXPEDITED_WORK_REQUEST)
                .setInputData(workDataOf(KEY_HTML_FALLBACK to false))
                .build()
            WorkManager.getInstance(context.applicationContext).enqueueUniqueWork(
                EXPEDITED_NAME,
                ExistingWorkPolicy.KEEP,
                request
            )
        }

        /**
         * Quiet expedited refresh when the screen wakes / unlocks: checks only providers that are
         * stale or due (respecting failure/429 backoff), without flashing the widget spinner.
         */
        fun enqueueWake(context: Context) {
            val request = OneTimeWorkRequestBuilder<UsageRefreshWorker>()
                .addTag(WAKE_TAG)
                .setExpedited(OutOfQuotaPolicy.RUN_AS_NON_EXPEDITED_WORK_REQUEST)
                .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                .setInputData(workDataOf(KEY_HTML_FALLBACK to false))
                .build()
            WorkManager.getInstance(context.applicationContext).enqueueUniqueWork(
                WAKE_NAME,
                ExistingWorkPolicy.KEEP,
                request
            )
        }
    }
}
