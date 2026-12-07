package io.github.pattern_house_creative.rhythm.launcher

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.delay

/** A page that takes longer than this says that something goes on. */
internal const val LATE_MS = 700L

/** What a page is called while it opens. */
internal val ReaderPage.name get() = title.ifBlank { "Dashboard" }

/**
 * In front of a page until it has drawn: what grew out of Home's card ([Growth]), or the page's name when it comes from
 * somewhere else. It says nothing about the household. After [LATE_MS] from [since] a small ring turns at its foot, and
 * stands when [still].
 */
@Composable
internal fun PageCover(page: ReaderPage, grown: Growth?, since: Long, still: Boolean) {
    var late by remember(since) { mutableStateOf(false) }
    LaunchedEffect(since) { delay(LATE_MS - (android.os.SystemClock.uptimeMillis() - since)); late = true }
    // Turned since, the picture is of another screen.
    val way = LocalConfiguration.current.orientation
    val grew = remember(grown) { way }
    // It takes the touches: the page behind it may not be the one seen.
    Box(Modifier.fillMaxSize().background(Ui.night).pointerInput(Unit) { }.testTag("page-cover").semantics {
        contentDescription = "Opening ${page.name}"
        liveRegion = LiveRegionMode.Polite
    }, contentAlignment = Alignment.Center) {
        if (grown?.pictured == true && way == grew) Canvas(Modifier.fillMaxSize().clipToBounds()) {
            drawIntoCanvas { canvas ->
                canvas.save()
                canvas.translate(-grown.box.left, -grown.box.top)
                grown.draw(canvas.nativeCanvas, 1f)
                canvas.restore()
            }
        } else Text(page.name, style = PageName, maxLines = PAGE_NAME_LINES, overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(PAGE_NAME_INSET).clearAndSetSemantics { })
        if (late) {
            val seen = remember { Animatable(if (still) 1f else 0f) }
            LaunchedEffect(Unit) { seen.animateTo(1f, tween(Ui.calm, easing = ObservatoryEase)) }
            Box(Modifier.align(Alignment.BottomCenter).padding(bottom = Ui.space6).graphicsLayer { alpha = seen.value }
                .background(Ui.night.copy(alpha = .72f), CircleShape).padding(Ui.space2).testTag("page-late")) {
                if (still) CircularProgressIndicator({ .3f }, Modifier.size(22.dp), color = Ui.mint, trackColor = Ui.line, strokeWidth = 2.dp)
                else CircularProgressIndicator(Modifier.size(22.dp), color = Ui.mint, trackColor = Ui.line, strokeWidth = 2.dp)
            }
        }
    }
}

/** Access was refused: said here until Home is there, which says it too. */
@Composable
internal fun PageRefused(words: String) = Box(Modifier.fillMaxSize().background(Ui.night).padding(Ui.space6), contentAlignment = Alignment.Center) {
    Text(words, fontSize = Ui.textLead, lineHeight = 22.sp, color = Ui.ink, textAlign = TextAlign.Center)
}

/** A page that could not open says why, with what to do about it on a second line of [words]: ask again, or go Home. */
@Composable
internal fun PageFailure(words: String, retry: () -> Unit, home: () -> Unit) =
    Column(Modifier.fillMaxSize().background(Ui.night).pointerInput(Unit) { }.padding(Ui.space6).testTag("page-failure"),
        horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
        Column(Modifier.semantics(mergeDescendants = true) { liveRegion = LiveRegionMode.Polite }, horizontalAlignment = Alignment.CenterHorizontally) {
            Text(words.substringBefore('\n'), fontSize = Ui.textLead, lineHeight = 22.sp, color = Ui.ink, textAlign = TextAlign.Center)
            words.substringAfter('\n', "").takeIf { it.isNotEmpty() }?.let {
                Text(it, fontSize = Ui.textSmall, lineHeight = 18.sp, color = Ui.soft, textAlign = TextAlign.Center, modifier = Modifier.padding(top = Ui.space1))
            }
        }
        Row(Modifier.padding(top = Ui.space2), horizontalArrangement = Arrangement.spacedBy(Ui.space2)) {
            TextButton(onClick = retry) { Text("Try again", fontSize = Ui.textBody) }
            TextButton(onClick = home) { Text("Return to Home", fontSize = Ui.textBody) }
        }
    }
