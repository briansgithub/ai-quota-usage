package com.usagewidget.data

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PromptLedgerTest {
    private val body = """
        {"node":"bigboy","generated_at":1796300000.0,"since":0.0,"total":3,"truncated":true,
         "entries":[
           {"prompt_id":"cc_a_0001","created_at":1796000000.5,"machine":"bigboy","source":"claude","title":"one","new_field":7},
           {"prompt_id":"","created_at":1796000001.0},
           {"prompt_id":"cx_b_0001","created_at":1796000100.0,"machine":null,"source":"codex"},
           "not an object"
         ]}
    """.trimIndent()

    @Test
    fun parsesEntriesAndKeepsTheRecordVerbatim() {
        val page = PromptLedger.parsePage(body)
        assertEquals("bigboy", page.node)
        assertEquals(3, page.total)
        assertTrue(page.truncated)
        assertEquals(listOf("cc_a_0001", "cx_b_0001"), page.rows.map { it.promptId })
        val first = page.rows[0]
        assertEquals(1796000000.5, first.createdAt, 0.0)
        assertEquals("bigboy", first.machine)
        assertEquals("claude", first.source)
        assertTrue("unknown fields survive", first.json.contains("\"new_field\":7"))
        assertNull(page.rows[1].machine)
    }

    @Test
    fun sinceRefetchesThreeDaysOfOverlap() {
        assertEquals(0.0, PromptLedger.sinceFor(null), 0.0)
        assertEquals(1796000000.0 - 3 * 86_400, PromptLedger.sinceFor(1796000000.0), 0.0)
        assertEquals(0.0, PromptLedger.sinceFor(1000.0), 0.0)
    }

    @Test
    fun fullSyncOnFirstRunDailyAndWhenForced() {
        val day = PromptLedger.FULL_SYNC_MS
        assertTrue(PromptLedger.needsFullSync(0L, 5_000L, forced = false))
        assertFalse(PromptLedger.needsFullSync(1_000L, 1_000L + day - 1, forced = false))
        assertTrue(PromptLedger.needsFullSync(1_000L, 1_000L + day, forced = false))
        assertTrue(PromptLedger.needsFullSync(1_000L, 1_001L, forced = true))
    }

    @Test
    fun pagesUntilNotTruncatedAndNeverLoops() {
        val page = PromptLedger.parsePage(body)
        assertEquals(1796000100.0, PromptLedger.nextSince(page, 0.0)!!, 0.0)
        // Same newest timestamp as the current since: stop rather than repeat the page
        assertNull(PromptLedger.nextSince(page, 1796000100.0))
        assertNull(PromptLedger.nextSince(page.copy(truncated = false), 0.0))
        assertFalse(PromptLedger.parsePage("""{"entries":[]}""").truncated)
    }

    @Test
    fun buildsLedgerUrl() {
        assertEquals(
            "http://hub:8780/api/analytics/ledger?since=12.500&limit=5000",
            PromptLedger.ledgerUrl("http://hub:8780/ ", 12.5)
        )
    }
}
