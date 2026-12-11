package com.usagewidget.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import com.usagewidget.domain.MeterBarKind
import com.usagewidget.domain.UsageHistory
import com.usagewidget.domain.UsageHistoryPoint
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

/**
 * Local SQLite time-series store for per-model usage history on Android.
 * Automatically coalesces redundant flat plateau samples and prunes points older than 30 days.
 */
class UsageHistoryStore private constructor(context: Context) :
    SQLiteOpenHelper(context.applicationContext, DB_NAME, null, DB_VERSION) {

    private val _revision = MutableStateFlow(0L)
    val revision: StateFlow<Long> = _revision

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE usage_points (
                meter_id TEXT NOT NULL,
                timestamp_ms INTEGER NOT NULL,
                section_id TEXT NOT NULL,
                title TEXT NOT NULL,
                used_percent REAL NOT NULL,
                resets_at_ms INTEGER,
                window_length_ms INTEGER,
                bar_kind TEXT NOT NULL,
                PRIMARY KEY (meter_id, timestamp_ms)
            )
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX idx_usage_points_ts ON usage_points(timestamp_ms)")
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = Unit

    @Synchronized
    fun record(points: List<UsageHistoryPoint>, nowMs: Long = System.currentTimeMillis()): Int {
        if (points.isEmpty()) return 0
        val cutoff = nowMs - UsageHistory.MAX_RETENTION_MS
        val db = writableDatabase
        var written = 0
        db.beginTransaction()
        try {
            for (p in points.sortedBy { it.timestampMs }) {
                if (p.timestampMs < cutoff) continue
                val recent = lastTwoForMeter(db, p.meterId)
                if (recent.size == 2 && UsageHistory.shouldCoalescePlateau(recent[0], recent[1], p)) {
                    db.delete(
                        "usage_points",
                        "meter_id = ? AND timestamp_ms = ?",
                        arrayOf(p.meterId, recent[1].timestampMs.toString())
                    )
                }
                val cv = ContentValues().apply {
                    put("meter_id", p.meterId)
                    put("timestamp_ms", p.timestampMs)
                    put("section_id", p.sectionId)
                    put("title", p.title)
                    put("used_percent", p.usedPercent)
                    if (p.resetsAtEpochMs != null) put("resets_at_ms", p.resetsAtEpochMs) else putNull("resets_at_ms")
                    if (p.windowLengthMs != null) put("window_length_ms", p.windowLengthMs) else putNull("window_length_ms")
                    put("bar_kind", p.barKind.name)
                }
                db.insertWithOnConflict("usage_points", null, cv, SQLiteDatabase.CONFLICT_REPLACE)
                written++
            }
            db.delete("usage_points", "timestamp_ms < ?", arrayOf(cutoff.toString()))
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        if (written > 0) {
            _revision.value = _revision.value + 1L
        }
        return written
    }

    @Synchronized
    fun isEmpty(): Boolean =
        readableDatabase.rawQuery("SELECT 1 FROM usage_points LIMIT 1", null).use { c ->
            !c.moveToFirst()
        }

    @Synchronized
    fun pointsSince(sinceMs: Long): List<UsageHistoryPoint> {
        val out = mutableListOf<UsageHistoryPoint>()
        // Include one extra buffer window before sinceMs so charts can anchor left edges smoothly.
        val queryStart = (sinceMs - UsageHistory.MAX_RETENTION_MS.coerceAtMost(24L * 3_600_000L)).coerceAtLeast(0L)
        readableDatabase.rawQuery(
            """
            SELECT meter_id, timestamp_ms, section_id, title, used_percent, resets_at_ms, window_length_ms, bar_kind
            FROM usage_points
            WHERE timestamp_ms >= ?
            ORDER BY timestamp_ms ASC, meter_id ASC
            """.trimIndent(),
            arrayOf(queryStart.toString())
        ).use { c ->
            while (c.moveToNext()) {
                out += readRow(c)
            }
        }
        return out
    }

    @Synchronized
    fun count(): Int =
        readableDatabase.rawQuery("SELECT COUNT(*) FROM usage_points", null).use { c ->
            if (c.moveToFirst()) c.getInt(0) else 0
        }

    private fun lastTwoForMeter(db: SQLiteDatabase, meterId: String): List<UsageHistoryPoint> {
        val rows = mutableListOf<UsageHistoryPoint>()
        db.rawQuery(
            """
            SELECT meter_id, timestamp_ms, section_id, title, used_percent, resets_at_ms, window_length_ms, bar_kind
            FROM usage_points
            WHERE meter_id = ?
            ORDER BY timestamp_ms DESC
            LIMIT 2
            """.trimIndent(),
            arrayOf(meterId)
        ).use { c ->
            while (c.moveToNext()) {
                rows += readRow(c)
            }
        }
        return rows.reversed()
    }

    private fun readRow(c: android.database.Cursor): UsageHistoryPoint = UsageHistoryPoint(
        meterId = c.getString(0),
        timestampMs = c.getLong(1),
        sectionId = c.getString(2),
        title = c.getString(3),
        usedPercent = c.getDouble(4),
        resetsAtEpochMs = if (c.isNull(5)) null else c.getLong(5),
        windowLengthMs = if (c.isNull(6)) null else c.getLong(6),
        barKind = runCatching { MeterBarKind.valueOf(c.getString(7)) }.getOrDefault(MeterBarKind.PACE)
    )

    companion object {
        private const val DB_NAME = "usage_history.db"
        private const val DB_VERSION = 1

        @Volatile private var instance: UsageHistoryStore? = null

        fun get(context: Context): UsageHistoryStore =
            instance ?: synchronized(this) {
                instance ?: UsageHistoryStore(context).also { instance = it }
            }
    }
}
