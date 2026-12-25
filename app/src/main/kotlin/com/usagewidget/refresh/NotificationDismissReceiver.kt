package com.usagewidget.refresh

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/** Fired when the user swipes away or opens a usage notification. */
class NotificationDismissReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val id = intent.getIntExtra(EXTRA_ID, 0)
        if (id <= 0) return
        val pending = goAsync()
        Thread {
            try {
                NotificationDismissSync.reportDismissedBlocking(context, id)
            } finally {
                pending.finish()
            }
        }.start()
    }

    companion object {
        const val ACTION = "com.usagewidget.action.NOTIFICATION_DISMISSED"
        const val EXTRA_ID = "notification_id"
    }
}
