package io.github.pattern_house_creative.rhythm.launcher

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.provider.MediaStore
import android.speech.RecognizerIntent
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.BackHandler
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

internal enum class CaptureKind(val label: String) { NOTE("Note"), TASK("Task"), IDEA("Idea") }
internal data class CaptureProject(val id: String, val slug: String, val name: String, val scope: String)
internal data class CaptureDraft(
    val words: String = "", val kind: CaptureKind = CaptureKind.NOTE, val project: CaptureProject? = null,
    val key: String = UUID.randomUUID().toString()
)
internal class CaptureStore(context: Context, private val origin: String) {
    private val prefs = context.getSharedPreferences("launcher-capture-draft", Context.MODE_PRIVATE)
    fun read(): CaptureDraft {
        if (prefs.getString("origin", null) != origin) return CaptureDraft()
        val legacy = if (prefs.getBoolean("task", false)) CaptureKind.TASK else CaptureKind.NOTE
        val kind = CaptureKind.entries.find { it.name == prefs.getString("kind", null) } ?: legacy
        val project = prefs.getString("projectId", null)?.let { id ->
            CaptureProject(id, prefs.getString("slug", "").orEmpty(), prefs.getString("projectName", "").orEmpty(),
                prefs.getString("projectScope", "").orEmpty())
        }
        val key = prefs.getString("key", null) ?: UUID.randomUUID().toString().also {
            prefs.edit().putString("key", it).apply()
        }
        return CaptureDraft(prefs.getString("words", "").orEmpty(), kind, project, key)
    }
    fun save(draft: CaptureDraft) {
        prefs.edit().putString("origin", origin).putString("words", draft.words).putString("kind", draft.kind.name)
            .remove("task").putString("key", draft.key).putString("projectId", draft.project?.id)
            .putString("slug", draft.project?.slug).putString("projectName", draft.project?.name)
            .putString("projectScope", draft.project?.scope).apply()
    }
    fun clear() { prefs.edit().clear().apply() }
    fun clearSaved(draft: CaptureDraft) {
        // An older request may finish after the other entry point has edited the draft.
        if (prefs.getString("origin", null) == origin && prefs.getString("key", null) == draft.key) clear()
    }
}

private fun defaultScope(settings: JSONObject): String = when (settings.getString("scopes")) {
    "on" -> if (!settings.isNull("person")) "private" else "shared"
    "off" -> "shared"
    else -> error("Unknown memory scope")
}

internal suspend fun HouseholdClient.captureScope(): String = defaultScope(memoryCall(JSONObject().put("op", "settings")))

internal suspend fun HouseholdClient.captureProjects(): List<CaptureProject> {
    val rows = memoryCall(JSONObject().put("op", "projects")).getJSONArray("projects")
    return (0 until rows.length()).map { index ->
        val p = rows.getJSONObject(index)
        CaptureProject(p.getString("id"), p.getString("slug"), p.getString("name"), p.getString("scope"))
    }
}

internal suspend fun HouseholdClient.capture(draft: CaptureDraft, scope: String) {
    val project = draft.project
    val tags = JSONArray().put("launcher-capture")
    val request = JSONObject().put("op", "capture").put("scope", scope)
        .put("content", draft.words.trim()).put("tags", tags).put("key", draft.key)
    if (project != null) {
        check(draft.kind == CaptureKind.TASK && scope == project.scope &&
            captureProjects().any { it.id == project.id && it.slug == project.slug && it.scope == scope })
        request.put("workType", "task").put("project", project.slug).put("projectId", project.id)
    } else {
        check(scope == captureScope())
        if (draft.kind != CaptureKind.NOTE) tags.put(if (draft.kind == CaptureKind.TASK) "task" else "idea")
    }
    val write = memoryCall(request).getJSONObject("written")
    val memory = memoryCall(JSONObject().put("op", "get").put("id", write.getString("id"))).getJSONObject("memory")
    check(memory.getString("content") == draft.words.trim() && memory.getString("scope") == scope)
    if (project != null) {
        check(memory.getJSONObject("project").getString("id") == project.id && memory.getJSONObject("work").getString("type") == "task")
    } else if (draft.kind != CaptureKind.NOTE) {
        check((if (draft.kind == CaptureKind.TASK) "task" else "idea") in memory.getJSONArray("tags").strings())
    }
}

