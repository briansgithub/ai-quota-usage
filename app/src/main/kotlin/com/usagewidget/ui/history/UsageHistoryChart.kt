package com.usagewidget.ui.history

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.usagewidget.domain.Percent
import com.usagewidget.domain.UsageHistory
import com.usagewidget.domain.UsageHistoryPoint
import com.usagewidget.domain.UsageHistoryRange
import com.usagewidget.domain.UsageHistoryReadout
import com.usagewidget.domain.UsageHistorySeries
import com.usagewidget.domain.UsageHistoryWindowFilter
import com.usagewidget.ui.theme.CursorBar
import com.usagewidget.ui.theme.CursorChrome
import com.usagewidget.ui.theme.CursorMuted
import com.usagewidget.ui.theme.CursorOutline
import com.usagewidget.ui.theme.CursorSurfaceHigh
import com.usagewidget.ui.theme.CursorText
import com.usagewidget.ui.theme.primaryContainerDark
import com.usagewidget.util.NyTime
import java.time.Instant
import java.time.format.DateTimeFormatter
import java.util.Locale

private val fmtHourShort: DateTimeFormatter = DateTimeFormatter.ofPattern("h a", Locale.US)
private val fmtHourMin: DateTimeFormatter = DateTimeFormatter.ofPattern("h:mm a", Locale.US)
private val fmtMonthDayShort: DateTimeFormatter = DateTimeFormatter.ofPattern("M/d", Locale.US)
private val fmtReadout: DateTimeFormatter = DateTimeFormatter.ofPattern("MMM d, h:mm a", Locale.US)

internal fun rgbColor(rgb: Int): Color = Color(0xFF000000L or (rgb.toLong() and 0xFFFFFFL))

