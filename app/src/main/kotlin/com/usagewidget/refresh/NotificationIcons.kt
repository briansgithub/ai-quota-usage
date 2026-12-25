package com.usagewidget.refresh

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import androidx.annotation.DrawableRes
import androidx.core.content.ContextCompat
import androidx.core.graphics.drawable.DrawableCompat
import com.usagewidget.R
import com.usagewidget.domain.SoftwareSectionId
import com.usagewidget.widget.WidgetStatusIcon

/**
 * Notification branding. The small icon (status bar) is always the Usage Widget gauge, so
 * the app is recognisable there; the large icon (shown inside the notification beside its
 * text, where Android 16+ draws the app icon on the left) is the service's logo in its
 * colour on a white disc. [forSection] is the monochrome logo used to draw it.
 */
object NotificationIcons {
    @DrawableRes
    val STATUS_BAR: Int = R.drawable.ic_notify_usage

    @DrawableRes
    fun forSection(section: SoftwareSectionId): Int = when (section) {
        SoftwareSectionId.CURSOR -> R.drawable.ic_notify_cursor
        SoftwareSectionId.GROK_BOT -> R.drawable.ic_notify_grok
        SoftwareSectionId.CODEX -> R.drawable.ic_notify_openai
        SoftwareSectionId.CLAUDE -> R.drawable.ic_notify_claude
        SoftwareSectionId.GEMINI -> R.drawable.ic_notify_antigravity
        SoftwareSectionId.GEMINI_WEB -> R.drawable.ic_notify_gemini
        SoftwareSectionId.ALLMODELS -> R.drawable.ic_notify_allmodels
    }

    /** Normalized full-color brand logo PNG sized for dark widget surfaces. */
    @DrawableRes
    fun brandDrawable(section: SoftwareSectionId): Int = when (section) {
        SoftwareSectionId.CURSOR -> R.drawable.brand_cursor
        SoftwareSectionId.GROK_BOT -> R.drawable.brand_grok
        SoftwareSectionId.CODEX -> R.drawable.brand_openai
        SoftwareSectionId.CLAUDE -> R.drawable.brand_claude
        SoftwareSectionId.GEMINI -> R.drawable.brand_antigravity
        SoftwareSectionId.GEMINI_WEB -> R.drawable.brand_gemini
        SoftwareSectionId.ALLMODELS -> R.drawable.brand_allmodels
    }

    /** Normalized full-color emoji status icon PNG (stopwatch, calendar). */
    @DrawableRes
    internal fun statusDrawable(icon: WidgetStatusIcon): Int? = when (icon) {
        WidgetStatusIcon.NONE -> null
        WidgetStatusIcon.FIVE_HOUR -> R.drawable.icon_stopwatch
        WidgetStatusIcon.LONG_CALENDAR -> R.drawable.icon_calendar
    }

    /** Normalized full-color icon for 3rd-party / other model pools. */
    @DrawableRes
    val OTHER_MODELS_ICON: Int = R.drawable.icon_other

    private fun brandColor(section: SoftwareSectionId): Int = when (section) {
        SoftwareSectionId.GEMINI, SoftwareSectionId.GEMINI_WEB -> Color.parseColor("#4285F4")
        SoftwareSectionId.ALLMODELS -> Color.parseColor("#60A5FA")
        SoftwareSectionId.CLAUDE -> Color.parseColor("#D97757")
        SoftwareSectionId.CODEX, SoftwareSectionId.CURSOR, SoftwareSectionId.GROK_BOT -> Color.BLACK
    }

    /** Never throws: a broken drawable means no large icon, not a lost notification. */
    fun largeIcon(context: Context, section: SoftwareSectionId, sizePx: Int = 192): Bitmap? =
        runCatching { drawLargeIcon(context, section, sizePx) }.getOrNull()

    private fun drawLargeIcon(context: Context, section: SoftwareSectionId, sizePx: Int): Bitmap? {
        val drawable = ContextCompat.getDrawable(context, forSection(section))?.mutate() ?: return null
        DrawableCompat.setTint(drawable, brandColor(section))
        val bitmap = Bitmap.createBitmap(sizePx, sizePx, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        val disc = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.WHITE }
        canvas.drawCircle(sizePx / 2f, sizePx / 2f, sizePx / 2f, disc)
        val inset = (sizePx * 0.2f).toInt()
        drawable.setBounds(inset, inset, sizePx - inset, sizePx - inset)
        drawable.draw(canvas)
        return bitmap
    }

    fun groupKey(section: SoftwareSectionId): String = "usage:${section.wireName}"

    fun summaryId(section: SoftwareSectionId): Int = 7000 + section.ordinal
}
