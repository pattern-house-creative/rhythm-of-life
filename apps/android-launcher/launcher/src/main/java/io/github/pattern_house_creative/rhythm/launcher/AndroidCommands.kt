package io.github.pattern_house_creative.rhythm.launcher

import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.LauncherApps
import android.content.pm.ShortcutInfo
import android.media.session.MediaController
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

internal fun queryShortcuts(context: Context, app: LaunchApp? = null): List<ShortcutInfo> {
    val launcher = context.getSystemService(LauncherApps::class.java)
    if (!launcher.hasShortcutHostPermission()) return emptyList()
    val query = LauncherApps.ShortcutQuery().setQueryFlags(LauncherApps.ShortcutQuery.FLAG_MATCH_DYNAMIC or
        LauncherApps.ShortcutQuery.FLAG_MATCH_PINNED or LauncherApps.ShortcutQuery.FLAG_MATCH_MANIFEST)
    if (app != null) query.setPackage(app.component.packageName)
    return (app?.let { listOf(it.profile) } ?: launcher.profiles).flatMap { user ->
        runCatching { launcher.getShortcuts(query, user).orEmpty().filter { it.isEnabled && (app == null ||
            it.activity == null || it.activity == app.component) } }.getOrDefault(emptyList())
    }.sortedWith(compareBy({ it.rank }, { it.shortLabel.toString() }))
}
internal fun startShortcut(context: Context, shortcut: ShortcutInfo): Boolean = runCatching {
    context.getSystemService(LauncherApps::class.java).startShortcut(shortcut, null, null)
}.isSuccess

internal val settingsCommands = linkedMapOf(
    "Wi-Fi settings" to Settings.ACTION_WIFI_SETTINGS, "Bluetooth settings" to Settings.ACTION_BLUETOOTH_SETTINGS,
    "Display settings" to Settings.ACTION_DISPLAY_SETTINGS, "Sound settings" to Settings.ACTION_SOUND_SETTINGS,
    "Accessibility settings" to Settings.ACTION_ACCESSIBILITY_SETTINGS, "Home app settings" to Settings.ACTION_HOME_SETTINGS,
)
internal fun openSetting(context: Context, action: String) = runCatching { context.startActivity(Intent(action)) }.isSuccess

@Composable internal fun AppActions(app: LaunchApp, indicators: Boolean, notice: Notice?, message: (String) -> Unit, close: () -> Unit) {
    val context = LocalContext.current
    var shortcuts by remember(app.tile.target) { mutableStateOf<List<ShortcutInfo>?>(null) }
    LaunchedEffect(app.tile.target) {
        shortcuts = withContext(Dispatchers.IO) { queryShortcuts(context, app) }
    }
    shortcuts?.let { rows ->
        if (rows.isEmpty()) Text("No Android shortcuts available", color = Ui.soft, fontSize = Ui.textSmall)
        rows.forEach { shortcut -> TextButton(onClick = {
            if (startShortcut(context, shortcut)) close() else message("Shortcut unavailable")
        }) { Text(shortcut.shortLabel?.toString() ?: app.title) } }
    }
    if (indicators && LauncherNotifications.allowed(context)) {
        notice?.preview?.let { Text(it, color = Ui.soft) }
        val playback = rememberPlaying(app)
        if (playback) TextButton(onClick = {
            if (!runCatching { LauncherNotifications.pause(context, AppInstance(app.component.packageName, app.profile)) }.getOrDefault(false))
                message("Playback is no longer available")
        }) { Text("Pause playback") }
    }
}
@Composable private fun rememberPlaying(app: LaunchApp): Boolean {
    val context = LocalContext.current
    var playing by remember(app.tile.target) { mutableStateOf(false) }
    DisposableEffect(app.tile.target) {
        val manager = context.getSystemService(MediaSessionManager::class.java)
        val component = ComponentName(context, LauncherListener::class.java)
        val handler = Handler(Looper.getMainLooper())
        var controllers = emptyList<MediaController>()
        fun read() { playing = app.profile == android.os.Process.myUserHandle() && controllers.any {
            val state = it.playbackState
            state?.state == PlaybackState.STATE_PLAYING && state.actions and (PlaybackState.ACTION_PAUSE or PlaybackState.ACTION_PLAY_PAUSE) != 0L
        } }
        val callback = object : MediaController.Callback() {
            override fun onPlaybackStateChanged(state: PlaybackState?) = read()
            override fun onSessionDestroyed() = read()
        }
        fun set(items: List<MediaController>) {
            controllers.forEach { it.unregisterCallback(callback) }
            controllers = items.filter { it.packageName == app.component.packageName }
            controllers.forEach { it.registerCallback(callback, handler) }
            read()
        }
        val listener = MediaSessionManager.OnActiveSessionsChangedListener { set(it.orEmpty()) }
        runCatching { manager.addOnActiveSessionsChangedListener(listener, component, handler); set(manager.getActiveSessions(component)) }
        onDispose { manager.removeOnActiveSessionsChangedListener(listener); controllers.forEach { it.unregisterCallback(callback) } }
    }
    return playing
}