@OptIn(ExperimentalLayoutApi::class, ExperimentalFoundationApi::class)
@Composable
fun UsageHistoryPanel(
    pointsLoader: (UsageHistoryRange, Long) -> List<UsageHistoryPoint>,
    revision: Long,
    nowMs: Long,
    chartHeight: Dp = 210.dp,
    showSummaryTable: Boolean = false,
    headerAction: (@Composable () -> Unit)? = null
) {
    var range by rememberSaveable { mutableStateOf(UsageHistoryRange.HOURS_24) }
    var filter by rememberSaveable { mutableStateOf(UsageHistoryWindowFilter.ALL) }
    var hiddenMeters by remember { mutableStateOf<Set<String>>(emptySet()) }
    var scrubMs by remember { mutableStateOf<Long?>(null) }

    val rawPoints = remember(range, revision, nowMs / 30_000L) {
        pointsLoader(range, nowMs)
    }
    val allSeries = remember(rawPoints, range, filter, nowMs) {
        UsageHistory.buildSeries(rawPoints, range, filter, nowMs)
    }
    val visibleSeries = remember(allSeries, hiddenMeters) {
        allSeries.filter { it.meterId !in hiddenMeters }
    }
    val startMs = nowMs - range.durationMs
    val readout = remember(visibleSeries, scrubMs, range) {
        scrubMs?.let { UsageHistory.inspectAt(visibleSeries, it, range) }
    }

    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        // Header row (when used inside a card)
        if (headerAction != null) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                Text(
                    "USAGE OVER TIME",
                    color = CursorBar,
                    style = MaterialTheme.typography.labelMedium,
                    fontWeight = FontWeight.SemiBold,
                    letterSpacing = 0.8.sp
                )
                headerAction()
            }
        }

        // Range + window-type filter pills
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                UsageHistoryRange.entries.forEach { option ->
                    CompactPill(
                        label = option.label,
                        selected = range == option,
                        onClick = {
                            range = option
                            scrubMs = null
                        }
                    )
                }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                UsageHistoryWindowFilter.entries.forEach { option ->
                    CompactPill(
                        label = option.label,
                        selected = filter == option,
                        onClick = {
                            filter = option
                            scrubMs = null
                        }
                    )
                }
            }
        }

        // Scrub readout or quiet status line
        ReadoutStrip(
            readout = readout,
            visibleCount = visibleSeries.size,
            totalCount = allSeries.size,
            onClearScrub = { scrubMs = null }
        )

        // Chart canvas
        if (allSeries.isEmpty()) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(chartHeight)
                    .clip(RoundedCornerShape(12.dp))
                    .background(CursorChrome)
                    .border(1.dp, CursorOutline, RoundedCornerShape(12.dp))
                    .padding(16.dp),
                contentAlignment = Alignment.Center
            ) {
                Text(
                    "No usage history in this range yet.\nSamples are recorded automatically on each refresh.",
                    color = CursorMuted,
                    style = MaterialTheme.typography.bodySmall
                )
            }
        } else {
            UsageLineChart(
                series = visibleSeries,
                startMs = startMs,
                endMs = nowMs,
                range = range,
                readout = readout,
                onScrub = { scrubMs = it },
                modifier = Modifier
                    .fillMaxWidth()
                    .height(chartHeight)
            )
            val totalPoints = visibleSeries.sumOf { it.points.size }
            if (visibleSeries.isNotEmpty() && visibleSeries.all { it.points.size <= 1 }) {
                Text(
                    "Tracking started ($totalPoints sample${if (totalPoints == 1) "" else "s"}) · lines will grow as usage refreshes.",
                    color = CursorMuted,
                    style = MaterialTheme.typography.bodySmall
                )
            }
        }

        // Interactive model legend
        if (allSeries.isNotEmpty()) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text(
                    "Tap a model to show/hide · long-press to solo",
                    color = CursorMuted,
                    fontSize = 11.sp
                )
                if (hiddenMeters.isNotEmpty()) {
                    Text(
                        "Show all",
                        color = CursorBar,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier
                            .clip(RoundedCornerShape(6.dp))
                            .clickable { hiddenMeters = emptySet() }
                            .padding(horizontal = 6.dp, vertical = 2.dp)
                    )
                }
            }
            FlowRow(
                horizontalArrangement = Arrangement.spacedBy(6.dp),
                verticalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                allSeries.forEach { s ->
                    val enabled = s.meterId !in hiddenMeters
                    val dotColor = rgbColor(s.colorRgb)
                    val pct = Percent.round(s.latestUsedPercent)
                    Row(
                        modifier = Modifier
                            .clip(RoundedCornerShape(8.dp))
                            .background(if (enabled) CursorSurfaceHigh else Color.Transparent)
                            .border(
                                1.dp,
                                if (enabled) dotColor.copy(alpha = 0.55f) else CursorOutline,
                                RoundedCornerShape(8.dp)
                            )
                            .combinedClickable(
                                onClick = {
                                    hiddenMeters = if (enabled) hiddenMeters + s.meterId else hiddenMeters - s.meterId
                                },
                                onLongClick = {
                                    val others = allSeries.map { it.meterId }.toSet() - s.meterId
                                    hiddenMeters = if (hiddenMeters == others) emptySet() else others
                                }
                            )
                            .padding(horizontal = 8.dp, vertical = 5.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        Box(
                            modifier = Modifier
                                .size(8.dp)
                                .clip(CircleShape)
                                .background(if (enabled) dotColor else CursorMuted.copy(alpha = 0.4f))
                        )
                        Text(
                            text = s.label,
                            color = if (enabled) CursorText else CursorMuted,
                            fontSize = 11.5.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                        Text(
                            text = "$pct%",
                            color = if (enabled) dotColor else CursorMuted.copy(alpha = 0.6f),
                            fontSize = 11.5.sp,
                            fontWeight = FontWeight.SemiBold,
                            fontFamily = FontFamily.Monospace
                        )
                    }
                }
            }
        }

        // Per-model summary table on full-screen view
        if (showSummaryTable && visibleSeries.isNotEmpty()) {
            Spacer(Modifier.height(4.dp))
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .background(CursorChrome)
                    .border(1.dp, CursorOutline, RoundedCornerShape(12.dp))
                    .padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Row(modifier = Modifier.fillMaxWidth()) {
                    Text("MODEL", color = CursorMuted, fontSize = 10.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                    Text("NOW", color = CursorMuted, fontSize = 10.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.width(44.dp))
                    Text("PEAK", color = CursorMuted, fontSize = 10.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.width(44.dp))
                    Text("PTS", color = CursorMuted, fontSize = 10.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.width(34.dp))
                }
                visibleSeries.forEach { s ->
                    val dot = rgbColor(s.colorRgb)
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Row(
                            modifier = Modifier.weight(1f),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            Box(Modifier.size(7.dp).clip(CircleShape).background(dot))
                            Text(
                                s.label,
                                color = CursorText,
                                fontSize = 12.sp,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                        }
                        Text(
                            "${Percent.round(s.latestUsedPercent)}%",
                            color = CursorText,
                            fontSize = 12.sp,
                            fontFamily = FontFamily.Monospace,
                            modifier = Modifier.width(44.dp)
                        )
                        Text(
                            "${Percent.round(s.maxUsedPercent)}%",
                            color = dot,
                            fontSize = 12.sp,
                            fontFamily = FontFamily.Monospace,
                            modifier = Modifier.width(44.dp)
                        )
                        Text(
                            "${s.points.size}",
                            color = CursorMuted,
                            fontSize = 11.sp,
                            fontFamily = FontFamily.Monospace,
                            modifier = Modifier.width(34.dp)
                        )
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ReadoutStrip(
    readout: UsageHistoryReadout?,
    visibleCount: Int,
    totalCount: Int,
    onClearScrub: () -> Unit
) {
    if (readout == null) {
        val text = when {
            totalCount == 0 -> "Waiting for refresh samples"
            visibleCount == 0 -> "All models hidden — tap a chip below to show"
            else -> "Touch or drag chart to inspect · $visibleCount of $totalCount models shown"
        }
        Text(text, color = CursorMuted, fontSize = 11.5.sp)
        return
    }
    val stamp = Instant.ofEpochMilli(readout.timestampMs).atZone(NyTime.zone).format(fmtReadout)
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(8.dp))
            .background(CursorChrome)
            .border(1.dp, CursorOutline, RoundedCornerShape(8.dp))
            .padding(horizontal = 10.dp, vertical = 6.dp),
        verticalArrangement = Arrangement.spacedBy(4.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(stamp, color = CursorText, fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold)
            Text(
                "Clear",
                color = CursorBar,
                fontSize = 11.sp,
                modifier = Modifier.clickable(onClick = onClearScrub)
            )
        }
        FlowRow(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalArrangement = Arrangement.spacedBy(3.dp)
        ) {
            readout.entries.forEach { e ->
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(4.dp)
                ) {
                    Box(Modifier.size(7.dp).clip(CircleShape).background(rgbColor(e.colorRgb)))
                    Text(
                        "${e.label}: ${Percent.round(e.usedPercent)}%",
                        color = CursorText,
                        fontSize = 11.sp,
                        fontFamily = FontFamily.Monospace
                    )
                }
            }
        }
    }
}

@Composable
private fun CompactPill(label: String, selected: Boolean, onClick: () -> Unit) {
    Text(
        text = label,
        color = if (selected) CursorText else CursorMuted,
        fontSize = 11.5.sp,
        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
        modifier = Modifier
            .clip(RoundedCornerShape(7.dp))
            .background(if (selected) primaryContainerDark else Color.Transparent)
            .border(1.dp, if (selected) Color.Transparent else CursorOutline, RoundedCornerShape(7.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 8.dp, vertical = 4.dp)
    )
}

@Composable
private fun UsageLineChart(
    series: List<UsageHistorySeries>,
    startMs: Long,
    endMs: Long,
    range: UsageHistoryRange,
    readout: UsageHistoryReadout?,
    onScrub: (Long) -> Unit,
    modifier: Modifier = Modifier
) {
    val yMax = remember(series) { UsageHistory.yAxisMax(series) }
    val spanMs = (endMs - startMs).coerceAtLeast(1L)
    val leftAxisWidth = 34.dp
    val bottomAxisHeight = 20.dp

    Column(
        modifier = modifier
            .clip(RoundedCornerShape(12.dp))
            .background(CursorChrome)
            .border(1.dp, CursorOutline, RoundedCornerShape(12.dp))
            .padding(top = 10.dp, end = 10.dp, bottom = 6.dp, start = 6.dp)
    ) {
        Row(modifier = Modifier.weight(1f).fillMaxWidth()) {
            // Y-axis labels
            Column(
                modifier = Modifier.width(leftAxisWidth).fillMaxSize(),
                verticalArrangement = Arrangement.SpaceBetween,
                horizontalAlignment = Alignment.End
            ) {
                val ticks = listOf(1.0, 0.75, 0.5, 0.25, 0.0)
                ticks.forEach { frac ->
                    Text(
                        text = "${Percent.round(yMax * frac)}%",
                        color = CursorMuted,
                        fontSize = 9.5.sp,
                        fontFamily = FontFamily.Monospace,
                        modifier = Modifier.padding(end = 5.dp)
                    )
                }
            }

            // Plot canvas
            Box(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxSize()
                    .pointerInput(startMs, endMs) {
                        detectTapGestures { offset ->
                            val frac = (offset.x / size.width.coerceAtLeast(1)).coerceIn(0f, 1f)
                            onScrub(startMs + (spanMs * frac).toLong())
                        }
                    }
                    .pointerInput(startMs, endMs) {
                        detectHorizontalDragGestures { change, _ ->
                            val frac = (change.position.x / size.width.coerceAtLeast(1)).coerceIn(0f, 1f)
                            onScrub(startMs + (spanMs * frac).toLong())
                        }
                    }
            ) {
                Canvas(modifier = Modifier.fillMaxSize()) {
                    val w = size.width
                    val h = size.height
                    if (w <= 2f || h <= 2f) return@Canvas

                    fun xFor(ts: Long): Float =
                        (((ts - startMs).toDouble() / spanMs.toDouble()).coerceIn(0.0, 1.0) * w).toFloat()

                    fun yFor(used: Double): Float =
                        (h - ((used / yMax).coerceIn(0.0, 1.0) * h)).toFloat()

                    // Horizontal gridlines
                    val gridColor = CursorOutline.copy(alpha = 0.75f)
                    for (i in 0..4) {
                        val y = h * i / 4f
                        drawLine(gridColor, Offset(0f, y), Offset(w, y), strokeWidth = 1f)
                    }
                    // Vertical gridlines (4 divisions)
                    val vGridColor = CursorOutline.copy(alpha = 0.4f)
                    for (i in 1..3) {
                        val x = w * i / 4f
                        drawLine(vGridColor, Offset(x, 0f), Offset(x, h), strokeWidth = 1f)
                    }

                    val strokePx = 2.2.dp.toPx()
                    val dotRadius = 3.2.dp.toPx()
                    val resetDash = PathEffect.dashPathEffect(floatArrayOf(5f, 5f))

                    // Draw each series
                    for (s in series) {
                        val color = rgbColor(s.colorRgb)
                        val pts = s.points
                        if (pts.isEmpty()) continue
                        if (pts.size == 1) {
                            val p = pts[0]
                            drawCircle(color, radius = dotRadius, center = Offset(xFor(p.timestampMs), yFor(p.usedPercent)))
                            continue
                        }
                        val path = Path()
                        var inSegment = false
                        var prev: UsageHistoryPoint? = null
                        for (p in pts) {
                            val x = xFor(p.timestampMs)
                            val y = yFor(p.usedPercent)
                            if (prev == null) {
                                path.moveTo(x, y)
                                inSegment = true
                            } else {
                                val dt = p.timestampMs - prev.timestampMs
                                if (dt > range.gapBreakMs) {
                                    // Flush segment before gap and start new segment
                                    drawPath(
                                        path = path,
                                        color = color,
                                        style = Stroke(width = strokePx, cap = StrokeCap.Round, join = StrokeJoin.Round)
                                    )
                                    path.reset()
                                    path.moveTo(x, y)
                                    inSegment = true
                                } else if (UsageHistory.isResetDrop(prev, p)) {
                                    // Draw faint dashed drop on quota reset so sawtooth resets stand out cleanly
                                    drawPath(
                                        path = path,
                                        color = color,
                                        style = Stroke(width = strokePx, cap = StrokeCap.Round, join = StrokeJoin.Round)
                                    )
                                    drawLine(
                                        color = color.copy(alpha = 0.45f),
                                        start = Offset(xFor(prev.timestampMs), yFor(prev.usedPercent)),
                                        end = Offset(x, y),
                                        strokeWidth = 1.4.dp.toPx(),
                                        pathEffect = resetDash
                                    )
                                    path.reset()
                                    path.moveTo(x, y)
                                    inSegment = true
                                } else {
                                    path.lineTo(x, y)
                                }
                            }
                            prev = p
                        }
                        if (inSegment) {
                            drawPath(
                                path = path,
                                color = color,
                                style = Stroke(width = strokePx, cap = StrokeCap.Round, join = StrokeJoin.Round)
                            )
                        }
                        // Endpoint dot on latest sample
                        val last = pts.last()
                        drawCircle(color, radius = dotRadius, center = Offset(xFor(last.timestampMs), yFor(last.usedPercent)))
                    }

                    // Crosshair & matched dots when scrubbing
                    if (readout != null) {
                        val cx = xFor(readout.timestampMs)
                        drawLine(
                            color = CursorText.copy(alpha = 0.55f),
                            start = Offset(cx, 0f),
                            end = Offset(cx, h),
                            strokeWidth = 1.dp.toPx(),
                            pathEffect = PathEffect.dashPathEffect(floatArrayOf(6f, 4f))
                        )
                        for (e in readout.entries) {
                            val ex = xFor(e.timestampMs)
                            val ey = yFor(e.usedPercent)
                            drawCircle(CursorChrome, radius = 5.dp.toPx(), center = Offset(ex, ey))
                            drawCircle(rgbColor(e.colorRgb), radius = 3.8.dp.toPx(), center = Offset(ex, ey))
                        }
                    }
                }
            }
        }

        // X-axis time labels
        Spacer(Modifier.height(4.dp))
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .height(bottomAxisHeight)
                .padding(start = leftAxisWidth),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            val tickFracs = listOf(0.0, 0.25, 0.5, 0.75, 1.0)
            tickFracs.forEach { frac ->
                val ts = startMs + (spanMs * frac).toLong()
                Text(
                    text = formatAxisTime(ts, range),
                    color = CursorMuted,
                    fontSize = 9.5.sp,
                    fontFamily = FontFamily.Monospace
                )
            }
        }
    }
}

private fun formatAxisTime(epochMs: Long, range: UsageHistoryRange): String {
    val zoned = Instant.ofEpochMilli(epochMs).atZone(NyTime.zone)
    return when (range) {
        UsageHistoryRange.HOURS_6 -> if (zoned.minute == 0) zoned.format(fmtHourShort) else zoned.format(fmtHourMin)
        UsageHistoryRange.HOURS_24 -> zoned.format(fmtHourShort)
        UsageHistoryRange.DAYS_7, UsageHistoryRange.DAYS_30 -> zoned.format(fmtMonthDayShort)
    }
}
