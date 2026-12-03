package com.usagewidget.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import java.io.OutputStream

/**
 * Every prompt the dispatch hub has recorded (all PCs), kept on the phone for offline viewing and
 * export. Rows are the hub's ledger records stored verbatim as JSON, keyed by `prompt_id`.
 */
class PromptHistoryStore private constructor(context: Context) :
    SQLiteOpenHelper(context.applicationContext, DB_NAME, null, DB_VERSION) {

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE prompts (
                prompt_id TEXT PRIMARY KEY,
                created_at REAL NOT NULL,
                machine TEXT,
                source TEXT,
                json TEXT NOT NULL,
                synced_at_ms INTEGER NOT NULL
            )
            """.trimIndent()
        )
        db.execSQL("CREATE INDEX idx_prompts_created ON prompts(created_at)")
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = Unit

    fun upsert(rows: List<LedgerRow>, nowMs: Long = System.currentTimeMillis()): Int {
        if (rows.isEmpty()) return 0
        val db = writableDatabase
        db.beginTransaction()
        try {
            for (r in rows) {
                val cv = ContentValues().apply {
                    put("prompt_id", r.promptId)
                    put("created_at", r.createdAt)
                    put("machine", r.machine)
                    put("source", r.source)
                    put("json", r.json)
                    put("synced_at_ms", nowMs)
                }
                db.insertWithOnConflict("prompts", null, cv, SQLiteDatabase.CONFLICT_REPLACE)
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        return rows.size
    }

    fun maxCreatedAt(): Double? =
        readableDatabase.rawQuery("SELECT MAX(created_at) FROM prompts", null).use { c ->
            if (c.moveToFirst() && !c.isNull(0)) c.getDouble(0) else null
        }

    fun count(): Int =
        readableDatabase.rawQuery("SELECT COUNT(*) FROM prompts", null).use { c ->
            if (c.moveToFirst()) c.getInt(0) else 0
        }

    /** Prompt counts per PC ("?" for rows the hub did not label). */
    fun countsByMachine(): Map<String, Int> =
        readableDatabase.rawQuery(
            "SELECT COALESCE(NULLIF(machine, ''), '?'), COUNT(*) FROM prompts GROUP BY 1 ORDER BY 2 DESC",
            null
        ).use { c ->
            buildMap { while (c.moveToNext()) put(c.getString(0), c.getInt(1)) }
        }

    /** Writes every stored prompt as JSON Lines, oldest first. Returns the row count. */
    fun exportJsonl(out: OutputStream): Int {
        var n = 0
        val writer = out.bufferedWriter(Charsets.UTF_8)
        readableDatabase.rawQuery("SELECT json FROM prompts ORDER BY created_at ASC", null).use { c ->
            while (c.moveToNext()) {
                writer.write(c.getString(0))
                writer.write("\n")
                n++
            }
        }
        writer.flush()
        return n
    }

    companion object {
        private const val DB_NAME = "prompt_history.db"
        private const val DB_VERSION = 1

        @Volatile private var instance: PromptHistoryStore? = null

        fun get(context: Context): PromptHistoryStore =
            instance ?: synchronized(this) {
                instance ?: PromptHistoryStore(context).also { instance = it }
            }
    }
}