@Composable internal fun CaptureForm(origin: String, client: HouseholdClient?, online: Boolean, close: () -> Unit,
    saved: (String) -> Unit, floatingActivity: Boolean = false) {
    val context = LocalContext.current
    val store = remember(origin) { CaptureStore(context, origin) }
    var draft by remember(store) { mutableStateOf(store.read()) }
    val owner = LocalLifecycleOwner.current
    DisposableEffect(owner, store) {
        // The other entry point can edit or save while this composer is in the background.
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) draft = store.read()
        }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }
    val coroutine = rememberCoroutineScope()
    var busy by remember { mutableStateOf(false) }
    var report by remember { mutableStateOf("") }
    var destination by remember(client, online) { mutableStateOf<String?>(null) }
    var projects by remember(client, online) { mutableStateOf(emptyList<CaptureProject>()) }
    var menu by remember { mutableStateOf(false) }
    fun update(next: CaptureDraft) {
        if (busy || next == draft) return
        draft = next.copy(key = UUID.randomUUID().toString())
        store.save(draft)
        report = ""
    }
    fun appendWords(words: String) {
        val next = listOf(draft.words, words).filter(String::isNotBlank).joinToString("\n")
        if (next.length <= 8192) update(draft.copy(words = next)) else report = "This would exceed the draft’s 8,192-character limit."
    }
    LaunchedEffect(client, online) {
        if (client != null && online) try {
            val settings = client.memoryCall(JSONObject().put("op", "settings"))
            destination = defaultScope(settings)
            if (settings.optBoolean("work")) projects = client.captureProjects()
        } catch (e: CancellationException) { throw e }
        catch (_: Exception) { report = if (destination == null) "Destination unavailable. Your draft stays on this phone."
            else "Project list unavailable. Personal capture is still available." }
    }
    val speech = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        if (result.resultCode == Activity.RESULT_OK)
            result.data?.getStringArrayListExtra(RecognizerIntent.EXTRA_RESULTS)?.firstOrNull()?.let(::appendWords)
    }
    val camera = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        report = "Camera photos stay on this device. Rhythm capture accepts text."
    }
    val file = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri != null) coroutine.launch {
            try {
                val words = withContext(Dispatchers.IO) {
                    context.contentResolver.openInputStream(uri)!!.bufferedReader().use { reader ->
                        val buffer = CharArray(8193)
                        var count = 0
                        while (count < buffer.size) {
                            val read = reader.read(buffer, count, buffer.size - count)
                            if (read <= 0) break
                            count += read
                        }
                        String(buffer, 0, count)
                    }
                }
                appendWords(words)
            } catch (e: CancellationException) { throw e }
            catch (_: Exception) { report = "Couldn’t read that file. Your draft is still here." }
        }
    }
    val project = draft.project
    val scope = project?.scope ?: destination
    val scopeLabel = if (scope == "private") "Private" else "Household"
    val ready = online && client != null && destination != null && (project == null || projects.any { it.id == project.id })
    val focus = remember { FocusRequester() }
    CaptureWindow(floatingActivity, dismiss = { if (!busy) close() }) {
        val keyboard = LocalSoftwareKeyboardController.current
        val windowFocused = LocalWindowInfo.current.isWindowFocused
        var requestedFocus by remember { mutableStateOf(false) }
        LaunchedEffect(windowFocused) {
            if (windowFocused && !requestedFocus) {
                focus.requestFocus()
                keyboard?.show()
                requestedFocus = true
            }
        }
        Box(Modifier.fillMaxWidth().imePadding().padding(horizontal = 16.dp), contentAlignment = Alignment.Center) {
            val shape = RoundedCornerShape(Ui.radiusCard)
            Column(Modifier.widthIn(max = 440.dp).fillMaxWidth().heightIn(max = 480.dp)
                .background(Brush.verticalGradient(listOf(Ui.raised.copy(alpha = .96f), Ui.night.copy(alpha = .94f))), shape)
                .border(1.dp, Ui.edge, shape)
                .verticalScroll(rememberScrollState()).padding(Ui.space4).testTag("capture-panel"),
                verticalArrangement = Arrangement.spacedBy(Ui.space1)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Quick capture", Modifier.weight(1f).semantics { heading() }, fontFamily = ObservatoryTitle,
                        fontSize = Ui.textSection, fontWeight = TitleWeight)
                    TextButton(enabled = !busy, onClick = close) { Text("Close") }
                }
                Row(horizontalArrangement = Arrangement.spacedBy(Ui.space1)) {
                    CaptureKind.entries.forEach { kind -> Choice(kind.label, draft.kind == kind) {
                        if (kind != draft.kind) update(draft.copy(kind = kind, project = null))
                    } }
                }
                OutlinedTextField(draft.words, { if (it.length <= 8192) update(draft.copy(words = it)) }, enabled = !busy,
                    minLines = 2, maxLines = 4, label = { Text("Draft on this phone") },
                    modifier = Modifier.fillMaxWidth().focusRequester(focus))
                if (draft.kind == CaptureKind.TASK && (projects.isNotEmpty() || project != null)) Box {
                    TextButton(enabled = !busy, onClick = { menu = true }) { Text(project?.name ?: "Personal task") }
                    DropdownMenu(expanded = menu, onDismissRequest = { menu = false }, modifier = Modifier.heightIn(max = 240.dp)) {
                        DropdownMenuItem(text = { Text("Personal task") }, onClick = { update(draft.copy(project = null)); menu = false })
                        projects.forEach { p -> DropdownMenuItem(text = { Text(p.name + " · " + p.scope) },
                            onClick = { update(draft.copy(project = p)); menu = false }) }
                    }
                }
                FlowRow {
                    TextButton(enabled = !busy, onClick = {
                        try { speech.launch(Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH).putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL,
                            RecognizerIntent.LANGUAGE_MODEL_FREE_FORM).putExtra(RecognizerIntent.EXTRA_PREFER_OFFLINE, true)) }
                        catch (_: RuntimeException) { report = "Microphone unavailable or permission denied. You can still type." }
                    }) { Text("Dictate") }
                    TextButton(enabled = !busy, onClick = {
                        try { camera.launch(Intent(MediaStore.INTENT_ACTION_STILL_IMAGE_CAMERA)) }
                        catch (_: RuntimeException) { report = "Camera unavailable or permission denied. Your draft is still here." }
                    }) { Text("Camera") }
                    TextButton(enabled = !busy, onClick = {
                        try { file.launch(arrayOf("text/plain", "text/markdown")) }
                        catch (_: RuntimeException) { report = "File picker unavailable. Your draft is still here." }
                    }) { Text("Attach text") }
                }
                Text(when {
                    !ready -> "Offline or destination unavailable · draft only"
                    project != null -> "${project.name} · $scopeLabel · backlog task"
                    draft.kind == CaptureKind.TASK -> "$scopeLabel · open task"
                    else -> "$scopeLabel · draft memory for confirmation"
                }, color = Ui.soft, fontSize = Ui.textSmall)
                if (report.isNotBlank()) Text(report, color = Ui.soft)
                Button(enabled = ready && !busy && draft.words.isNotBlank(), modifier = Modifier.align(Alignment.End),
                    onClick = {
                        if (!busy && client != null && scope != null) {
                            busy = true
                            val submitted = draft
                            coroutine.launch {
                                try {
                                    client.capture(submitted, scope)
                                    store.clearSaved(submitted)
                                    saved(if (project != null) "Task saved to ${project.name}" else "${submitted.kind.label} saved")
                                } catch (e: CancellationException) { throw e }
                                catch (_: Exception) { report = "Save unconfirmed. Retry to verify the same save." }
                                finally { busy = false }
                            }
                        }
                    }) { Text(if (busy) "Verifying…" else "Capture") }
            }
        }
    }
}

@Composable private fun CaptureWindow(floatingActivity: Boolean, dismiss: () -> Unit, content: @Composable () -> Unit) {
    if (floatingActivity) {
        BackHandler(onBack = dismiss)
        content()
    } else {
        Dialog(onDismissRequest = dismiss, properties = DialogProperties(usePlatformDefaultWidth = false), content = content)
    }
}
