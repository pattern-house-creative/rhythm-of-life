package io.github.pattern_house_creative.rhythm.launcher

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream

@Composable
internal fun HomeSettings(store: LauncherStore, layout: HomeLayout, apps: List<LaunchApp>, page: SettingsPage, changed: () -> Unit) {
    var suggest by remember { mutableStateOf(store.suggestProfiles) }
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var message by remember { mutableStateOf("") }
    var pending by remember { mutableStateOf<HomeBackup?>(null) }
    var name by rememberSaveable { mutableStateOf("") }
    var selectedPages by remember(layout) { mutableStateOf(layout.pageLists().indices.toSet()) }
    val createFile = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/json")) { uri ->
        if (uri != null) scope.launch {
            val data = store.exportHome()
            try {
                withContext(Dispatchers.IO) {
                    requireNotNull(context.contentResolver.openOutputStream(uri, "wt")).use { it.write(data.toByteArray()) }
                }
                message = "Layout exported"
            } catch (e: CancellationException) { throw e }
            catch (_: Exception) { message = "Could not write this file" }
        }
    }
    val openFile = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) scope.launch {
            pending = null
            try {
                pending = withContext(Dispatchers.IO) {
                    val bytes = ByteArrayOutputStream()
                    requireNotNull(context.contentResolver.openInputStream(uri)).use { input ->
                        val buffer = ByteArray(8192)
                        while (true) {
                            val count = input.read(buffer)
                            if (count < 0) break
                            require(bytes.size() + count <= 4 * 1024 * 1024)
                            bytes.write(buffer, 0, count)
                        }
                    }
                    parseBackup(bytes.toString("UTF-8"))
                }
                message = ""
            } catch (e: CancellationException) { throw e }
            catch (_: Exception) { message = "Unsupported or unreadable layout file" }
        }
    }
    if (page == SettingsPage.PROFILES) {
        val profiles = store.profiles()
        PreferenceGroup("Choose a layout") {
            profiles.forEach { (label, saved) ->
                PreferenceRow(label, if (label == store.activeProfile) "Selected" else "") {
                    if (label != store.activeProfile) { store.switchProfile(label, saved); changed() }
                }
            }
        }
        OutlinedTextField(name, { name = it.take(40) }, singleLine = true, label = { Text("New profile name") })
        layout.pageLists().indices.forEach { index ->
            TextButton(onClick = { selectedPages = if (index in selectedPages) selectedPages - index else selectedPages + index }) {
                Text((if (index in selectedPages) "✓ " else "") + "Page " + (index + 1))
            }
        }
        TextButton(enabled = name.trim().isNotBlank() && name.trim() !in profiles && profiles.size < 64 && selectedPages.isNotEmpty(),
            onClick = {
                val pages = layout.pageLists().filterIndexed { i, _ -> i in selectedPages }
                val next = HomeLayout(pages.flatten(), layout.dock, pages.runningFold(0) { n, page -> n + page.size }.drop(1).dropLast(1))
                store.switchProfile(name.trim(), next); name = ""; changed()
            }) { Text("Create profile from selected pages") }
        if (store.activeProfile != DEFAULT_PROFILE) TextButton(
            enabled = name.trim().isNotBlank() && name.trim() !in profiles,
            onClick = { store.renameProfile(name.trim()); name = ""; changed() }
        ) { Text("Rename current profile") }
        PreferenceToggle("Time-based suggestions", suggest) { suggest = it; store.suggestProfiles = it }
        if (suggest) {
            val hour = java.time.LocalTime.now().hour
            val suggestion = when (hour) { in 6..8 -> "Training"; in 9..16 -> "Work"; in 17..21 -> "Personal"; else -> "Minimal" }
            profiles.entries.firstOrNull { it.key.equals(suggestion, true) && it.key != store.activeProfile }?.let { (label, saved) ->
                TextButton(onClick = { store.switchProfile(label, saved); changed() }) { Text("Suggested now · $label") }
            }
        }
    }
    if (page == SettingsPage.BACKUP) {
        PreferenceGroup("Profiles and preferences") {
            PreferenceRow("Export to file") { createFile.launch("rhythm-home.json") }
            PreferenceRow("Preview a restore") { openFile.launch(arrayOf("application/json", "text/plain", "application/octet-stream")) }
        }
        pending?.let { backup ->
            val tiles = backup.profiles.values.flatMap { it.tiles + it.dock }
            val known = apps.mapTo(hashSetOf()) { it.tile.target }
            val missing = (tiles.filter { it.kind == TileKind.APP }.map { it.target } +
                tiles.filter { it.kind == TileKind.FOLDER }.flatMap { it.members }).distinct().count { it !in known }
            Text("Replace local profiles with " + backup.profiles.keys.joinToString() + ". Active profile: " + backup.active +
                ". Unavailable apps or work copies: " + missing + ". Widgets to reconnect: " + tiles.count { it.kind == TileKind.WIDGET } +
                ". Dashboard pins use your current household connection.")
            Row {
                TextButton(onClick = { store.restore(backup); pending = null; message = "Layout restored"; changed() }) { Text("Restore layout") }
                TextButton(onClick = { pending = null }) { Text("Cancel") }
            }
        }
    }
    if (message.isNotEmpty()) Text(message, color = Ui.soft)
}
