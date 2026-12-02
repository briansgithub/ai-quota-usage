package com.usagewidget.widget

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.graphics.Color
import android.graphics.Typeface
import android.text.SpannableString
import android.text.Spanned
import android.text.style.StyleSpan
import android.util.TypedValue
import android.view.View
import android.widget.RemoteViews
import androidx.core.content.ContextCompat
import com.usagewidget.R
import com.usagewidget.domain.ResetEmphasis
import com.usagewidget.domain.ResetUrgency
import com.usagewidget.util.NyTime
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import java.util.concurrent.atomic.AtomicLong

internal object ResetCountdown {
    private const val MINUTE_MS = 60_000L
    private const val HOUR_MS = 60 * MINUTE_MS
    private const val MINUTE_PRECISION_BELOW_MS = 3 * HOUR_MS
    private val urgencyOffsets = listOf(
        ResetEmphasis.RELAXED_AFTER_MS, ResetEmphasis.SOON_AFTER_MS, ResetEmphasis.IMMINENT_AFTER_MS
    )
    private val scheduledAtMs = AtomicLong(Long.MAX_VALUE)

    /** Null denotes a deadline that has arrived or passed, even if the network data is stale. */
    fun remainingLabel(resetAtMs: Long, nowMs: Long): String? {
        val left = resetAtMs - nowMs
        if (left <= 0L) return null
        // Same text the widget showed before the live countdown: 2d 5h, 4h, 2h 15m, 8m, 0m.
        return NyTime.formatDuration(left)
    }

    fun nextLabelChange(resetAtMs: Long, nowMs: Long): Long? {
        val left = resetAtMs - nowMs
        if (left <= 0L) return null
        if (left < MINUTE_MS) return resetAtMs

        val precision = if (left >= MINUTE_PRECISION_BELOW_MS) HOUR_MS else MINUTE_MS
        // The displayed units are rounded down. A label changes just below a unit boundary.
        return nowMs + left % precision + 1
    }

    fun nextTransition(resets: Sequence<Long>, nowMs: Long): Long? =
        resets.mapNotNull { reset ->
            val nextLabel = nextLabelChange(reset, nowMs) ?: return@mapNotNull null
            val nextUrgency = urgencyOffsets.firstOrNull { reset - it > nowMs }?.let { reset - it }
            minOf(nextLabel, nextUrgency ?: nextLabel)
        }.minOrNull()

    fun registerClockUpdates(context: Context) {
        val filter = IntentFilter().apply {
            addAction(Intent.ACTION_TIME_TICK)
            addAction(Intent.ACTION_SCREEN_ON)
            addAction(Intent.ACTION_USER_PRESENT)
        }
        ContextCompat.registerReceiver(context, ResetCountdownReceiver(), filter, ContextCompat.RECEIVER_NOT_EXPORTED)
    }

    fun claimScheduledUpdate(nowMs: Long): Boolean {
        val scheduled = scheduledAtMs.get()
        return scheduled <= nowMs && scheduledAtMs.compareAndSet(scheduled, Long.MAX_VALUE)
    }

    fun remoteViews(context: Context, row: WidgetRow.Reset): RemoteViews {
        val resetAtMs = row.at
        val now = System.currentTimeMillis()
        val label = remainingLabel(resetAtMs, now) ?: context.getString(R.string.widget_reset_due)
        val urgency = ResetEmphasis.of(resetAtMs, now)
        val color = when (urgency) {
            ResetUrgency.RELAXED -> Color.rgb(232, 232, 232)
            ResetUrgency.SOON -> Color.rgb(245, 245, 245)
            ResetUrgency.NEAR -> Color.rgb(230, 184, 76)
            ResetUrgency.IMMINENT -> Color.rgb(255, 138, 101)
        }
        val duration = if (urgency == ResetUrgency.RELAXED) label else {
            SpannableString(label).apply {
                setSpan(StyleSpan(Typeface.BOLD), 0, length, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
            }
        }
        return RemoteViews(context.packageName, R.layout.widget_reset_countdown).apply {
            setTextViewText(R.id.reset_clock, row.title)
            setTextViewText(R.id.reset_duration, duration)
            setTextColor(R.id.reset_duration, color)
            setTextViewTextSize(
                R.id.reset_duration, TypedValue.COMPLEX_UNIT_SP, if (urgency == ResetUrgency.IMMINENT) 12f else 11f
            )
            setTextViewText(R.id.reset_credits, row.credits)
            val credits = if (row.credits == null) View.GONE else View.VISIBLE
            setViewVisibility(R.id.reset_sep_credits, credits)
            setViewVisibility(R.id.reset_credits, credits)
        }
    }

    // Use clock broadcasts while the process is running, with a separate alarm that
    // can also repaint after the process exits.
    fun schedule(context: Context, transitionAtMs: Long?) {
        scheduledAtMs.set(transitionAtMs ?: Long.MAX_VALUE)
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
        when (intent?.action) {
            Intent.ACTION_TIME_TICK, Intent.ACTION_SCREEN_ON, Intent.ACTION_USER_PRESENT ->
                if (!ResetCountdown.claimScheduledUpdate(System.currentTimeMillis())) return
        }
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
