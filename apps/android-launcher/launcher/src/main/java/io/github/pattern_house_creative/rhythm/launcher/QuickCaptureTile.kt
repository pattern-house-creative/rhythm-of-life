package io.github.pattern_house_creative.rhythm.launcher

import android.app.KeyguardManager
import android.app.PendingIntent
import android.app.StatusBarManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.graphics.drawable.Icon
import android.net.ConnectivityManager
import android.net.Network
import android.os.Build
import android.os.Bundle
import android.service.quicksettings.TileService
import android.view.ViewGroup.LayoutParams
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue

class QuickCaptureTile : TileService() {
    override fun onClick() {
        super.onClick()
        val intent = Intent(this, QuickCaptureActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (Build.VERSION.SDK_INT >= 34) {
            startActivityAndCollapse(PendingIntent.getActivity(this, 0, intent, PendingIntent.FLAG_IMMUTABLE))
        } else {
            // Before API 34 only the Intent overload exists.
            @Suppress("DEPRECATION", "StartActivityAndCollapseDeprecated")
            startActivityAndCollapse(intent)
        }
    }
}

internal fun requestCaptureTile(context: Context) {
    val steps = context.getString(R.string.quick_capture_tile_steps)
    fun report(message: String) = Toast.makeText(context, message, Toast.LENGTH_LONG).show()
    if (Build.VERSION.SDK_INT < 33) {
        report(steps)
        return
    }
    context.getSystemService(StatusBarManager::class.java).requestAddTileService(
        ComponentName(context, QuickCaptureTile::class.java), context.getString(R.string.quick_capture_tile),
        Icon.createWithResource(context, R.drawable.ic_capture_tile), context.mainExecutor
    ) { result ->
        when (result) {
            StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ADDED -> report("Quick capture added")
            StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED -> report("Quick capture is already in Quick Settings")
            StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_NOT_ADDED -> Unit
            else -> report(steps)
        }
    }
}

/** A translucent task above the caller. Finishing it lets Android resume the original app in place. */
class QuickCaptureActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val keyguard = getSystemService(KeyguardManager::class.java)
        if (keyguard.isKeyguardLocked) {
            // No draft or destination is loaded until Android finishes the user's unlock.
            keyguard.requestDismissKeyguard(this, object : KeyguardManager.KeyguardDismissCallback() {
                override fun onDismissSucceeded() { if (!isFinishing && !isDestroyed) showComposer() }
                override fun onDismissCancelled() = finishAndRemoveTask()
                override fun onDismissError() = finishAndRemoveTask()
            })
        } else showComposer()
    }

    private fun showComposer() {
        window.setLayout(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT)
        setFinishOnTouchOutside(false)
        val origin = LauncherStore(this).origin
        val client = origin.takeIf { it.isNotEmpty() }?.let { HouseholdClient(it) }
        val network = getSystemService(ConnectivityManager::class.java)
        setContent {
            var online by remember { mutableStateOf(network.activeNetwork != null) }
            DisposableEffect(network) {
                val callback = object : ConnectivityManager.NetworkCallback() {
                    override fun onAvailable(available: Network) { runOnUiThread { online = true } }
                    override fun onLost(lost: Network) { runOnUiThread { online = network.activeNetwork != null } }
                }
                network.registerDefaultNetworkCallback(callback)
                onDispose { network.unregisterNetworkCallback(callback) }
            }
            MaterialTheme(typography = ObservatoryTypography, colorScheme = ObservatoryColors) {
                CompositionLocalProvider(LocalContentColor provides Ui.ink) {
                    CaptureForm(origin, client, online, floatingActivity = true, close = ::finishAndRemoveTask, saved = {
                        Toast.makeText(this, "Capture saved", Toast.LENGTH_SHORT).show()
                        finishAndRemoveTask()
                    })
                }
            }
        }
    }
}
