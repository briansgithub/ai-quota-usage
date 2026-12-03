package com.usagewidget.ui.dispatch

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.usagewidget.data.AppSettings
import com.usagewidget.data.DispatchModelUsage
import com.usagewidget.data.DispatchPromptClient
import com.usagewidget.data.DispatchPromptRow
import com.usagewidget.data.DispatchSubRequest
import com.usagewidget.widget.DispatchPromptWidgetPublisher
import kotlinx.coroutines.launch
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

class DispatchPromptDetailActivity : ComponentActivity() {
    companion object {
        const val EXTRA_PROMPT_ID = "prompt_id"
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val promptId = intent?.getStringExtra(EXTRA_PROMPT_ID).orEmpty()
        val settings = AppSettings.get(this)
        setContent {
            MaterialTheme(colorScheme = darkColorScheme()) {
                DispatchPromptDetailScreen(
                    promptId = promptId,
                    initialRow = DispatchPromptClient.findPromptById(this, promptId),
                    initialUseLongLimits = settings.dispatchPromptUseLongLimits,
                    ratioLookup = { pool -> settings.learnedLongLimitRatio(pool) },
                    onToggleLimitBasis = { useLong ->
                        settings.dispatchPromptUseLongLimits = useLong
                        DispatchPromptWidgetPublisher.pushBasisToggleSync(applicationContext, useLong)
                    },
                    onRefresh = {
                        DispatchPromptClient.refresh(this, limit = 25)
                        DispatchPromptWidgetPublisher.refreshAndPush(this)
                        DispatchPromptClient.findPromptById(this, promptId)
                    },
                    onClose = { finish() }
                )
            }
        }
    }
}

