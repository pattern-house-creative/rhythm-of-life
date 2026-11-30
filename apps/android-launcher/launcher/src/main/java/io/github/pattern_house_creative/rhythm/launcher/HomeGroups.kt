package io.github.pattern_house_creative.rhythm.launcher

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.semantics.*
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable internal fun FolderIcon(tile: Tile, apps: Map<String, LaunchApp>) {
    Column(Modifier.size(44.dp).background(Ui.raised, RoundedCornerShape(12.dp)).padding(5.dp),
        verticalArrangement = Arrangement.SpaceEvenly) {
        repeat(2) { row -> Row(horizontalArrangement = Arrangement.SpaceEvenly, modifier = Modifier.fillMaxWidth()) {
            repeat(2) { col ->
                val app = tile.members.getOrNull(row * 2 + col)?.let { apps["APP:" + it] }
                if (app != null) Image(app.icon.asImageBitmap(), null, Modifier.size(14.dp)) else Spacer(Modifier.size(14.dp))
            }
        } }
    }
}
@Composable internal fun GroupHeader(title: String, action: String, act: () -> Unit, prominent: Boolean = false) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text(title, Modifier.weight(1f).semantics { heading() }, fontFamily = ObservatoryTitle,
            fontSize = if (prominent) 28.sp else Ui.textSection, lineHeight = if (prominent) 34.sp else 24.sp,
            fontWeight = TitleWeight, color = Ui.ink)
        TextButton(onClick = act) { Text(action) }
    }
}

