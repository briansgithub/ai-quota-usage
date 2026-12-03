package com.usagewidget.data

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class EfficiencyAnalyticsClientTest {

    @Test
    fun parsesEfficiencyAnalyticsPayloadAndSelectsLongVsFiveHour() {
        val raw = """
            {
              "node": "bigboy",
              "range": "all",
              "host": "all",
              "total_prompts": 206,
              "low_sample_warning": true,
              "verdict": "Agent dispatch uses 60% less long-limit quota per deliverable.",
              "direct": {
                "count": 197,
                "total_sub_tasks": 220,
                "avg_sub_tasks": 1.12,
                "long_pct_per_1k_out": 0.052,
                "five_h_pct_per_1k_out": 0.21,
                "effective_input_per_output": 38.5,
                "long_pct_per_deliverable": 0.446,
                "five_h_pct_per_deliverable": 1.85,
                "median_long_pct": 0.35,
                "mean_long_pct": 0.52,
                "median_five_h_pct": 1.4,
                "mean_five_h_pct": 2.1,
                "cache_hit_pct": 82.6,
                "sec_per_deliverable": 24.5
              },
              "dispatch": {
                "count": 9,
                "total_sub_tasks": 25,
                "avg_sub_tasks": 2.78,
                "long_pct_per_1k_out": 0.056,
                "five_h_pct_per_1k_out": 0.32,
                "effective_input_per_output": 51.2,
                "long_pct_per_deliverable": 0.178,
                "five_h_pct_per_deliverable": 1.01,
                "median_long_pct": 0.58,
                "mean_long_pct": 0.72,
                "median_five_h_pct": 3.5,
                "mean_five_h_pct": 4.2,
                "cache_hit_pct": 67.4,
                "sec_per_deliverable": 14.2,
                "orchestrator_overhead_pct": 93.1,
                "worker_share_pct": 6.9,
                "primary_pool_offload_pct": 2.4
              },
              "deltas": {
                "long_pct_per_deliverable_delta_pct": -60.1,
                "five_h_pct_per_deliverable_delta_pct": -45.4
              },
              "by_host": [
                {"host": "codex", "label": "Codex", "direct": {"count": 10}, "dispatch": {"count": 4}}
              ],
              "daily_trend": [
                {"date": "2026-12-02", "direct_count": 20, "dispatch_count": 4, "direct_long_per_1k_out": 0.05, "dispatch_long_per_1k_out": 0.06}
              ]
            }
        """.trimIndent()

        val parsed = EfficiencyAnalyticsClient.parse(raw)
        assertEquals(206, parsed.totalPrompts)
        assertTrue(parsed.lowSampleWarning)
        assertEquals(0.446, parsed.direct.pctPerDeliverable(useLong = true), 0.0001)
        assertEquals(1.85, parsed.direct.pctPerDeliverable(useLong = false), 0.0001)
        assertEquals(-60.1, parsed.deltas.perDeliverableDelta(useLong = true)!!, 0.01)
        assertEquals(-45.4, parsed.deltas.perDeliverableDelta(useLong = false)!!, 0.01)
        assertEquals(93.1, parsed.dispatch.orchestratorOverheadPct, 0.01)
        assertEquals(1, parsed.byHost.size)
        assertEquals(1, parsed.dailyTrend.size)
    }

    @Test
    fun parsesRankedPromptsWithDiagnosticReasons() {
        val raw = """
            {
              "node": "bigboy",
              "range": "all",
              "host": "all",
              "dispatch_filter": "all",
              "sort_by": "score",
              "order": "best",
              "total_count": 2,
              "prompts": [
                {
                  "rank": 1,
                  "prompt_id": "p_best",
                  "iso_date": "2026-12-02",
                  "source": "codex",
                  "used_dispatch": true,
                  "title": "Clean dispatch task",
                  "mpg": 24.0,
                  "input_tax": 11.2,
                  "long_pct_used": 0.25,
                  "efficiency_score": 94.5,
                  "tier": "top",
                  "reasons": ["High yield (24.0k out / 1% Long)", "Lean context (11.2x input/output)"],
                  "reason_summary": "High yield (24.0k out / 1% Long) · Lean context (11.2x input/output)"
                }
              ]
            }
        """.trimIndent()

        val ranked = EfficiencyAnalyticsClient.parseRanked(raw)
        assertEquals(2, ranked.totalCount)
        assertEquals(1, ranked.prompts.size)
        val first = ranked.prompts[0]
        assertEquals(1, first.rank)
        assertEquals("top", first.tier)
        assertEquals(94.5, first.efficiencyScore, 0.01)
        assertTrue(first.reasonSummary.contains("High yield"))
    }

    @Test
    fun parsesRankedPromptModelThinkingAndIdleGap() {
        val raw = """
            {
              "total_count": 2,
              "prompts": [
                {"prompt_id": "a", "model_name": "claude-opus-5-5", "thinking_level": "high",
                 "conv_prompt_index": 4, "idle_before_s": 912.5},
                {"prompt_id": "b", "conv_prompt_index": 1, "idle_before_s": null}
              ]
            }
        """.trimIndent()

        val (a, b) = EfficiencyAnalyticsClient.parseRanked(raw).prompts
        assertEquals("claude-opus-5-5", a.modelName)
        assertEquals("high", a.thinkingLevel)
        assertEquals(4, a.convPromptIndex)
        assertEquals(912.5, a.idleBeforeS!!, 0.001)
        assertEquals(1, b.convPromptIndex)
        assertEquals(null, b.idleBeforeS)
    }

    @Test
    fun formatsIdleSpans() {
        assertEquals("42s", com.usagewidget.ui.analytics.fmtIdle(42.0))
        assertEquals("15m 12s", com.usagewidget.ui.analytics.fmtIdle(912.4))
        assertEquals("3h 12m", com.usagewidget.ui.analytics.fmtIdle(3 * 3600.0 + 12 * 60.0))
        assertEquals("2d 4h", com.usagewidget.ui.analytics.fmtIdle(2 * 86_400.0 + 4 * 3600.0 + 59.0))
    }
}
