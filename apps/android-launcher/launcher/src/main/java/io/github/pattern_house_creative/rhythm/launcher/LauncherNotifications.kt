package io.github.pattern_house_creative.rhythm.launcher

import android.app.KeyguardManager
import android.app.Notification
import android.content.ComponentName
import android.content.Context
import android.media.session.MediaSessionManager
import android.media.session.PlaybackState
import android.os.UserHandle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import kotlinx.coroutines.flow.MutableStateFlow

internal data class AppInstance(val pkg: String, val user: UserHandle)
internal data class Notice(val count: Int, val preview: String?)
internal object LauncherNotifications {
    val notices = MutableStateFlow<Map<AppInstance, Notice>>(emptyMap())
    @Volatile var listener: LauncherListener? = null
    fun refresh() { listener?.refresh() ?: run { notices.value = emptyMap() } }
    fun allowed(context: Context): Boolean = context.getSystemService(android.app.NotificationManager::class.java)
        .isNotificationListenerAccessGranted(ComponentName(context, LauncherListener::class.java))
    fun pause(context: Context, instance: AppInstance): Boolean {
        if (!allowed(context) || context.getSystemService(KeyguardManager::class.java).isDeviceLocked ||
            instance.user != android.os.Process.myUserHandle()) return false
        val sessions = context.getSystemService(MediaSessionManager::class.java)
            .getActiveSessions(ComponentName(context, LauncherListener::class.java))
        val controller = sessions.firstOrNull { it.packageName == instance.pkg && it.playbackState?.state == PlaybackState.STATE_PLAYING &&
            (it.playbackState!!.actions and (PlaybackState.ACTION_PAUSE or PlaybackState.ACTION_PLAY_PAUSE)) != 0L } ?: return false
        controller.transportControls.pause()
        return true
    }
}
class LauncherListener : NotificationListenerService() {
    private val lockEvents = object : android.content.BroadcastReceiver() {
        override fun onReceive(context: Context, intent: android.content.Intent) {
            if (intent.action == android.content.Intent.ACTION_SCREEN_OFF) LauncherNotifications.notices.value = emptyMap()
            else refresh()
        }
    }
    override fun onCreate() {
        super.onCreate()
        val filter = android.content.IntentFilter(android.content.Intent.ACTION_SCREEN_OFF).apply {
            addAction(android.content.Intent.ACTION_USER_PRESENT)
        }
        registerReceiver(lockEvents, filter)
    }
    override fun onListenerConnected() { LauncherNotifications.listener = this; refresh() }
    override fun onListenerDisconnected() { clear() }
    override fun onDestroy() { unregisterReceiver(lockEvents); clear(); super.onDestroy() }
    override fun onNotificationPosted(sbn: StatusBarNotification?) { refresh() }
    override fun onNotificationRemoved(sbn: StatusBarNotification?) { refresh() }
    private fun clear() {
        if (LauncherNotifications.listener === this) LauncherNotifications.listener = null
        LauncherNotifications.notices.value = emptyMap()
    }
    internal fun refresh() {
        val visible = LauncherStore(this)
        LauncherNotifications.notices.value = if (!visible.indicators || !LauncherNotifications.allowed(this) ||
            getSystemService(KeyguardManager::class.java).isDeviceLocked) emptyMap()
        else runCatching {
            activeNotifications.orEmpty().filter { row -> !row.isGroup || (row.notification.flags and Notification.FLAG_GROUP_SUMMARY) == 0 }
                .groupBy { AppInstance(it.packageName, it.user) }.mapValues { (_, rows) ->
                    val newest = rows.maxByOrNull { it.postTime }
                    val preview = newest?.takeIf { visible.previewText && it.user == android.os.Process.myUserHandle() &&
                        it.notification.visibility != Notification.VISIBILITY_SECRET }?.notification?.extras
                        ?.getCharSequence(Notification.EXTRA_TITLE)?.toString()?.take(100)
                    Notice(rows.size, preview)
                }
        }.getOrDefault(emptyMap())
    }
}
