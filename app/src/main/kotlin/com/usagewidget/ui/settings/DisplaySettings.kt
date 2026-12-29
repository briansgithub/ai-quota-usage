package com.usagewidget.ui.settings

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.width
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.FilterAlt
import androidx.compose.material.icons.outlined.FilterAltOff
import androidx.compose.material.icons.outlined.KeyboardArrowDown
import androidx.compose.material.icons.outlined.KeyboardArrowUp
import androidx.compose.material.icons.outlined.NotificationsActive
import androidx.compose.material.icons.outlined.NotificationsOff
import androidx.compose.material.icons.outlined.Visibility
import androidx.compose.material.icons.outlined.VisibilityOff
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.minimumInteractiveComponentSize
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.usagewidget.domain.DisplayPreferences
import com.usagewidget.domain.MeterIds
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.domain.WidgetBars
import com.usagewidget.refresh.NotificationIcons
import com.usagewidget.ui.theme.CursorBar
import com.usagewidget.ui.theme.CursorMuted
import com.usagewidget.ui.theme.CursorOutline
import com.usagewidget.ui.theme.CursorText
import com.usagewidget.ui.theme.primaryContainerDark

@Composable
fun DisplaySettings(
    display: DisplayPreferences,
    onShowCursorOnDemand: (Boolean) -> Unit,
    onShowGrokOnDemand: (Boolean) -> Unit,
    onOnlyUsageRemaining: (Boolean) -> Unit,
    onKeepResetTimes: (Boolean) -> Unit,
    onGroupByLimit: (Boolean) -> Unit,
    onShortLimitsFirst: (Boolean) -> Unit,
    excludeOvernightHours: Boolean,
    onExcludeOvernightHours: (Boolean) -> Unit,
    onWidgetBar: (meterId: String, visible: Boolean) -> Unit,
    onMoveWidgetSection: (section: SoftwareSectionId, delta: Int) -> Unit,
    mutedAlertSections: Set<SoftwareSectionId> = emptySet(),
    onSectionAlerts: (section: SoftwareSectionId, enabled: Boolean) -> Unit = { _, _ -> },
    modifier: Modifier = Modifier
) {
    Column(modifier, verticalArrangement = Arrangement.spacedBy(16.dp)) {
        SettingsGroup(
            title = "On-demand spend",
            hint = "Show spending caps in the preview and on the home-screen widget."
        ) {
            ChipRow {
                ToggleChip("Cursor", display.showCursorOnDemand, onShowCursorOnDemand)
                ToggleChip("Grok Bot", display.showGrokOnDemand, onShowGrokOnDemand)
            }
        }
        SettingsGroup(
            title = "Usage left",
            hint = "Hide spent weekly or monthly quotas, their 5-hour bars, and used-up spending caps. Keep reset times shows when those quotas return."
        ) {
            ChipRow {
                ToggleChip(
                    label = "Only models with usage remaining",
                    selected = display.onlyUsageRemaining,
                    onChange = onOnlyUsageRemaining,
                    onIcon = Icons.Outlined.FilterAlt,
                    offIcon = Icons.Outlined.FilterAltOff
                )
                ToggleChip(
                    label = "Keep reset times",
                    selected = display.onlyUsageRemaining && display.keepResetTimes,
                    enabled = display.onlyUsageRemaining,
                    onChange = onKeepResetTimes
                )
            }
        }
        SettingsGroup(
            title = "Widget layout",
            hint = "Group bars by limit length, each group ordered from furthest behind to furthest ahead of even pace. Long limits come first unless 5-hr limits first is on."
        ) {
            ChipRow {
                ToggleChip("Group by limit length", display.groupByLimit, onGroupByLimit)
                ToggleChip(
                    label = "5-hr limits first",
                    selected = display.groupByLimit && display.shortLimitsFirst,
                    enabled = display.groupByLimit,
                    onChange = onShortLimitsFirst
                )
            }
        }
        SettingsGroup(
            title = "Pacing",
            hint = "Treat 1 AM to 10 AM as unusable. Long-limit even-pace markers and slack count only the hours you can use, so slack is shorter and their pace markers hold still overnight; 5-hour windows stay on wall clock."
        ) {
            ChipRow {
                ToggleChip("Skip 1–10 AM", excludeOvernightHours, onExcludeOvernightHours)
            }
        }
        SettingsGroup(
            title = "Widget bars",
            hint = "Tap a bar to show or hide it on the home-screen widget. Use the bell to toggle alerts and arrows to reorder software."
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                // On-demand hidden everywhere wins; its widget chip is shown off and disabled.
                val forcedOff = buildSet {
                    if (!display.showCursorOnDemand) add("cursor.on_demand")
                    if (!display.showGrokOnDemand) add(MeterIds.GROK_ON_DEMAND)
                }
                val bySection = WidgetBars.catalog.groupBy { it.section }
                val orderedSections = WidgetBars.normalizeSectionOrder(display.widgetSectionOrder)
                    .filter { it in bySection }
                orderedSections.forEachIndexed { index, section ->
                    val options = bySection.getValue(section)
                    val allHidden = options.all { it.meterId in display.hiddenWidgetBars || it.meterId in forcedOff }
                    Column {
                        ServiceHeader(
                            section = section,
                            allHidden = allHidden,
                            alertsEnabled = section !in mutedAlertSections,
                            onToggleAlerts = { onSectionAlerts(section, section in mutedAlertSections) },
                            canMoveUp = index > 0,
                            canMoveDown = index < orderedSections.lastIndex,
                            onMoveUp = { onMoveWidgetSection(section, -1) },
                            onMoveDown = { onMoveWidgetSection(section, 1) }
                        )
                        ChipRow {
                            options.forEach { option ->
                                val forced = option.meterId in forcedOff
                                ToggleChip(
                                    label = option.label,
                                    selected = !forced && option.meterId !in display.hiddenWidgetBars,
                                    enabled = !forced,
                                    onChange = { onWidgetBar(option.meterId, it) }
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun SettingsGroup(title: String, hint: String, content: @Composable () -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(
                title.uppercase(),
                color = CursorBar,
                style = MaterialTheme.typography.labelMedium,
                fontWeight = FontWeight.SemiBold,
                letterSpacing = 0.8.sp
            )
            Text(hint, color = CursorMuted, style = MaterialTheme.typography.bodySmall)
        }
        content()
    }
}

@Composable
private fun ServiceHeader(
    section: SoftwareSectionId,
    allHidden: Boolean,
    alertsEnabled: Boolean,
    onToggleAlerts: () -> Unit,
    canMoveUp: Boolean,
    canMoveDown: Boolean,
    onMoveUp: () -> Unit,
    onMoveDown: () -> Unit
) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Image(
            painter = painterResource(NotificationIcons.brandDrawable(section)),
            contentDescription = null,
            modifier = Modifier.size(18.dp).alpha(if (allHidden) 0.45f else 1f)
        )
        Spacer(Modifier.width(8.dp))
        Text(
            section.title,
            color = if (allHidden) CursorMuted else CursorText,
            style = MaterialTheme.typography.titleSmall,
            modifier = Modifier.weight(1f)
        )
        if (allHidden) {
            Text(
                "Hidden",
                color = CursorMuted,
                style = MaterialTheme.typography.labelSmall,
                modifier = Modifier.padding(end = 4.dp)
            )
        }
        IconButton(
            onClick = onToggleAlerts,
            modifier = Modifier.size(32.dp)
        ) {
            Icon(
                imageVector = if (alertsEnabled) Icons.Outlined.NotificationsActive else Icons.Outlined.NotificationsOff,
                contentDescription = if (alertsEnabled) "Turn off ${section.title} alerts" else "Turn on ${section.title} alerts",
                tint = if (alertsEnabled) CursorBar else CursorMuted.copy(alpha = 0.55f),
                modifier = Modifier.size(18.dp)
            )
        }
        IconButton(
            onClick = onMoveUp,
            enabled = canMoveUp,
            modifier = Modifier.size(32.dp)
        ) {
            Icon(
                imageVector = Icons.Outlined.KeyboardArrowUp,
                contentDescription = "Move ${section.title} up",
                tint = if (canMoveUp) CursorText else CursorMuted.copy(alpha = 0.35f),
                modifier = Modifier.size(20.dp)
            )
        }
        IconButton(
            onClick = onMoveDown,
            enabled = canMoveDown,
            modifier = Modifier.size(32.dp)
        ) {
            Icon(
                imageVector = Icons.Outlined.KeyboardArrowDown,
                contentDescription = "Move ${section.title} down",
                tint = if (canMoveDown) CursorText else CursorMuted.copy(alpha = 0.35f),
                modifier = Modifier.size(20.dp)
            )
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ChipRow(content: @Composable () -> Unit) {
    FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) { content() }
}

/**
 * Show/hide pill: eye = shown, slashed eye = hidden (or [onIcon]/[offIcon]). Same width in both states so the
 * row never reflows when tapped; 48dp touch target via minimumInteractiveComponentSize.
 */
@Composable
private fun ToggleChip(
    label: String,
    selected: Boolean,
    onChange: (Boolean) -> Unit,
    enabled: Boolean = true,
    onIcon: ImageVector = Icons.Outlined.Visibility,
    offIcon: ImageVector = Icons.Outlined.VisibilityOff
) {
    val shape = RoundedCornerShape(8.dp)
    val content = when {
        !enabled -> CursorMuted.copy(alpha = 0.4f)
        selected -> CursorText
        else -> CursorMuted
    }
    Row(
        modifier = Modifier
            .minimumInteractiveComponentSize()
            .height(34.dp)
            .clip(shape)
            .background(if (selected) primaryContainerDark else Color.Transparent)
            .border(1.dp, if (selected) Color.Transparent else CursorOutline.copy(alpha = if (enabled) 1f else 0.5f), shape)
            .toggleable(value = selected, enabled = enabled, role = Role.Switch, onValueChange = onChange)
            .padding(horizontal = 9.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(5.dp)
    ) {
        Icon(
            imageVector = if (selected) onIcon else offIcon,
            contentDescription = null,
            tint = if (selected) CursorBar else content,
            modifier = Modifier.size(16.dp)
        )
        Text(label, color = content, style = MaterialTheme.typography.labelLarge, maxLines = 1)
    }
}
