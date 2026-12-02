package com.usagewidget.data

import kotlinx.serialization.json.Json
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class DispatchPromptClientTest {
    private val json = Json { ignoreUnknownKeys = true }

    @Test
    fun parsesUnifiedCodexAndAntigravityRowsWithDispatchIndicator() {
        val raw = """
            {
              "node": "bigboy",
              "prompts": [
                {
                  "prompt_id": "cx_abc_0001",
                  "goal_id": "goal_1111111111",
                  "source": "codex",
                  "used_dispatch": true,
                  "title": "Use agent dispatch to design icons",
                  "sub_count": 4,
                  "models": [
                    {"pool": "codex", "pct_used": 5.0, "long_pct_used": 0.727, "method": "measured"},
                    {"pool": "gemini", "pct_used": 0.59, "long_pct_used": 0.147, "method": "estimated"}
                  ]
                },
                {
                  "prompt_id": "ag_def_0002",
                  "goal_id": "ag_def_0002",
                  "source": "antigravity",
                  "used_dispatch": false,
                  "title": "Explain quota tracking",
                  "sub_count": 1,
                  "models": [
                    {"pool": "gemini", "pct_used": 2.24, "long_pct_used": 0.56, "method": "estimated"}
                  ]
                }
              ]
            }
        """.trimIndent()

        val resp = json.decodeFromString<DispatchPromptUsageResponse>(raw)
        assertEquals(2, resp.prompts.size)

        val cx = resp.prompts[0]
        assertTrue(cx.usedDispatch)
        assertEquals("CX", cx.shortOrigin)
        assertEquals("Codex", cx.originDisplayName)
        assertEquals(5.0, cx.usageForColumn("codex")!!.displayPct(useLongLimits = false), 0.001)
        assertEquals(0.727, cx.usageForColumn("codex")!!.displayPct(useLongLimits = true), 0.001)
        assertEquals(0.59, cx.usageForColumn("gemini")!!.displayPct(useLongLimits = false), 0.001)
        assertEquals(0.147, cx.usageForColumn("gemini")!!.displayPct(useLongLimits = true), 0.001)

        val ag = resp.prompts[1]
        assertFalse(ag.usedDispatch)
        assertEquals("AG", ag.shortOrigin)
        assertEquals("Antigravity", ag.originDisplayName)
        assertNotNull(ag.usageForColumn("gemini"))
        assertEquals(2.24, ag.usageForColumn("gemini")!!.displayPct(useLongLimits = false), 0.001)
        assertEquals(0.56, ag.usageForColumn("gemini")!!.displayPct(useLongLimits = true), 0.001)
    }

    @Test
    fun metricOrderPutsMostUsefulNormalizedMetricFirstAsDefault() {
        assertEquals(PromptTableMetric.MPG, PromptTableMetric.entries.first())
        assertEquals(PromptTableMetric.MPG, PromptTableMetric.fromKey(null))
        assertEquals(
            listOf("mpg", "tax", "per_sub", "long", "five_h"),
            PromptTableMetric.entries.map { it.key }
        )
        assertEquals("14k", DispatchPromptClient.formatMpgValue(14.2))
        assertEquals("6.5k", DispatchPromptClient.formatMpgValue(6.52))
        assertEquals("450", DispatchPromptClient.formatMpgValue(0.45))
        assertEquals("31x", DispatchPromptClient.formatTaxValue(31.2))
        assertEquals("4.5x", DispatchPromptClient.formatTaxValue(4.52))
    }
}