@Composable internal fun HomeGroup(
    tile: Tile, layout: HomeLayout, apps: Map<String, LaunchApp>, boards: List<RhythmItem>,
    initiallyEditing: Boolean, drag: LauncherDrag, revise: (Tile) -> Unit, place: (HomeLayout, String) -> Unit,
    open: (Tile) -> Unit, close: () -> Unit
) {
    val folder = tile.kind == TileKind.FOLDER
    var editing by rememberSaveable(tile.key) { mutableStateOf(initiallyEditing && folder) }
    var picked by rememberSaveable(tile.key) { mutableStateOf<String?>(null) }
    var adding by rememberSaveable(tile.key) { mutableStateOf(false) }
    var page by rememberSaveable(tile.key) { mutableIntStateOf(0) }
    var name by rememberSaveable(tile.key) { mutableStateOf(tile.label) }
    var panel by remember { mutableStateOf(Rect.Zero) }
    var outside by remember { mutableStateOf(false) }
    val splitKind = if (folder) TileKind.APP else TileKind.PREVIEW
    fun childName(target: String): String = if (folder) apps["APP:$target"]?.title ?: "Unavailable app"
        else boards.firstOrNull { it.id == target }?.title ?: "Dashboard " + (tile.members.indexOf(target) + 1)
    fun back() {
        when {
            drag.tile != null -> { drag.cancel(); outside = false }
            picked != null -> picked = null
            adding -> adding = false
            editing -> editing = false
            else -> close()
        }
    }
    BackHandler(onBack = ::back)
    fun separate(target: String?) {
        layout.separate(tile.key, target)?.let { next ->
            val focus = target ?: tile.currentMember ?: return
            place(next, Tile(splitKind, focus).key)
        }
    }
    BoxWithConstraints(Modifier.fillMaxSize().testTag("open-home-group"), contentAlignment = Alignment.Center) {
        Box(Modifier.matchParentSize().background(Ui.night.copy(alpha = if (outside) 0f else .45f))
            .clickable(interactionSource = remember { MutableInteractionSource() }, indication = null,
                onClickLabel = "Close " + if (folder) "folder" else "stack", onClick = close))
        val browsing = folder && !editing && !adding && picked == null
        val availableWidth = (maxWidth - 32.dp).coerceAtLeast(1.dp)
        val width = if (browsing) (tile.members.size.coerceIn(2, 3) * 84 + 36).dp else 344.dp
        Surface(Modifier.width(minOf(width, availableWidth)).safeDrawingPadding()
            .heightIn(max = maxHeight * .80f).onGloballyPositioned { panel = it.boundsInRoot() }
            .graphicsLayer { alpha = if (outside) 0f else 1f }
            .semantics { isTraversalGroup = true; paneTitle = if (folder) "Folder" else "Dashboard stack" },
            color = Ui.surface, shape = RoundedCornerShape(24.dp), border = BorderStroke(1.dp, Ui.lineStrong)) {
            Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 16.dp, vertical = 10.dp)
                .testTag("tile-actions"), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                when {
                    picked != null -> {
                        val target = picked!!
                        GroupHeader(childName(target), "Back", ::back)
                        HomeAction("Move to Home", layout.separate(tile.key, target) != null) { separate(target) }
                        val i = tile.members.indexOf(target)
                        MemberOrder(tile, i, childName(target), revise)
                    }
                    adding -> {
                        GroupHeader(if (folder) "Add apps" else "Add dashboards", "Back", ::back)
                        val choices = if (folder) apps.values.map { it.tile.target to it.title } else boards.map { it.id to it.title }
                        val available = choices.filter { it.first !in tile.members }
                        if (available.isEmpty()) Text("No more " + (if (folder) "apps" else "dashboards") + " available", color = Ui.soft)
                        available.forEach { (id, label) -> HomeAction(label, tile.members.size < HOME_LIMIT) {
                            revise(tile.copy(members = tile.members + id)); adding = false
                        } }
                    }
                    folder && editing -> {
                        GroupHeader("Edit folder", "Done", ::back)
                        OutlinedTextField(name, { name = it.take(80) }, singleLine = true, label = { Text("Folder name") },
                            modifier = Modifier.fillMaxWidth())
                        TextButton(enabled = name.isNotBlank(), onClick = { revise(tile.copy(label = name.trim())); editing = false }) { Text("Save folder") }
                        PreferenceGroup("Apps") {
                            tile.members.forEach { id -> PreferenceRow(childName(id), "Move or reorder") { picked = id } }
                            HomeAction("Add apps") { adding = true }
                        }
                        HomeAction("Ungroup folder", layout.separate(tile.key) != null) { separate(null) }
                    }
                    folder -> {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text(tile.label.ifBlank { "Folder" }, Modifier.weight(1f).semantics { heading() },
                                fontFamily = ObservatoryTitle, fontSize = Ui.textSection, fontWeight = TitleWeight)
                            TextButton(onClick = { name = tile.label; editing = true },
                                modifier = Modifier.semantics { contentDescription = "Edit folder" }) { Text("Edit") }
                        }
                        val pages = tile.members.chunked(9)
                        val current = page.coerceIn(0, pages.lastIndex)
                        val cols = tile.members.size.coerceIn(2, 3)
                        pages[current].chunked(cols).forEach { row ->
                            Row {
                                row.forEach { id -> key(id) {
                                    val child = Tile(TileKind.APP, id)
                                    val candidate = remember(layout, id) { layout.separate(tile.key, id) }
                                    val app = apps[child.key]
                                    FolderMember(child, childName(id), app, candidate, drag, Modifier.weight(1f),
                                        panel = { panel }, onOutside = { outside = it }, options = { picked = id },
                                        moveHome = { separate(id) }, open = { open(child) }, place = { place(it, child.key) })
                                } }
                                repeat(cols - row.size) { Spacer(Modifier.weight(1f)) }
                            }
                        }
                        if (pages.size > 1) FlowRow {
                            TextButton(enabled = current > 0, onClick = { page = current - 1 }) { Text("Previous") }
                            TextButton(enabled = current < pages.lastIndex, onClick = { page = current + 1 }) { Text("Next") }
                        }
                    }
                    else -> {
                        GroupHeader("Dashboard stack", "Done", close)
                        StackEditor(tile, boards, revise, onMember = { picked = it }, onAdd = { adding = true },
                            canSeparate = layout.separate(tile.key) != null, onUnstack = { separate(null) })
                    }
                }
                if (layout.separate(tile.key, picked ?: tile.currentMember) == null && !browsing)
                    Text("Home is full. Free a pin to move a member out.", color = Ui.soft, fontSize = Ui.textSmall)
            }
        }
    }
}

