package com.usagewidget.widget

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.os.SystemClock
import android.util.TypedValue
import android.view.View
import android.widget.RemoteViews
import com.usagewidget.R
import com.usagewidget.domain.ResetEmphasis
import com.usagewidget.domain.ResetUrgency
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

internal object ResetCountdown {
    private val offsets = listOf(
        ResetEmphasis.RELAXED_AFTER_MS, ResetEmphasis.SOON_AFTER_MS, ResetEmphasis.IMMINENT_AFTER_MS, 0L
    )

    fun elapsedDeadline(resetAtMs: Long, nowMs: Long, elapsedMs: Long): Long? =
        if (resetAtMs > nowMs) elapsedMs + (resetAtMs - nowMs) else null

    fun nextTransition(resets: Sequence<Long>, nowMs: Long): Long? =
        resets.flatMap { reset -> offsets.asSequence().map { reset - it } }
            .filter { it > nowMs }
            .minOrNull()

    fun remoteViews(context: Context, row: WidgetRow.Reset): RemoteViews {
        val resetAtMs = row.at
        val now = System.currentTimeMillis()
        val base = elapsedDeadline(resetAtMs, now, SystemClock.elapsedRealtime())
        val urgency = ResetEmphasis.of(resetAtMs, now)
        val color = when (urgency) {
            ResetUrgency.RELAXED -> Color.rgb(232, 232, 232)
            ResetUrgency.SOON -> Color.rgb(245, 245, 245)
            ResetUrgency.NEAR -> Color.rgb(230, 184, 76)
            ResetUrgency.IMMINENT -> Color.rgb(255, 138, 101)
        }
        return RemoteViews(context.packageName, R.layout.widget_reset_countdown).apply {
            setTextViewText(R.id.reset_clock, row.title)
            setTextViewText(R.id.reset_credits, row.credits)
            setViewVisibility(R.id.reset_credits, if (row.credits == null) View.GONE else View.VISIBLE)
            if (base != null) {
                val timer = if (urgency == ResetUrgency.RELAXED) R.id.reset_timer_plain else R.id.reset_timer_bold
                val hiddenTimer = if (timer == R.id.reset_timer_plain) R.id.reset_timer_bold else R.id.reset_timer_plain
                setViewVisibility(hiddenTimer, View.GONE)
                setViewVisibility(R.id.reset_due, View.GONE)
                setViewVisibility(timer, View.VISIBLE)
                setTextColor(timer, color)
                setTextViewTextSize(timer, TypedValue.COMPLEX_UNIT_SP, if (urgency == ResetUrgency.IMMINENT) 12f else 11f)
                setChronometerCountDown(timer, true)
                setChronometer(timer, base, null, true)
            } else {
                setViewVisibility(R.id.reset_timer_plain, View.GONE)
                setViewVisibility(R.id.reset_timer_bold, View.GONE)
                setViewVisibility(R.id.reset_due, View.VISIBLE)
                setTextColor(R.id.reset_due, color)
            }
        }
    }

    // Launcher-owned timers tick on their own. Only rebind at the urgency or due thresholds.
    fun schedule(context: Context, transitionAtMs: Long?) {
        val alarm = context.getSystemService(AlarmManager::class.java)
        val pending = PendingIntent.getBroadcast(
            context, 0, Intent(context, ResetCountdownReceiver::class.java), PendingIntent.FLAG_IMMUTABLE
        )
        if (transitionAtMs == null) {
            alarm.cancel(pending)
        } else {
            alarm.set(AlarmManager.RTC, transitionAtMs, pending)
        }
    }
}

class ResetCountdownReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        val app = context.applicationContext
        val pending = goAsync()
        CoroutineScope(Dispatchers.Default).launch {
            try {
                WidgetPublisher.rebindCountdowns(app)
            } finally {
                pending.finish()
            }
        }
    }
}
