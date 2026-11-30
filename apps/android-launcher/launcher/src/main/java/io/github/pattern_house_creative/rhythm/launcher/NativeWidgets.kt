package io.github.pattern_house_creative.rhythm.launcher

import android.app.Activity
import android.appwidget.*
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.util.SizeF
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.Image
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.unit.dp
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.viewinterop.AndroidView
import kotlin.math.ceil

internal const val WIDGET_CONFIG = 7201
internal val LocalWidgetHost = staticCompositionLocalOf<AppWidgetHost?> { null }

internal data class WidgetSpan(val cols: IntRange, val rows: IntRange, val width: Int, val height: Int)
internal fun widgetSpan(info: AppWidgetProviderInfo, cellWidth: Float, rowHeight: Float, pageRows: Int): WidgetSpan? {
    if (cellWidth <= 0 || rowHeight <= 0 || pageRows <= 0) return null
    fun span(px: Int, step: Float) = ceil(px / step).toInt().coerceAtLeast(1)
    fun axis(min: Int, resizeMin: Int, max: Int, step: Float, limit: Int, resizable: Boolean): IntRange {
        val minimum = span(if (resizable && resizeMin > 0) minOf(min, resizeMin) else min, step)
        val maximum = if (!resizable) minimum else if (max > 0) (max / step).toInt().coerceIn(1, limit) else limit
        return minimum..minOf(limit, maximum)
    }
    val w = axis(info.minWidth, info.minResizeWidth, if (Build.VERSION.SDK_INT >= 31) info.maxResizeWidth else 0,
        cellWidth, 4, info.resizeMode and AppWidgetProviderInfo.RESIZE_HORIZONTAL != 0)
    val h = axis(info.minHeight, info.minResizeHeight, if (Build.VERSION.SDK_INT >= 31) info.maxResizeHeight else 0,
        rowHeight, minOf(6, pageRows), info.resizeMode and AppWidgetProviderInfo.RESIZE_VERTICAL != 0)
    if (w.isEmpty() || h.isEmpty()) return null
    return WidgetSpan(w, h, span(info.minWidth, cellWidth).coerceIn(w), span(info.minHeight, rowHeight).coerceIn(h))
}

@Composable internal fun rememberWidgetPicker(
    activity: MainActivity, host: AppWidgetHost, add: (Int, AppWidgetProviderInfo) -> Boolean,
    message: (String) -> Unit,
): (AppWidgetProviderInfo) -> Unit {
    val manager = AppWidgetManager.getInstance(activity)
    var pending by rememberSaveable { mutableIntStateOf(AppWidgetManager.INVALID_APPWIDGET_ID) }
    val currentAdd by rememberUpdatedState(add)
    fun discard() {
        if (pending != AppWidgetManager.INVALID_APPWIDGET_ID) host.deleteAppWidgetId(pending)
        pending = AppWidgetManager.INVALID_APPWIDGET_ID
    }
    fun finish() {
        val info = manager.getAppWidgetInfo(pending)
        if (info != null && currentAdd(pending, info)) pending = AppWidgetManager.INVALID_APPWIDGET_ID
        else { discard(); message("This widget does not fit the available Home grid") }
    }
    fun configure() {
        val info = manager.getAppWidgetInfo(pending)
        if (info == null) { discard(); message("Widget provider unavailable"); return }
        if (info.configure == null) finish() else try {
            host.startAppWidgetConfigureActivityForResult(activity, pending, 0, WIDGET_CONFIG, null)
        } catch (_: RuntimeException) { discard(); message("Widget configuration unavailable") }
    }
    LaunchedEffect(activity.widgetResult) {
        activity.widgetResult?.let { result ->
            activity.widgetResult = null
            if (pending != AppWidgetManager.INVALID_APPWIDGET_ID) {
                if (result == Activity.RESULT_OK) finish() else discard()
            }
        }
    }
    val request = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        if (pending != AppWidgetManager.INVALID_APPWIDGET_ID) {
            if (result.resultCode == Activity.RESULT_OK) configure() else discard()
        }
    }
    return { provider ->
        discard()
        try {
            pending = host.allocateAppWidgetId()
            if (manager.bindAppWidgetIdIfAllowed(pending, provider.profile, provider.provider, null)) configure()
            else request.launch(Intent(AppWidgetManager.ACTION_APPWIDGET_BIND).putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, pending)
                .putExtra(AppWidgetManager.EXTRA_APPWIDGET_PROVIDER, provider.provider)
                .putExtra(AppWidgetManager.EXTRA_APPWIDGET_PROVIDER_PROFILE, provider.profile))
        } catch (_: RuntimeException) { discard(); message("Android could not add this widget") }
    }
}

