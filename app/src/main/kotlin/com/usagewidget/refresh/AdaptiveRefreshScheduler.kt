package com.usagewidget.refresh

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.util.Log
import androidx.work.Constraints
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.OutOfQuotaPolicy
import androidx.work.WorkManager
import com.usagewidget.data.AppSettings
import com.usagewidget.data.UsageRepository
import com.usagewidget.domain.AdaptiveRefresh
import com.usagewidget.domain.CadenceMode
import com.usagewidget.domain.HealthSynthesis
import com.usagewidget.domain.ProviderCadence
import com.usagewidget.domain.ProviderId
import com.usagewidget.domain.RefreshSchedule
import com.usagewidget.domain.SnapshotMerger
import com.usagewidget.domain.UsageSnapshot
import kotlin.math.max
import kotlin.random.Random

/**
 * Runs [AdaptiveRefresh] on the phone: after every refresh the providers it fetched get their next
 * check time, and one inexact alarm is set for the earliest one. The alarm starts a worker that
 * fetches only the providers that are due. The 15-minute periodic job keeps running as the baseline,
 * and Doze still batches alarms, so a sleeping phone is not woken every minute.
 */
object AdaptiveRefreshScheduler {
    private const val TAG = "AdaptiveRefresh"
    const val WORK_NAME = "usage-widget-adaptive"
    const val WORK_TAG = "usage-widget-adaptive-tag"
    /** Providers due within this much of the alarm are fetched together. */
    private const val BATCH_MS = 15_000L

    fun signedInProviders(context: Context): List<ProviderId> {
        val repo = UsageRepository.get(context.applicationContext)
        return AdaptiveRefresh.ALL_PROVIDERS.filter { repo.hasSession(it) }
    }

    fun cadence(context: Context): Map<ProviderId, ProviderCadence> {
        val saved = AppSettings.get(context).refreshCadence()
        return AdaptiveRefresh.ALL_PROVIDERS.associateWith { saved[it] ?: ProviderCadence() }
    }

    /** The signed-in providers a worker started by the alarm should fetch now. */
    fun dueProviders(context: Context, nowMs: Long): List<ProviderId> {
        val active = signedInProviders(context).toSet()
        return cadence(context).filter { it.key in active && it.value.nextDueMs <= nowMs + BATCH_MS }.keys.toList()
    }

    /**
     * Signed-in providers that should refresh on screen-on/unlock: any provider not fetched within
     * `WAKE_STALE_AFTER_MS` (or due/stale/reset-passed), while respecting failure/429 backoff.
     */
    fun wakeDueProviders(context: Context, nowMs: Long): List<ProviderId> {
        val app = context.applicationContext
        val active = signedInProviders(app)
        if (active.isEmpty()) return emptyList()
        val cadences = cadence(app)
        val hydrated = HealthSynthesis.hydrate(UsageRepository.get(app).snapshot.value)
        return active.filter { p ->
            val c = cadences[p] ?: ProviderCadence()
            if (AdaptiveRefresh.modeOf(c, nowMs) == CadenceMode.FAILING && c.nextDueMs > nowMs) {
                return@filter false
            }
            val minAge = max(RefreshSchedule.WAKE_STALE_AFTER_MS, AdaptiveRefresh.profileFor(p).minGapMs)
            val staleSection = SnapshotMerger.sectionsOf(p).any { sec ->
                val h = hydrated.health(sec)
                h.signedIn && h.staleView(nowMs).isStale
            }
            c.lastFetchMs <= 0L ||
                nowMs - c.lastFetchMs >= minAge ||
                c.nextDueMs <= nowMs + BATCH_MS ||
                staleSection
        }
    }

    fun afterRound(
        context: Context,
        before: UsageSnapshot,
        after: UsageSnapshot,
        fetched: Collection<ProviderId>,
        roundStartMs: Long,
        nowMs: Long = System.currentTimeMillis()
    ) {
        val active = signedInProviders(context).toSet()
        val eligible = fetched.filter { it in active }
        if (eligible.isEmpty()) return
        val updated = AdaptiveRefresh.afterRound(cadence(context), before, after, eligible, roundStartMs, nowMs, Random.Default)
        AppSettings.get(context).saveRefreshCadence(updated)
    }

    /** Agents seen working at the hub: idle signed-in providers move up quickly. */
    fun onActivity(context: Context, activity: Map<ProviderId, Long>, nowMs: Long = System.currentTimeMillis()) {
        if (activity.isEmpty()) return
        val active = signedInProviders(context).toSet()
        val current = cadence(context)
        val updated = current.mapValues { (p, c) ->
            if (p in active) activity[p]?.let { AdaptiveRefresh.onActivity(p, c, it, nowMs, Random.Default) } ?: c else c
        }
        if (updated != current) AppSettings.get(context).saveRefreshCadence(updated)
    }

    /** Sets the alarm for the earliest due signed-in provider and shows it as the next refresh. */
    fun arm(context: Context, nowMs: Long = System.currentTimeMillis()) {
        val app = context.applicationContext
        val active = signedInProviders(app).toSet()
        if (active.isEmpty()) {
            cancel(app)
            return
        }
        val next = cadence(app).filterKeys { it in active }.values.minOf { it.nextDueMs }.coerceAtLeast(nowMs + 5_000L)
        val settings = AppSettings.get(app)
        val periodic = settings.lastPeriodicRunEpochMs.takeIf { it > 0 }?.let { it + com.usagewidget.domain.RefreshSchedule.INTERVAL_MS }
        settings.showNextRefreshAt(if (periodic != null && periodic in (nowMs + 1)..next) periodic else next)
        val alarms = app.getSystemService(AlarmManager::class.java) ?: return
        runCatching {
            alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, next, pendingIntent(app))
        }.onFailure { Log.w(TAG, "alarm not set", it) }
    }

    fun cancel(context: Context) {
        val app = context.applicationContext
        app.getSystemService(AlarmManager::class.java)?.cancel(pendingIntent(app))
    }

    private fun pendingIntent(context: Context): PendingIntent =
        PendingIntent.getBroadcast(
            context,
            0,
            Intent(context, AdaptiveRefreshReceiver::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

    fun enqueueDueCheck(context: Context) {
        val request = OneTimeWorkRequestBuilder<UsageRefreshWorker>()
            .addTag(WORK_TAG)
            .setExpedited(OutOfQuotaPolicy.RUN_AS_NON_EXPEDITED_WORK_REQUEST)
            .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
            .build()
        WorkManager.getInstance(context.applicationContext)
            .enqueueUniqueWork(WORK_NAME, ExistingWorkPolicy.KEEP, request)
    }
}

/** The adaptive alarm: start a worker that fetches the providers that are due. */
class AdaptiveRefreshReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        AdaptiveRefreshScheduler.enqueueDueCheck(context)
    }
}
