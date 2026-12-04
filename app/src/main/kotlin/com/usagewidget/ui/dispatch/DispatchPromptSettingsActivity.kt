package com.usagewidget.ui.dispatch

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import com.usagewidget.MainActivity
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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.usagewidget.data.AppSettings
import com.usagewidget.data.DispatchPromptClient
import com.usagewidget.data.PromptHistoryStore
import com.usagewidget.data.PromptHistorySync
import com.usagewidget.data.PromptTableMetric
import com.usagewidget.widget.DispatchPromptWidgetPublisher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class DispatchPromptSettingsActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val settings = AppSettings.get(this)
        setContent {
            MaterialTheme(colorScheme = darkColorScheme()) {
                DispatchPromptSettingsScreen(
                    settings = settings,
                    onPushWidget = { DispatchPromptWidgetPublisher.push(applicationContext) },
                    onSyncNow = {
                        val res = DispatchPromptClient.refresh(
                            applicationContext,
                            limit = settings.dispatchPromptMaxRows.coerceAtLeast(25)
                        )
                        DispatchPromptWidgetPublisher.push(applicationContext)
                        res.fold(
                            onSuccess = { "Synced ${it.prompts.size} prompts from ${it.node}" },
                            onFailure = { "Sync failed: ${it.message ?: it.javaClass.simpleName}" }
                        )
                    },
                    onOpenAnalytics = {
                        val intent = Intent(this, MainActivity::class.java).apply {
                            putExtra(MainActivity.EXTRA_OPEN_ANALYTICS, true)
                            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                        }
                        startActivity(intent)
                        finish()
                    },
                    onClose = { finish() }
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DispatchPromptSettingsScreen(
    settings: AppSettings,
    onPushWidget: suspend () -> Unit,
    onSyncNow: suspend () -> String,
    onOpenAnalytics: () -> Unit,
    onClose: () -> Unit
) {
    val scope = rememberCoroutineScope()
    var selectedMetric by remember { mutableStateOf(PromptTableMetric.fromKey(settings.dispatchPromptMetric)) }
    var totalsPeriod by remember { mutableStateOf(settings.dispatchPromptTotalsPeriod) }
    var hiddenModels by remember { mutableStateOf(settings.dispatchPromptHiddenModels) }
    var sourceFilter by remember { mutableStateOf(settings.dispatchPromptSourceFilter) }
    var onlyDispatched by remember { mutableStateOf(settings.dispatchPromptOnlyDispatched) }
    var showOriginTag by remember { mutableStateOf(settings.dispatchPromptShowOriginTag) }
    var maxRows by remember { mutableIntStateOf(settings.dispatchPromptMaxRows) }
    var hubUrl by remember { mutableStateOf(settings.dispatchHubUrl) }
    var syncStatus by remember { mutableStateOf<String?>(null) }
    var syncing by remember { mutableStateOf(false) }

    val bg = Color(0xFF0F131A)
    val cardBg = Color(0xFF171D27)
    val muted = Color(0xFF8B949E)

    fun pushSoon() {
        scope.launch { runCatching { onPushWidget() } }
    }

    fun syncFilter() {
        scope.launch {
            onPushWidget()
            onSyncNow()
        }
    }

    Scaffold(
        containerColor = bg,
        topBar = {
            TopAppBar(
                title = { Text("Prompt Widget Settings", fontSize = 17.sp, fontWeight = FontWeight.Bold) },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = cardBg,
                    titleContentColor = Color(0xFFE6EDF3)
                ),
                navigationIcon = {
                    TextButton(onClick = onClose) {
                        Text("← Done", color = Color(0xFF58A6FF))
                    }
                }
            )
        }
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .verticalScroll(rememberScrollState())
                .padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            // 0. Quick jump to Token Efficiency Analytics
            Button(
                onClick = onOpenAnalytics,
                colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF1E2D45)),
                shape = RoundedCornerShape(10.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Text("Open Token Efficiency Analytics →", color = Color(0xFF79C0FF), fontWeight = FontWeight.Bold)
            }

            // 1. Widget Table Metric (ordered by apples-to-apples utility; #1 is default)
            Card(
                colors = CardDefaults.cardColors(containerColor = cardBg),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Text("Widget Display Metric", color = Color(0xFFE6EDF3), fontSize = 14.sp, fontWeight = FontWeight.Bold)
                    Text(
                        "Ordered from most fair apples-to-apples efficiency metric to raw burn %. You can also switch directly from the widget chip.",
                        color = muted,
                        fontSize = 12.sp
                    )
                    Spacer(Modifier.height(2.dp))
                    PromptTableMetric.entries.forEach { metric ->
                        val isSel = selectedMetric == metric
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(8.dp))
                                .background(if (isSel) Color(0xFF1E2D45) else Color(0xFF10151F))
                                .clickable {
                                    selectedMetric = metric
                                    settings.dispatchPromptMetric = metric.key
                                    pushSoon()
                                }
                                .padding(horizontal = 10.dp, vertical = 8.dp)
                        ) {
                            Text(
                                text = (if (isSel) "✓ " else "") + metric.title,
                                color = if (isSel) Color(0xFF79C0FF) else Color(0xFFE6EDF3),
                                fontSize = 13.sp,
                                fontWeight = if (isSel) FontWeight.Bold else FontWeight.Medium
                            )
                            Text(metric.hint, color = muted, fontSize = 11.sp)
                        }
                    }
                }
            }

            // 2. Frozen Totals Row Period
            Card(
                colors = CardDefaults.cardColors(containerColor = cardBg),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp)) {
                    Text("Frozen Totals Row Period", color = Color(0xFFE6EDF3), fontSize = 14.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(4.dp))
                    Text(
                        "Time window summed in the frozen Totals row at the top of the table.",
                        color = muted,
                        fontSize = 12.sp
                    )
                    Spacer(Modifier.height(10.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        val periods = listOf(
                            "5h" to "Last 5hr",
                            "24h" to "24h",
                            "7d" to "7d",
                            "all" to "All Time"
                        )
                        periods.forEach { (key, label) ->
                            OptionChip(
                                label = label,
                                selected = totalsPeriod == key,
                                accent = Color(0xFF79C0FF),
                                selectedBg = Color(0xFF1E2D45),
                                modifier = Modifier.weight(1f)
                            ) {
                                totalsPeriod = key
                                settings.dispatchPromptTotalsPeriod = key
                                pushSoon()
                            }
                        }
                    }
                }
            }

            // 3. Visible Model Columns
            Card(
                colors = CardDefaults.cardColors(containerColor = cardBg),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp)) {
                    Text("Visible Model Columns", color = Color(0xFFE6EDF3), fontSize = 14.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(4.dp))
                    Text(
                        "Toggle columns on or off. Hidden columns expand the Prompt column automatically.",
                        color = muted,
                        fontSize = 12.sp
                    )
                    Spacer(Modifier.height(10.dp))
                    val modelSpecs = listOf(
                        Triple("gemini", "Gemini (Gem)", Color(0xFF58A6FF)),
                        Triple("codex", "Codex (Cdx)", Color(0xFF3FB950)),
                        Triple("claude", "Claude (Cla)", Color(0xFFE6B84C)),
                        Triple("grok", "Grok (Grk)", Color(0xFFBC8CFF)),
                        Triple("cursor", "Cursor (Cur)", Color(0xFF39C5CF)),
                    )
                    modelSpecs.forEach { (key, label, color) ->
                        val visible = key !in hiddenModels
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .padding(vertical = 2.dp),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Text(label, color = if (visible) color else muted, fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                            Switch(
                                checked = visible,
                                onCheckedChange = { isChecked ->
                                    val next = if (isChecked) hiddenModels - key else hiddenModels + key
                                    hiddenModels = next
                                    settings.dispatchPromptHiddenModels = next
                                    pushSoon()
                                }
                            )
                        }
                    }
                }
            }

            // 4. Prompt Filtering
            Card(
                colors = CardDefaults.cardColors(containerColor = cardBg),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp)) {
                    Text("Prompt Filter", color = Color(0xFFE6EDF3), fontSize = 14.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(8.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        val sources = listOf("all" to "All", "codex" to "Codex", "antigravity" to "Antigravity")
                        sources.forEach { (key, label) ->
                            OptionChip(
                                label = label,
                                selected = sourceFilter == key,
                                accent = Color(0xFF58A6FF),
                                selectedBg = Color(0xFF1E2D45),
                                modifier = Modifier.weight(1f)
                            ) {
                                sourceFilter = key
                                settings.dispatchPromptSourceFilter = key
                                syncFilter()
                            }
                        }
                    }
                    Spacer(Modifier.height(10.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text("Only Agent Dispatch (⚡)", color = Color(0xFFE6EDF3), fontSize = 13.sp, fontWeight = FontWeight.Medium)
                            Text("Hide direct prompts that did not call agent-dispatch", color = muted, fontSize = 11.sp)
                        }
                        Switch(
                            checked = onlyDispatched,
                            onCheckedChange = { checked ->
                                onlyDispatched = checked
                                settings.dispatchPromptOnlyDispatched = checked
                                syncFilter()
                            }
                        )
                    }
                }
            }

            // 3. Display Options
            Card(
                colors = CardDefaults.cardColors(containerColor = cardBg),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp)) {
                    Text("Table Display", color = Color(0xFFE6EDF3), fontSize = 14.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(8.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text("Show origin tag (CX / AG)", color = Color(0xFFE6EDF3), fontSize = 13.sp, fontWeight = FontWeight.Medium)
                            Text("Show Codex (CX) or Antigravity (AG) next to date", color = muted, fontSize = 11.sp)
                        }
                        Switch(
                            checked = showOriginTag,
                            onCheckedChange = { checked ->
                                showOriginTag = checked
                                settings.dispatchPromptShowOriginTag = checked
                                pushSoon()
                            }
                        )
                    }
                    Spacer(Modifier.height(10.dp))
                    Text("Rows displayed", color = muted, fontSize = 12.sp)
                    Spacer(Modifier.height(6.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        listOf(10, 15, 25, 50).forEach { count ->
                            OptionChip(
                                label = "$count",
                                selected = maxRows == count,
                                accent = Color(0xFF58A6FF),
                                selectedBg = Color(0xFF1E2D45),
                                modifier = Modifier.weight(1f)
                            ) {
                                maxRows = count
                                settings.dispatchPromptMaxRows = count
                                pushSoon()
                            }
                        }
                    }
                }
            }

            // 4. Hub Connection
            Card(
                colors = CardDefaults.cardColors(containerColor = cardBg),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp)) {
                    Text("Dispatch Hub Connection", color = Color(0xFFE6EDF3), fontSize = 14.sp, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.height(6.dp))
                    OutlinedTextField(
                        value = hubUrl,
                        onValueChange = { hubUrl = it },
                        singleLine = true,
                        label = { Text("Tailscale Hub URL", fontSize = 12.sp) },
                        textStyle = androidx.compose.ui.text.TextStyle(
                            color = Color(0xFFE6EDF3),
                            fontFamily = FontFamily.Monospace,
                            fontSize = 13.sp
                        ),
                        colors = OutlinedTextFieldDefaults.colors(
                            focusedBorderColor = Color(0xFF58A6FF),
                            unfocusedBorderColor = Color(0xFF30363D)
                        ),
                        modifier = Modifier.fillMaxWidth()
                    )
                    Spacer(Modifier.height(10.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Button(
                            enabled = !syncing,
                            onClick = {
                                settings.dispatchHubUrl = hubUrl
                                scope.launch {
                                    syncing = true
                                    syncStatus = runCatching { onSyncNow() }.getOrElse { "Error: ${it.message}" }
                                    syncing = false
                                }
                            },
                            colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF238636)),
                            modifier = Modifier.weight(1f)
                        ) {
                            Text(if (syncing) "Syncing..." else "Save & Sync Now")
                        }
                        TextButton(
                            onClick = {
                                hubUrl = AppSettings.DEFAULT_DISPATCH_HUB_URL
                                settings.dispatchHubUrl = hubUrl
                                syncStatus = "Reset to default BIGBOY URL"
                            }
                        ) {
                            Text("Reset", color = muted)
                        }
                    }
                    syncStatus?.let { msg ->
                        Spacer(Modifier.height(6.dp))
                        Text(msg, color = Color(0xFF79C0FF), fontSize = 12.sp)
                    }
                }
            }

            // 5. Full prompt history kept on this phone
            PromptHistoryCard(cardBg = cardBg, muted = muted)
        }
    }
}

