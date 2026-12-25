package com.usagewidget.refresh

import android.app.AlarmManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.SystemClock

/** Polls the hub for dismissals made on another device and clears the matching local notification. */
class NotificationDismissPollReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val pending = goAsync()
        Thread {
            try {
                NotificationDismissSync.applyRemote(context)
            } finally {
                schedule(context)
                pending.finish()
            }
        }.start()
    }

    companion object {
        private const val ACTION = "com.usagewidget.action.NOTIFICATION_DISMISS_POLL"
        private const val INTERVAL_MS = 60_000L

        fun schedule(context: Context) {
            val app = context.applicationContext
            val alarm = app.getSystemService(AlarmManager::class.java) ?: return
            val pending = PendingIntent.getBroadcast(
                app,
                0,
                Intent(app, NotificationDismissPollReceiver::class.java).setAction(ACTION),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            alarm.setAndAllowWhileIdle(
                AlarmManager.ELAPSED_REALTIME_WAKEUP,
                SystemClock.elapsedRealtime() + INTERVAL_MS,
                pending
            )
        }
    }
}
