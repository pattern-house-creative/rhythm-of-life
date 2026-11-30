package io.github.pattern_house_creative.rhythm.launcher

import android.app.role.RoleManager
import android.content.ComponentName
import android.content.Intent
import android.content.pm.LauncherApps
import android.content.pm.ShortcutInfo
import android.content.pm.ShortcutManager
import android.media.session.MediaSession
import android.media.session.PlaybackState
import android.os.ParcelFileDescriptor
import android.os.Process
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class AndroidActionsTest {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val context = instrumentation.targetContext
    private fun shell(command: String): String = ParcelFileDescriptor.AutoCloseInputStream(
        instrumentation.uiAutomation.executeShellCommand(command)).bufferedReader().use { it.readText() }.trim()
    @Before fun fixtureOnly() {
        assumeTrue(context.packageName.endsWith(".fixture") && android.os.Build.VERSION.SDK_INT >= 29 &&
            (android.os.Build.MODEL.contains("sdk") || android.os.Build.FINGERPRINT.contains("generic")))
    }
    private fun awaitValue(read: () -> Boolean) {
        val deadline = android.os.SystemClock.elapsedRealtime() + 25000
        while (!read() && android.os.SystemClock.elapsedRealtime() < deadline) Thread.sleep(100)
        assertTrue(read())
    }
    @Test fun workCopyRetainsItsOwnLaunchTargetAndShortcutUser() {
        val userId = InstrumentationRegistry.getArguments().getString("testWorkProfile")?.toIntOrNull()
        assumeTrue(userId != null)
        val uid = shell("pm list packages --user $userId -U " + context.packageName).lineSequence()
            .first { it.startsWith("package:" + context.packageName + " uid:") }.substringAfter(" uid:").toInt()
        val work = android.os.UserHandle.getUserHandleForUid(uid)
        val role = RoleManager.ROLE_HOME
        val previous = shell("cmd role get-role-holders --user 0 $role").lineSequence().filter(String::isNotBlank).toList()
        try {
            shell("cmd role add-role-holder --user 0 $role " + context.packageName)
            awaitValue { context.getSystemService(LauncherApps::class.java).hasShortcutHostPermission() }
            val apps = installed(context)
            // Install the companion debug build alongside this fixture for both Android users.
            val companion = context.packageName.removeSuffix(".fixture")
            val personal = requireNotNull(apps.find { it.profile == Process.myUserHandle() && it.component.packageName == companion }) {
                "Personal test app not available"
            }
            val copy = requireNotNull(apps.find { it.profile == work && it.component == personal.component }) {
                "Work test app not available"
            }
            assertNotEquals(personal.tile.key, copy.tile.key)
            val folder = HomeLayout(listOf(personal.tile, copy.tile)).group(copy.tile, personal.tile, "work-folder")
            assertEquals(listOf(personal.tile.target, copy.tile.target), folder.tiles.single().members)
            val shortcuts = queryShortcuts(context).filter { it.id == "fixture-garden-view" }
            assertTrue(shortcuts.any { it.userHandle == Process.myUserHandle() })
            val workShortcut = requireNotNull(shortcuts.find { it.userHandle == work }) { "Work profile shortcut not published" }
            assertTrue(startShortcut(context, workShortcut))
        } finally {
            if (context.packageName !in previous) shell("cmd role remove-role-holder --user 0 $role " + context.packageName)
            previous.forEach { shell("cmd role add-role-holder --user 0 $role $it") }
        }
    }
    @Test fun defaultHomeSeesAndOpensPublishedShortcut() {
        val userId = shell("am get-current-user").toInt()
        val role = RoleManager.ROLE_HOME
        val previous = shell("cmd role get-role-holders $role").lineSequence().filter(String::isNotBlank).toList()
        val publisher = context.getSystemService(ShortcutManager::class.java)
        val name = "fixture-garden"
        val component = ComponentName(context, MainActivity::class.java)
        val shortcut = ShortcutInfo.Builder(context, name).setActivity(component).setShortLabel("Garden search")
            .setIntent(Intent(Intent.ACTION_VIEW).setClassName(context, MainActivity::class.java.packageName + ".FixtureShortcutActivity")).build()
        try {
            shell("cmd role add-role-holder --user $userId $role " + context.packageName)
            awaitValue { context.getSystemService(LauncherApps::class.java).hasShortcutHostPermission() }
            assertTrue(publisher.addDynamicShortcuts(listOf(shortcut)))
            awaitValue { queryShortcuts(context).any { it.id == name && it.`package` == context.packageName } }
            val found = queryShortcuts(context).first { it.id == name && it.`package` == context.packageName }
            assertEquals(Process.myUserHandle(), found.userHandle)
            assertTrue(startShortcut(context, found))
        } finally {
            publisher.removeDynamicShortcuts(listOf(name))
            if (context.packageName !in previous) shell("cmd role remove-role-holder --user $userId $role " + context.packageName)
            previous.forEach { shell("cmd role add-role-holder --user $userId $role $it") }
        }
    }
    @Test fun permissionRevocationClearsCountsAndPlaybackOnlyActsOnActiveSession() {
        val name = ComponentName(context, LauncherListener::class.java).flattenToString()
        val store = LauncherStore(context)
        val prior = LauncherNotifications.allowed(context)
        val oldIndicators = store.indicators
        val oldPreview = store.previewText
        val session = MediaSession(context, "Synthetic playback")
        val pause = CountDownLatch(1)
        fun state(value: Int) = PlaybackState.Builder().setState(value, 0, 1f)
            .setActions(PlaybackState.ACTION_PAUSE).build()
        try {
            store.indicators = true; store.previewText = false
            shell("cmd notification allow_listener $name")
            awaitValue { LauncherNotifications.listener != null }
            shell("cmd notification post -t Garden rhythm-launcher-fixture Watered")
            val source = AppInstance("com.android.shell", Process.myUserHandle())
            awaitValue { (LauncherNotifications.notices.value[source]?.count ?: 0) >= 1 }
            assertNull(LauncherNotifications.notices.value[source]?.preview)
            store.previewText = true; LauncherNotifications.refresh()
            awaitValue { LauncherNotifications.notices.value[source]?.preview == "Garden" }
            session.setCallback(object : MediaSession.Callback() {
                override fun onPause() { session.setPlaybackState(state(PlaybackState.STATE_PAUSED)); pause.countDown() }
            }, android.os.Handler(context.mainLooper))
            session.setPlaybackState(state(PlaybackState.STATE_PLAYING)); session.isActive = true
            val instance = AppInstance(context.packageName, Process.myUserHandle())
            assertTrue(LauncherNotifications.pause(context, instance))
            assertTrue(pause.await(3, TimeUnit.SECONDS))
            assertFalse(LauncherNotifications.pause(context, instance))
            shell("cmd notification disallow_listener $name")
            awaitValue { !LauncherNotifications.allowed(context) && LauncherNotifications.notices.value.isEmpty() }
        } finally {
            session.release()
            store.indicators = oldIndicators; store.previewText = oldPreview
            shell("cmd notification " + (if (prior) "allow_listener" else "disallow_listener") + " " + name)
            LauncherNotifications.refresh()
        }
    }
}