private data class WidgetChoice(val info: AppWidgetProviderInfo, val app: String, val label: String)

@Composable internal fun WidgetProviders(query: String, span: (AppWidgetProviderInfo) -> WidgetSpan?,
    choose: (AppWidgetProviderInfo) -> Unit) {
    val context = LocalContext.current
    val apps = remember {
        val manager = AppWidgetManager.getInstance(context)
        context.getSystemService(android.os.UserManager::class.java).userProfiles.flatMap { user ->
            runCatching { manager.getInstalledProvidersForProfile(user) }.getOrDefault(emptyList())
        }.map { info ->
            val pm = context.packageManager
            val app = runCatching { context.getSystemService(android.content.pm.LauncherApps::class.java)
                .getApplicationInfo(info.provider.packageName, 0, info.profile).loadLabel(pm) }.getOrDefault(info.provider.packageName)
            WidgetChoice(info, pm.getUserBadgedLabel(app, info.profile).toString(), info.loadLabel(pm).toString())
        }.sortedWith(compareBy({ it.app.lowercase() }, { it.label.lowercase() }))
    }
    val groups = remember(apps, query) {
        apps.filter { it.app.contains(query.trim(), true) || it.label.contains(query.trim(), true) }
            .groupBy { it.info.profile to it.info.provider.packageName }
    }
    if (groups.isEmpty()) Text(if (query.isBlank()) "No widgets available" else "No matching widgets", color = Ui.soft)
    LazyColumn(Modifier.heightIn(max = 360.dp).testTag("widget-choices")) {
        groups.values.forEach { group ->
            item { Text(group.first().app, Modifier.padding(vertical = Ui.space2), fontFamily = ObservatoryTitle,
                fontWeight = TitleWeight, color = Ui.ink) }
            items(group, key = { it.info.profile.toString() + it.info.provider.flattenToString() }) { choice ->
                val size = span(choice.info)
                TextButton(enabled = size != null, onClick = { choose(choice.info) }, modifier = Modifier.fillMaxWidth()
                    .testTag("widget-choice:" + choice.info.profile + ":" + choice.info.provider.flattenToString())) {
                    if (choice.info.previewImage != 0) {
                        val bitmap = remember(choice.info) { runCatching {
                            choice.info.loadPreviewImage(context, 0)?.let { drawable ->
                                android.graphics.Bitmap.createBitmap(96, 64, android.graphics.Bitmap.Config.ARGB_8888).also {
                                    val scale = minOf(96f / drawable.intrinsicWidth.coerceAtLeast(1), 64f / drawable.intrinsicHeight.coerceAtLeast(1))
                                    drawable.setBounds(0, 0, (drawable.intrinsicWidth * scale).toInt(), (drawable.intrinsicHeight * scale).toInt())
                                    drawable.draw(android.graphics.Canvas(it))
                                }
                            }
                        }.getOrNull() }
                        if (bitmap != null) Image(bitmap.asImageBitmap(), null, Modifier.size(48.dp, 32.dp))
                    }
                    Column(Modifier.weight(1f).padding(horizontal = Ui.space2)) {
                        Text(choice.label, color = Ui.ink)
                        Text(size?.let { "${it.width} × ${it.height}" } ?: "Too large for this grid", color = Ui.soft, fontSize = Ui.textMeta)
                    }
                }
            }
        }
    }
}

@Composable internal fun WidgetContent(tile: Tile, modifier: Modifier, edit: () -> Unit) {
    val context = LocalContext.current
    val host = LocalWidgetHost.current
    val id = tile.target.toIntOrNull()
    val info = id?.let { AppWidgetManager.getInstance(context).getAppWidgetInfo(it) }
    if (id == null || info == null || host == null) {
        TextButton(onClick = edit, modifier = modifier) { Text(tile.label + " · reconnect widget") }
    } else key(id, host) {
        AndroidView(factory = { host.createView(it, id, info).apply {
            addOnLayoutChangeListener { _, left, top, right, bottom, _, _, _, _ ->
                val density = resources.displayMetrics.density
                val width = (right - left) / density
                val height = (bottom - top) / density
                if (width > 0 && height > 0) {
                    // Both platform overloads deduct the provider's default host padding exactly once.
                    if (Build.VERSION.SDK_INT >= 31) updateAppWidgetSize(Bundle(), listOf(SizeF(width, height)))
                    else @Suppress("DEPRECATION") updateAppWidgetSize(null, width.toInt(), height.toInt(), width.toInt(), height.toInt())
                }
            }
        } }, modifier = modifier)
    }
}