@Composable private fun FolderMember(
    child: Tile, title: String, app: LaunchApp?, candidate: HomeLayout?, drag: LauncherDrag, modifier: Modifier,
    panel: () -> Rect, onOutside: (Boolean) -> Unit, options: () -> Unit, moveHome: () -> Unit,
    open: () -> Unit, place: (HomeLayout) -> Unit
) {
    val haptic = LocalHapticFeedback.current
    var iconOrigin by remember { mutableStateOf(Offset.Zero) }
    Column(modifier.onGloballyPositioned { iconOrigin = it.positionInRoot() }
        .semantics {
            customActions = buildList {
                add(CustomAccessibilityAction("App options") { options(); true })
                if (candidate != null) add(CustomAccessibilityAction("Move to Home") { moveHome(); true })
            }
        }
        .pointerInput(child.key, candidate, drag.generation) {
            // Own touch from down to up. The clickable below supplies keyboard and accessibility
            // activation; it must never launch the app on release of a stationary long-press.
            awaitEachGesture {
                val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                down.consume()
                var lastTime = down.uptimeMillis
                var held = false
                var leftFolder = false
                var cancelled = false
                try {
                    while (true) {
                        val timeout = viewConfiguration.longPressTimeoutMillis
                        val event = if (held || cancelled) awaitPointerEvent(PointerEventPass.Initial)
                            else withTimeoutOrNull((timeout - (lastTime - down.uptimeMillis)).coerceAtLeast(1)) {
                                awaitPointerEvent(PointerEventPass.Initial)
                            }
                        val finger = event?.changes?.firstOrNull { it.id == down.id }
                        if (!held && !cancelled && (event == null || (finger != null && finger.uptimeMillis - down.uptimeMillis >= timeout))) {
                            held = true
                            haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                        }
                        if (event == null) continue
                        if (finger == null) break
                        lastTime = finger.uptimeMillis
                        if (finger.isConsumed || event.changes.count { it.pressed } > 1) cancelled = true
                        val delta = finger.position - down.position
                        if (!held && delta.getDistance() > viewConfiguration.touchSlop) cancelled = true
                        if (!cancelled && held) {
                            finger.consume()
                            val point = iconOrigin + finger.position
                            val outside = !panel().contains(point)
                            leftFolder = leftFolder || outside
                            if (leftFolder && candidate != null) {
                                onOutside(outside)
                                drag.original = candidate; drag.memberDrop = true
                                drag.tile = child; drag.moving = true; drag.source = DragSource.HOME
                                drag.point = point
                                if (outside && drag.grid.contains(point)) drag.locate()
                                else { drag.target = null; drag.candidate = null; drag.message = "Move onto Home" }
                            }
                        }
                        if (!finger.pressed) {
                            if (!cancelled) {
                                finger.consume()
                                when {
                                    leftFolder -> drag.candidate?.let(place)
                                    held -> options()
                                    else -> open()
                                }
                            }
                            break
                        }
                    }
                } finally {
                    drag.clear()
                    onOutside(false)
                }
            }
        }.clickable(role = Role.Button, onClickLabel = "Open " + title) { open() }
        .padding(vertical = 6.dp, horizontal = 2.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        if (app != null) Image(app.icon.asImageBitmap(), null, Modifier.size(46.dp))
        else DashboardGlyph("App", child.target, Modifier.size(46.dp))
        Text(title, style = AppLabel, textAlign = TextAlign.Center, maxLines = 2)
    }
}

@Composable private fun HomeAction(label: String, enabled: Boolean = true, act: () -> Unit) {
    TextButton(onClick = act, enabled = enabled, modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp)) {
        Text(label, Modifier.fillMaxWidth(), fontSize = Ui.textBody)
    }
}

@Composable private fun MemberOrder(tile: Tile, index: Int, title: String, revise: (Tile) -> Unit) {
    fun move(to: Int) {
        val order = tile.members.toMutableList().apply { add(to, removeAt(index)) }
        revise(tile.copy(members = order, position = order.indexOf(tile.currentMember).coerceAtLeast(0)))
    }
    FlowRow {
        TextButton(modifier = Modifier.semantics { contentDescription = "Move $title earlier" }, enabled = index > 0,
            onClick = { move(index - 1) }) { Text("Earlier") }
        TextButton(modifier = Modifier.semantics { contentDescription = "Move $title later" }, enabled = index < tile.members.lastIndex,
            onClick = { move(index + 1) }) { Text("Later") }
    }
}

@Composable internal fun StackEditor(tile: Tile, boards: List<RhythmItem>, change: (Tile) -> Unit,
    onMember: (String) -> Unit, onAdd: () -> Unit, canSeparate: Boolean, onUnstack: () -> Unit) {
    if (tile.members.size > 1) {
        Text("Dashboard ${tile.position + 1} of ${tile.members.size}", color = Ui.soft)
        FlowRow {
            TextButton(onClick = { change(tile.cycle(-1)) }) { Text("Previous dashboard") }
            TextButton(onClick = { change(tile.cycle(1)) }) { Text("Next dashboard") }
        }
    }
    PreferenceGroup("Dashboards") {
        tile.members.forEachIndexed { i, id ->
            PreferenceRow(boards.firstOrNull { it.id == id }?.title ?: "Dashboard ${i + 1}", "Move or reorder") { onMember(id) }
        }
        HomeAction("Add dashboards", tile.members.size < HOME_LIMIT, onAdd)
    }
    PreferenceGroup("Rotation") {
        PreferenceToggle("Rotate by hour", tile.rotate) { change(tile.withRotation(it)) }
        PreferenceToggle("Smart Rotate", tile.smart != null) { change(tile.withSmartRotation(it)) }
        Text("Smart Rotate learns from dashboard choices on this phone at similar times of day.", color = Ui.soft)
        tile.smart?.let { smart ->
            PreferenceToggle("Lock this dashboard", smart.locked) { change(tile.copy(smart = smart.copy(locked = it))) }
            Text(smart.evaluate(tile, java.time.ZonedDateTime.now()).second, color = Ui.soft)
        }
    }
    HomeAction("Unstack all to Home", canSeparate, onUnstack)
}
