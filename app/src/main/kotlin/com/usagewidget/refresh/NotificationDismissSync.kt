package com.usagewidget.refresh

import android.app.NotificationManager
import android.content.Context
import com.usagewidget.data.AppSettings
import com.usagewidget.domain.SoftwareSectionId
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject
import java.util.concurrent.TimeUnit

/**
 * Shares notification dismissals through the dispatch hub so a swipe on the phone
 * or a PC clears the same alert on every device.
 */
object NotificationDismissSync {
    private const val PREFS = "notification_dismiss_sync"
    private const val KEY_SINCE = "since"
    private val jsonType = "application/json; charset=utf-8".toMediaType()
    private val http = OkHttpClient.Builder()
        .connectTimeout(4, TimeUnit.SECONDS)
        .readTimeout(6, TimeUnit.SECONDS)
        .build()

    fun recordPosted(context: Context, notificationId: Int) {
        prefs(context).edit().putLong(postedKey(notificationId), System.currentTimeMillis()).apply()
    }

    fun reportDismissed(context: Context, notificationId: Int) {
        val app = context.applicationContext
        Thread {
            runCatching { postDismiss(app, notificationId) }
        }.start()
    }

    fun reportDismissedBlocking(context: Context, notificationId: Int) {
        runCatching { postDismiss(context.applicationContext, notificationId) }
    }

    fun applyRemote(context: Context) {
        val app = context.applicationContext
        runCatching { pullAndClear(app) }
    }

    internal fun shouldClear(postedAtMs: Long, dismissedAtMs: Long): Boolean =
        postedAtMs > 0L && dismissedAtMs >= postedAtMs

    private fun postDismiss(context: Context, notificationId: Int) {
        val base = hub(context) ?: return
        val body = JSONObject()
            .put("id", notificationId)
            .put("device", "android")
            .toString()
            .toRequestBody(jsonType)
        val req = Request.Builder().url("$base/api/usage/notification-dismissals").post(body).build()
        http.newCall(req).execute().close()
    }

    private fun pullAndClear(context: Context) {
        val base = hub(context) ?: return
        val prefs = prefs(context)
        val since = prefs.getLong(KEY_SINCE, 0L)
        val req = Request.Builder().url("$base/api/usage/notification-dismissals?since=$since").get().build()
        val payload = http.newCall(req).execute().use { resp ->
            if (!resp.isSuccessful) return
            JSONObject(resp.body?.string() ?: return)
        }
        val items = payload.optJSONArray("items") ?: return
        val hubNow = payload.optLong("now")
        val offset = if (hubNow > 0L) hubNow - System.currentTimeMillis() else 0L
        var newest = since
        val manager = androidx.core.app.NotificationManagerCompat.from(context)
        for (i in 0 until items.length()) {
            val item = items.optJSONObject(i) ?: continue
            val id = item.optInt("id")
            val at = item.optLong("at")
            if (at > newest) newest = at
            val postedAt = prefs.getLong(postedKey(id), 0L)
            if (shouldClear(postedAt + offset, at)) {
                manager.cancel(id)
                prefs.edit().remove(postedKey(id)).apply()
            }
        }
        if (newest > since) prefs.edit().putLong(KEY_SINCE, newest).apply()
        clearOrphanSummaries(context)
    }

    private fun clearOrphanSummaries(context: Context) {
        val sys = context.getSystemService(NotificationManager::class.java) ?: return
        val active = sys.activeNotifications
        val manager = androidx.core.app.NotificationManagerCompat.from(context)
        for (section in SoftwareSectionId.entries) {
            val summaryId = NotificationIcons.summaryId(section)
            val group = NotificationIcons.groupKey(section)
            val hasChild = active.any { it.id != summaryId && it.notification.group == group }
            if (!hasChild) manager.cancel(summaryId)
        }
        val remaining = sys.activeNotifications
        if (remaining.none { it.id in 1 until 7000 }) {
            remaining.filter { it.id == 0 }.forEach { manager.cancel(it.tag, it.id) }
        }
    }

    private fun hub(context: Context): String? {
        val base = AppSettings.get(context).dispatchHubUrl.trim().trimEnd('/')
        return base.ifBlank { null }
    }

    private fun prefs(context: Context) =
        context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    private fun postedKey(notificationId: Int) = "posted_$notificationId"
}
