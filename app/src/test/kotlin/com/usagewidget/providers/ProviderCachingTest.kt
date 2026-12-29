package com.usagewidget.providers

import com.usagewidget.loadFixture
import com.usagewidget.providers.allmodels.AllmodelsUsageParser
import com.usagewidget.providers.gemini.GeminiQuotaClient
import com.usagewidget.providers.gemini.GeminiResponse
import com.usagewidget.providers.openai.OpenAiUsageParser
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.Base64

class ProviderCachingTest {
    @Test
    fun geminiQuotaClientUsesCachedLoadCodeAssistWhenProvided() {
        val methods = mutableListOf<String>()
        var saved: String? = null
        val plan = loadFixture("gemini-plan.json")
        val daily = loadFixture("gemini-daily.json")

        val first = GeminiQuotaClient(
            onLoadCodeAssist = { saved = it }
        ) { _, method, _, _ ->
            methods += method
            GeminiResponse(200, if (method == "loadCodeAssist") plan else daily)
        }
        val snap1 = first.fetch()
        assertNotNull(snap1)
        assertEquals("Ultra", snap1!!.planLabel)
        assertTrue("loadCodeAssist" in methods)
        assertEquals(plan, saved)

        methods.clear()
        val second = GeminiQuotaClient(
            cachedLoadCodeAssistJson = saved
        ) { _, method, _, _ ->
            methods += method
            GeminiResponse(200, daily)
        }
        val snap2 = second.fetch()
        assertNotNull(snap2)
        assertEquals("Ultra", snap2!!.planLabel)
        assertFalse("loadCodeAssist" in methods)
    }

    @Test
    fun openAiJwtExpiryMsParsesExpClaimSafely() {
        val payload = Base64.getUrlEncoder().withoutPadding()
            .encodeToString("""{"exp":1800003600,"account_id":"acct_1"}""".toByteArray())
        val token = "eyJhbGciOiJub25lIn0.$payload.sig"
        assertEquals(1_800_003_600_000L, OpenAiUsageParser.jwtExpiryMs(token))
        assertNull(OpenAiUsageParser.jwtExpiryMs("not-a-jwt"))
    }

    @Test
    fun allmodelsExtractRecentTopupUsdMatchesParsedFixture() {
        val history = loadFixture("allmodels-history.json")
        assertEquals(10.0, AllmodelsUsageParser.extractRecentTopupUsd(listOf(history)), 0.001)
    }
}
