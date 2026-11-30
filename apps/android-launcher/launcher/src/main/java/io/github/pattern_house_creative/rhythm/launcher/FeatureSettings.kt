package io.github.pattern_house_creative.rhythm.launcher

import android.provider.Settings
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties

internal enum class SettingsPage(val title: String) {
    ROOT("Settings"), APPEARANCE("Appearance"), HOUSEHOLD("Household connection"), PROFILES("Home profiles"),
    BACKUP("Layout backup"), GESTURES("Home gestures"), NOTICES("Notifications"), CATEGORIES("Drawer categories")
}

@Composable internal fun SettingsScreen(title: String, back: () -> Unit, root: Boolean = false, content: @Composable ColumnScope.() -> Unit) {
    Dialog(onDismissRequest = back, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize(), color = Ui.night) {
            Column(Modifier.fillMaxSize().safeDrawingPadding().imePadding().padding(horizontal = Ui.space4)) {
                GroupHeader(title, if (root) "Done" else "Back", back, prominent = root)
                HorizontalDivider(color = Ui.divider)
                val pages = androidx.compose.runtime.saveable.rememberSaveableStateHolder()
                pages.SaveableStateProvider(title) {
                    Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(vertical = Ui.space3),
                        verticalArrangement = Arrangement.spacedBy(Ui.space4)) {
                        content()
                    }
                }
            }
        }
    }
}

@Composable internal fun PreferenceGroup(label: String, content: @Composable ColumnScope.() -> Unit) {
    Column(Modifier.fillMaxWidth()) {
        if (label.isNotEmpty()) Text(label, Modifier.padding(start = Ui.space3, top = Ui.space2, bottom = Ui.space2).semantics { heading() },
            color = Ui.soft, fontWeight = FontWeight.SemiBold, fontSize = Ui.textSmall)
        Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(Ui.radiusCard)).background(Ui.surface), content = content)
    }
}

@Composable internal fun PreferenceRow(label: String, value: String = "", modifier: Modifier = Modifier, onClick: () -> Unit) {
    Row(modifier.fillMaxWidth().clickable(role = Role.Button, onClick = onClick).heightIn(min = 54.dp)
        .padding(horizontal = Ui.space4, vertical = Ui.space2), verticalAlignment = Alignment.CenterVertically) {
        Text(label, Modifier.weight(1f), color = Ui.ink, fontSize = Ui.textLead)
        if (value.isNotBlank()) Text(value, Modifier.widthIn(max = 125.dp).padding(start = Ui.space2), color = Ui.soft, fontSize = Ui.textSmall)
        Text("›", Modifier.padding(start = Ui.space3).clearAndSetSemantics {}, color = Ui.mint, fontSize = 22.sp)
    }
}

@Composable internal fun PreferenceToggle(label: String, checked: Boolean, change: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().toggleable(checked, role = Role.Switch, onValueChange = change)
        .heightIn(min = 54.dp).padding(horizontal = Ui.space4, vertical = Ui.space2), verticalAlignment = Alignment.CenterVertically) {
        Text(label, Modifier.weight(1f).padding(end = Ui.space3), color = Ui.ink, fontSize = Ui.textLead)
        Switch(checked, onCheckedChange = null)
    }
}

@Composable internal fun NotificationSettings(store: LauncherStore, revision: Int, reload: () -> Unit) {
    val context = LocalContext.current
    val indicators = remember(revision) { store.indicators }
    PreferenceGroup("On this device") {
        PreferenceToggle("Notification indicators", indicators) { on ->
            store.indicators = on
            if (!on) store.previewText = false
            LauncherNotifications.refresh(); reload()
        }
        if (indicators) PreferenceToggle("Show notification titles in app actions", store.previewText) {
            store.previewText = it; LauncherNotifications.refresh(); reload()
        }
        PreferenceRow("Android notification access", if (LauncherNotifications.allowed(context)) "Allowed" else "Off") {
            openSetting(context, Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)
        }
    }
}

@Composable internal fun CategorySettings(
    apps: List<LaunchApp>, enabled: Boolean, overrides: Map<String, String>,
    setEnabled: (Boolean) -> Unit, setOverrides: (Map<String, String>) -> Unit, fromLibrary: Boolean = false
) {
    val context = LocalContext.current
    var editing by rememberSaveable { mutableStateOf<String?>(null) }
    PreferenceGroup("Drawer") {
        PreferenceToggle("Group apps by category", enabled, setEnabled)
        PreferenceRow("Usage access for suggestions") { openSetting(context, Settings.ACTION_USAGE_ACCESS_SETTINGS) }
    }
    if (enabled || fromLibrary) {
        PreferenceGroup("Custom categories") {
            overrides.values.distinct().sorted().forEach { name ->
                if (editing == name) {
                    var next by rememberSaveable(name) { mutableStateOf(name) }
                    Column(Modifier.padding(Ui.space3)) {
                        OutlinedTextField(next, { next = it.take(80) }, singleLine = true, label = { Text("Category name") })
                        Text("Removing this category returns its apps to automatic grouping.", color = Ui.soft, fontSize = Ui.textSmall)
                        Row {
                            TextButton(onClick = { editing = null }) { Text("Cancel") }
                            TextButton(enabled = next.isNotBlank() && (next.trim() == name || next.trim() !in overrides.values), onClick = {
                                setOverrides(overrides.mapValues { if (it.value == name) next.trim() else it.value })
                                editing = null
                            }) { Text("Save") }
                            TextButton(onClick = { setOverrides(overrides.filterValues { it != name }); editing = null }) { Text("Remove") }
                        }
                    }
                } else PreferenceRow(name, overrides.values.count { it == name }.let { if (it == 1) "1 app" else "$it apps" }) { editing = name }
            }
            if (overrides.isEmpty()) Text("Choose an app below to create a category.", Modifier.padding(Ui.space4), color = Ui.soft)
        }
        PreferenceGroup("App assignments") {
            var picked by rememberSaveable { mutableStateOf<String?>(null) }
            var query by rememberSaveable { mutableStateOf("") }
            OutlinedTextField(query, { query = it; picked = null }, singleLine = true,
                label = { Text("Find an app") }, modifier = Modifier.fillMaxWidth().padding(Ui.space3))
            val matches = apps.filter { it.title.contains(query.trim(), ignoreCase = true) }
            if (matches.isEmpty()) Text("No matching apps", Modifier.padding(Ui.space4), color = Ui.soft)
            matches.forEach { app ->
                key(app.tile.target) {
                    PreferenceRow(app.title, overrides[app.tile.target] ?: appCategory(app)) { picked = if (picked == app.tile.target) null else app.tile.target }
                    if (picked == app.tile.target) CategoryPicker(app, overrides) { name ->
                        setOverrides(if (name == null) overrides - app.tile.target else overrides + (app.tile.target to name))
                        picked = null
                    }
                }
            }
        }
    }
}

@Composable internal fun CategoryPicker(app: LaunchApp, overrides: Map<String, String>, select: (String?) -> Unit) {
    var name by rememberSaveable(app.tile.target) { mutableStateOf("") }
    Column(Modifier.fillMaxWidth().padding(horizontal = Ui.space3)) {
        TextButton(onClick = { select(null) }) { Text("Automatic · " + appCategory(app)) }
        overrides.values.distinct().sorted().forEach { existing ->
            TextButton(onClick = { select(existing) }) { Text(existing) }
        }
        OutlinedTextField(name, { name = it.take(80) }, singleLine = true, label = { Text("New category") })
        TextButton(enabled = name.isNotBlank(), onClick = { select(name.trim()) }) { Text("Assign category") }
    }
}