@Composable
private fun PromptHistoryCard(cardBg: Color, muted: Color) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var status by remember { mutableStateOf<com.usagewidget.data.PromptHistoryStatus?>(null) }
    var message by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }

    suspend fun reload() {
        status = withContext(Dispatchers.IO) { PromptHistorySync.status(context) }
    }
    LaunchedEffect(Unit) { reload() }

    val exporter = rememberLauncherForActivityResult(
        ActivityResultContracts.CreateDocument("application/x-ndjson")
    ) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            message = runCatching {
                val n = withContext(Dispatchers.IO) {
                    context.contentResolver.openOutputStream(uri)?.use { out ->
                        PromptHistoryStore.get(context).exportJsonl(out)
                    } ?: error("Could not open the file")
                }
                "Exported $n prompts"
            }.getOrElse { "Export failed: ${it.message}" }
        }
    }

    Card(
        colors = CardDefaults.cardColors(containerColor = cardBg),
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(modifier = Modifier.padding(14.dp)) {
            Text("Prompt History on This Phone", color = Color(0xFFE6EDF3), fontSize = 14.sp, fontWeight = FontWeight.Bold)
            Spacer(Modifier.height(4.dp))
            Text(
                "Every prompt the hub has recorded, from every PC, saved here and kept up to date in the background. Export it as JSON Lines for analysis.",
                color = muted,
                fontSize = 12.sp
            )
            Spacer(Modifier.height(8.dp))
            val s = status
            if (s != null) {
                val perPc = s.byMachine.entries.joinToString(" · ") { "${it.key} ${it.value}" }
                Text(
                    "${s.stored} prompts stored" + if (perPc.isNotEmpty()) "  ($perPc)" else "",
                    color = Color(0xFFE6EDF3),
                    fontSize = 13.sp
                )
                val synced = if (s.lastSyncMs > 0L) {
                    java.text.DateFormat.getDateTimeInstance(java.text.DateFormat.SHORT, java.text.DateFormat.SHORT)
                        .format(java.util.Date(s.lastSyncMs))
                } else "never"
                Text("Last synced: $synced" + if (s.node.isNotEmpty()) " from ${s.node}" else "", color = muted, fontSize = 12.sp)
                s.lastError?.let { Text("Last error: $it", color = Color(0xFFF85149), fontSize = 12.sp) }
            }
            Spacer(Modifier.height(10.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Button(
                    enabled = !busy,
                    onClick = {
                        scope.launch {
                            busy = true
                            message = PromptHistorySync.sync(context, force = true).fold(
                                onSuccess = { "Synced: $it prompts updated" },
                                onFailure = { "Sync failed: ${it.message ?: it.javaClass.simpleName}" }
                            )
                            reload()
                            busy = false
                        }
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF238636)),
                    modifier = Modifier.weight(1f)
                ) {
                    Text(if (busy) "Syncing..." else "Sync History Now")
                }
                Button(
                    enabled = !busy && (status?.stored ?: 0) > 0,
                    onClick = { exporter.launch("prompt-history-${java.time.LocalDate.now()}.jsonl") },
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF1E2D45)),
                    modifier = Modifier.weight(1f)
                ) {
                    Text("Export JSONL", color = Color(0xFF79C0FF))
                }
            }
            message?.let {
                Spacer(Modifier.height(6.dp))
                Text(it, color = Color(0xFF79C0FF), fontSize = 12.sp)
            }
        }
    }
}

@Composable
private fun OptionChip(
    label: String,
    selected: Boolean,
    accent: Color,
    selectedBg: Color,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    Column(
        modifier = modifier
            .clip(RoundedCornerShape(8.dp))
            .background(if (selected) selectedBg else Color(0xFF10151F))
            .clickable(onClick = onClick)
            .padding(vertical = 8.dp, horizontal = 6.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        Text(
            text = label,
            color = if (selected) accent else Color(0xFF8B949E),
            fontSize = 12.sp,
            fontWeight = if (selected) FontWeight.Bold else FontWeight.Normal,
            maxLines = 1
        )
    }
}