private val FULL_TIME_FMT: DateTimeFormatter =
    DateTimeFormatter.ofPattern("MMM d, yyyy · h:mm a", Locale.US).withZone(ZoneId.of("America/New_York"))

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DispatchPromptDetailScreen(
    promptId: String,
    initialRow: DispatchPromptRow?,
    initialUseLongLimits: Boolean,
    ratioLookup: (String) -> Double,
    onToggleLimitBasis: suspend (Boolean) -> Unit,
    onRefresh: suspend () -> DispatchPromptRow?,
    onClose: () -> Unit
) {
    var row by remember { mutableStateOf(initialRow) }
    var useLongLimits by remember { mutableStateOf(initialUseLongLimits) }
    var refreshing by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    val bg = Color(0xFF0F131A)
    val cardBg = Color(0xFF171D27)
    val muted = Color(0xFF8B949E)

    Scaffold(
        containerColor = bg,
        topBar = {
            TopAppBar(
                title = { Text("Prompt Breakdown", fontSize = 17.sp, fontWeight = FontWeight.Bold) },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = cardBg,
                    titleContentColor = Color(0xFFE6EDF3)
                ),
                navigationIcon = {
                    TextButton(onClick = onClose) {
                        Text("← Back", color = Color(0xFF58A6FF))
                    }
                },
                actions = {
                    TextButton(
                        enabled = !refreshing,
                        onClick = {
                            scope.launch {
                                refreshing = true
                                row = runCatching { onRefresh() }.getOrNull() ?: row
                                refreshing = false
                            }
                        }
                    ) {
                        Text(if (refreshing) "Syncing..." else "↻ Sync", color = Color(0xFF58A6FF))
                    }
                }
            )
        }
    ) { padding ->
        val current = row
        if (current == null) {
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .padding(padding)
                    .padding(20.dp),
                verticalArrangement = Arrangement.Center,
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Text("Prompt $promptId not found in local cache.", color = muted)
                Spacer(Modifier.height(12.dp))
                Button(
                    onClick = {
                        scope.launch {
                            refreshing = true
                            row = runCatching { onRefresh() }.getOrNull()
                            refreshing = false
                        }
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF238636))
                ) {
                    Text("Sync from BIGBOY")
                }
            }
            return@Scaffold
        }

        val tsSec = if (current.createdAt > 0.0) current.createdAt else current.updatedAt
        val formattedTime = if (tsSec > 0.0) FULL_TIME_FMT.format(Instant.ofEpochMilli((tsSec * 1000.0).toLong())) else "Unknown time"

        LazyColumn(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            // Original prompt summary header card
            item {
                Card(
                    colors = CardDefaults.cardColors(containerColor = cardBg),
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(modifier = Modifier.padding(14.dp)) {
                        // Origin + Agent Dispatch indicator pills
                        Row(
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            val originColor = when (current.source.lowercase(Locale.US)) {
                                "codex" -> Color(0xFF3FB950)
                                "antigravity" -> Color(0xFF58A6FF)
                                else -> Color(0xFFE6B84C)
                            }
                            Text(
                                text = current.originDisplayName,
                                color = originColor,
                                fontSize = 11.sp,
                                fontWeight = FontWeight.Bold,
                                modifier = Modifier
                                    .background(Color(0xFF10151F), RoundedCornerShape(6.dp))
                                    .padding(horizontal = 8.dp, vertical = 3.dp)
                            )
                            Text(
                                text = if (current.usedDispatch) "⚡ Used Agent Dispatch" else "Direct Prompt",
                                color = if (current.usedDispatch) Color(0xFFE6B84C) else muted,
                                fontSize = 11.sp,
                                fontWeight = if (current.usedDispatch) FontWeight.Bold else FontWeight.Medium,
                                modifier = Modifier
                                    .background(Color(0xFF10151F), RoundedCornerShape(6.dp))
                                    .padding(horizontal = 8.dp, vertical = 3.dp)
                            )
                        }
                        Spacer(Modifier.height(8.dp))
                        Text(
                            text = current.title.ifBlank { current.stableId },
                            color = Color(0xFFE6EDF3),
                            fontSize = 16.sp,
                            fontWeight = FontWeight.SemiBold
                        )
                        Spacer(Modifier.height(6.dp))
                        val dur = formatDuration(current.durationS)
                        val tok = if (current.totalTokens > 0) "${current.totalTokens} tok" else "0 tok"
                        val workerNote = current.workerDurationS?.let { w ->
                            val sp = current.parallelSpeedup?.let { " (${String.format(Locale.US, "%.1fx", it)})" } ?: ""
                            " · workers ${formatDuration(w)}$sp"
                        } ?: ""
                        Text(
                            text = "$formattedTime · #${current.workspace} · ${current.status} · $dur$workerNote · $tok",
                            color = muted,
                            fontSize = 12.sp
                        )
                        Spacer(Modifier.height(10.dp))
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Text(
                                text = if (useLongLimits) "% of Long Limits" else "% of 5-Hour Limits",
                                color = muted,
                                fontSize = 11.sp,
                                fontWeight = FontWeight.Medium
                            )
                            LimitBasisSegmentedToggle(
                                useLongLimits = useLongLimits,
                                onSelect = { nextLong ->
                                    if (nextLong != useLongLimits) {
                                        useLongLimits = nextLong
                                        scope.launch { runCatching { onToggleLimitBasis(nextLong) } }
                                    }
                                }
                            )
                        }
                        Spacer(Modifier.height(6.dp))
                        ModelSummaryBar(current, useLongLimits, ratioLookup)
                    }
                }
            }

            item {
                Text(
                    text = "Sub-Prompts & Model Executions (${current.subRequests.size})",
                    color = Color(0xFF58A6FF),
                    fontSize = 14.sp,
                    fontWeight = FontWeight.Bold
                )
            }

            items(current.subRequests) { sub ->
                SubRequestCard(
                    sub = sub,
                    cardBg = cardBg,
                    muted = muted,
                    useLongLimits = useLongLimits,
                    fallbackRatio = ratioLookup(sub.pool)
                )
            }
        }
    }
}

@Composable
private fun LimitBasisSegmentedToggle(
    useLongLimits: Boolean,
    onSelect: (Boolean) -> Unit
) {
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(8.dp))
            .background(Color(0xFF10151F))
            .padding(2.dp),
        horizontalArrangement = Arrangement.spacedBy(2.dp)
    ) {
        val longBg = if (useLongLimits) Color(0xFF1E2D45) else Color.Transparent
        val fiveBg = if (!useLongLimits) Color(0xFF1A3026) else Color.Transparent
        Text(
            text = "Long",
            color = if (useLongLimits) Color(0xFF79C0FF) else Color(0xFF8B949E),
            fontSize = 11.sp,
            fontWeight = if (useLongLimits) FontWeight.Bold else FontWeight.Normal,
            modifier = Modifier
                .clip(RoundedCornerShape(6.dp))
                .background(longBg)
                .clickable { onSelect(true) }
                .padding(horizontal = 10.dp, vertical = 4.dp)
        )
        Text(
            text = "5hr",
            color = if (!useLongLimits) Color(0xFF56D364) else Color(0xFF8B949E),
            fontSize = 11.sp,
            fontWeight = if (!useLongLimits) FontWeight.Bold else FontWeight.Normal,
            modifier = Modifier
                .clip(RoundedCornerShape(6.dp))
                .background(fiveBg)
                .clickable { onSelect(false) }
                .padding(horizontal = 10.dp, vertical = 4.dp)
        )
    }
}

