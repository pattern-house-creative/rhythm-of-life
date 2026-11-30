package io.github.pattern_house_creative.rhythm.launcher

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.grid.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.text.style.TextOverflow

/** The library shares category membership and launch targets with search, including Android profiles. */
@Composable internal fun LibraryCategories(
    groups: List<DrawerGroup>, apps: Map<String, LaunchApp>, title: (Tile) -> String,
    scroll: LazyGridState, drawer: DrawerController, drag: LauncherDrag,
    open: (Tile) -> Unit, edit: (Tile) -> Unit, expand: (DrawerGroup) -> Unit
) {
    LazyVerticalGrid(GridCells.Fixed(2), state = scroll,
        modifier = Modifier.fillMaxSize().testTag("library-grid").onGloballyPositioned { drawer.grid = it },
        contentPadding = PaddingValues(horizontal = Ui.space2, vertical = Ui.space3),
        horizontalArrangement = Arrangement.spacedBy(Ui.space3), verticalArrangement = Arrangement.spacedBy(Ui.space3)) {
        items(groups, key = { it.key }) { group ->
            val shape = RoundedCornerShape(22.dp)
            val tint = when (Math.floorMod(group.key.hashCode(), 3)) {
                0 -> Ui.lilacFill
                1 -> Ui.mintFill
                else -> Ui.raised
            }
            Column(Modifier.fillMaxWidth().clip(shape).background(Brush.linearGradient(listOf(tint, Ui.night)))
                .border(1.dp, Ui.edge, shape).clickable(onClickLabel = "Open category") { expand(group) }
                .padding(horizontal = Ui.space2, vertical = Ui.space1)) {
                Column(Modifier.height(108.dp), verticalArrangement = Arrangement.Center) {
                    group.tiles.take(4).chunked(2).forEachIndexed { row, tiles ->
                        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                            tiles.forEachIndexed { col, tile ->
                                val slot = Modifier.weight(1f).height(54.dp)
                                if (row == 1 && col == 1) {
                                    LibraryCluster(group, apps, title, slot) { expand(group) }
                                } else {
                                    FeaturedIcon(group.key, tile, apps, title, drag, slot, open, edit)
                                }
                            }
                            if (tiles.size == 1) Spacer(Modifier.weight(1f))
                        }
                    }
                }
                Row(Modifier.fillMaxWidth().heightIn(min = Ui.target).testTag("category-title:${group.key}").clickable(role = Role.Button,
                    onClickLabel = "Open category") { expand(group) }.padding(horizontal = Ui.space2),
                    verticalAlignment = Alignment.CenterVertically) {
                    Text(group.title, Modifier.weight(1f), fontFamily = ObservatoryTitle, fontWeight = FontWeight.SemiBold,
                        fontSize = Ui.textTitle, color = Ui.ink)
                    Spacer(Modifier.width(4.dp))
                    OpenArrow(Modifier.size(12.dp), Ui.faint)
                }
            }
        }
    }
}

@Composable internal fun ExpandedLibraryCategory(group: DrawerGroup, apps: Map<String, LaunchApp>,
    title: (Tile) -> String, open: (Tile) -> Unit, edit: (Tile) -> Unit, close: () -> Unit) {
    Dialog(onDismissRequest = close) {
        val shape = RoundedCornerShape(Ui.radiusCard)
        Column(Modifier.fillMaxWidth().heightIn(max = 480.dp).clip(shape)
            .background(Brush.verticalGradient(listOf(Ui.raised, Ui.night)))
            .border(1.dp, Ui.edge, shape).pointerInput(group.key) {
                var distance = 0f
                detectHorizontalDragGestures(onDragStart = { distance = 0f },
                    onDragEnd = { if (distance > 56.dp.toPx()) close() }) { _, delta -> distance += delta }
            }.padding(Ui.space3)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(group.title, Modifier.weight(1f).semantics { heading() }, fontFamily = ObservatoryTitle,
                    fontSize = Ui.textSection, fontWeight = TitleWeight, color = Ui.ink)
                TextButton(onClick = close) { Text("Done") }
            }
            LazyVerticalGrid(GridCells.Adaptive(74.dp), Modifier.testTag("category-members"),
                verticalArrangement = Arrangement.spacedBy(Ui.space2)) {
                items(group.tiles, key = { it.key }) { tile ->
                    Column(Modifier.testTag("tile:" + tile.key).combinedClickable(role = Role.Button,
                        onClickLabel = "Open " + title(tile), onClick = { open(tile) },
                        onLongClickLabel = "App options", onLongClick = { edit(tile) }).padding(4.dp),
                        horizontalAlignment = Alignment.CenterHorizontally) {
                        LibraryIcon(tile, apps, title, 42.dp)
                        Text(title(tile), style = AppLabel, color = Ui.ink, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        }
    }
}

@Composable private fun FeaturedIcon(groupKey: String, tile: Tile, apps: Map<String, LaunchApp>, title: (Tile) -> String,
    drag: LauncherDrag, modifier: Modifier, open: (Tile) -> Unit, edit: (Tile) -> Unit) {
    val cell = remember(tile.key) { Any() }
    DisposableEffect(cell) { onDispose { drag.drawerCoordinates.remove(cell) } }
    Box(modifier.onGloballyPositioned { drag.drawerCoordinates[cell] = tile to it }
        .testTag("featured:$groupKey:${tile.key}").clickable(role = Role.Button) { open(tile) }.semantics {
            contentDescription = title(tile)
            onLongClick(label = "App options") { edit(tile); true }
        }, contentAlignment = Alignment.Center) { LibraryIcon(tile, apps, title, 42.dp) }
}

@Composable private fun LibraryCluster(group: DrawerGroup, apps: Map<String, LaunchApp>, title: (Tile) -> String,
    modifier: Modifier, expand: () -> Unit) {
    val icons = group.tiles.drop(3).take(4)
    Box(modifier.testTag("expand:${group.key}").clickable(role = Role.Button, onClick = expand)
        .semantics { contentDescription = "Open ${group.title}, ${group.tiles.size} items" },
        contentAlignment = Alignment.Center) {
        Column(Modifier.background(Ui.sky.copy(alpha = .72f), RoundedCornerShape(10.dp)).padding(4.dp),
            verticalArrangement = Arrangement.spacedBy(2.dp)) {
            repeat(2) { row -> Row(horizontalArrangement = Arrangement.spacedBy(2.dp)) {
                repeat(2) { col ->
                    val tile = icons.getOrNull(row * 2 + col)
                    if (tile != null) LibraryIcon(tile, apps, title, 15.dp)
                    else Spacer(Modifier.size(15.dp).background(Ui.raised, RoundedCornerShape(4.dp)))
                }
            } }
        }
    }
}

@Composable private fun LibraryIcon(tile: Tile, apps: Map<String, LaunchApp>, title: (Tile) -> String, size: Dp) {
    val app = apps[tile.key]
    if (app != null) Image(app.icon.asImageBitmap(), null, Modifier.size(size))
    else DashboardGlyph(title(tile), tile.target, Modifier.size(size).clearAndSetSemantics {})
}