@Composable
private fun ModelSummaryBar(
    row: DispatchPromptRow,
    useLongLimits: Boolean,
    ratioLookup: (String) -> Double
) {
    val cols = listOf(
        Triple("gemini", "Gemini", Color(0xFF58A6FF)),
        Triple("codex", "Codex", Color(0xFF3FB950)),
        Triple("claude", "Claude", Color(0xFFE6B84C)),
        Triple("grok", "Grok", Color(0xFFBC8CFF)),
        Triple("cursor", "Cursor", Color(0xFF39C5CF)),
    )
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .background(Color(0xFF10151F), RoundedCornerShape(8.dp))
            .padding(vertical = 8.dp, horizontal = 6.dp),
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        cols.forEach { (key, label, color) ->
            val u = row.usageForColumn(key)
            Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.weight(1f)) {
                Text(label, color = color, fontSize = 11.sp, fontWeight = FontWeight.Bold)
                Spacer(Modifier.height(2.dp))
                Text(
                    text = formatDetailedPct(u, useLongLimits, ratioLookup(key)),
                    color = if (u != null) Color(0xFFE6EDF3) else Color(0xFF6E7681),
                    fontSize = 12.sp,
                    fontFamily = FontFamily.Monospace,
                    fontWeight = if (u != null) FontWeight.Bold else FontWeight.Normal
                )
            }
        }
    }
}

@Composable
private fun SubRequestCard(
    sub: DispatchSubRequest,
    cardBg: Color,
    muted: Color,
    useLongLimits: Boolean,
    fallbackRatio: Double
) {
    val poolColor = when (sub.pool.lowercase(Locale.US)) {
        "gemini" -> Color(0xFF58A6FF)
        "codex" -> Color(0xFF3FB950)
        "claude" -> Color(0xFFE6B84C)
        "cursor-grok", "grok" -> Color(0xFFBC8CFF)
        "cursor-models", "cursor" -> Color(0xFF39C5CF)
        else -> Color(0xFF8B949E)
    }
    Card(
        colors = CardDefaults.cardColors(containerColor = cardBg),
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(modifier = Modifier.padding(12.dp)) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text(
                    text = "${sub.pool}/${sub.tier}" + (sub.modelUsed?.let { " ($it)" } ?: ""),
                    color = poolColor,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Bold
                )
                val shown = sub.displayPct(useLongLimits, fallbackRatio)
                val pctStr = when {
                    sub.pool == "shell" || sub.method == "zero" -> "0%"
                    sub.method == "none" -> "—"
                    sub.method == "estimated" -> "~${String.format(Locale.US, "%.2f%%", shown)}"
                    else -> String.format(Locale.US, "%.2f%%", shown)
                }
                Text(
                    text = "$pctStr · ${sub.status}",
                    color = Color(0xFFE6EDF3),
                    fontSize = 12.sp,
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.SemiBold
                )
            }

            Spacer(Modifier.height(4.dp))
            val dur = formatDuration(sub.durationS)
            Text(
                text = "${sub.taskId} · $dur · in:${sub.inputTokens} cached:${sub.cachedTokens} out:${sub.outputTokens} think:${sub.thinkingTokens}",
                color = muted,
                fontSize = 11.sp,
                fontFamily = FontFamily.Monospace
            )

            if (sub.brief.isNotBlank()) {
                Spacer(Modifier.height(8.dp))
                Text("Sub-prompt", color = muted, fontSize = 10.sp, fontWeight = FontWeight.Bold)
                Text(sub.brief, color = Color(0xFFD0D7DE), fontSize = 12.sp)
            }

            if (sub.summary.isNotBlank()) {
                Spacer(Modifier.height(8.dp))
                Text("Result", color = muted, fontSize = 10.sp, fontWeight = FontWeight.Bold)
                Text(sub.summary, color = Color(0xFFE6EDF3), fontSize = 12.sp)
            }
        }
    }
}

private fun formatDuration(sec: Double?): String {
    if (sec == null || sec < 0.0) return "-"
    val totalSec = Math.round(sec)
    if (totalSec < 60L) return "${String.format(Locale.US, "%.1f", sec)}s"
    val mins = totalSec / 60L
    val remSec = totalSec % 60L
    if (mins < 60L) return "${mins}m ${remSec}s"
    val hrs = mins / 60L
    val remMin = mins % 60L
    return "${hrs}h ${remMin}m"
}

private fun formatDetailedPct(u: DispatchModelUsage?, useLongLimits: Boolean, fallbackRatio: Double): String {
    if (u == null) return "—"
    if (u.method == "none") return "used"
    val prefix = if (u.method == "estimated") "~" else ""
    val shown = u.displayPct(useLongLimits, fallbackRatio)
    return "$prefix${String.format(Locale.US, "%.2f%%", shown)}"
}
