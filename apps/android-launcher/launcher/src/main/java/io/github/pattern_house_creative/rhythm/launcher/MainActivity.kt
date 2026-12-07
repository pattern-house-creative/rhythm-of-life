package io.github.pattern_house_creative.rhythm.launcher

import android.content.*
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.*
import androidx.activity.enableEdgeToEdge
import androidx.activity.SystemBarStyle
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.foundation.*
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.animation.*
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.tween
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.grid.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.Alignment
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.zIndex
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import kotlinx.coroutines.*
import kotlin.math.sin

/** Where a removed Home pin was, for Undo: its page, its place on that page, and whether it was alone there. */
internal data class HomeRemoval(val tile:Tile,val page:Int,val index:Int,val alone:Boolean)
class MainActivity : ComponentActivity() {
    internal var widgetResult by mutableStateOf<Int?>(null)
    @Deprecated("AppWidgetHost delivers configuration through Activity")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == WIDGET_CONFIG) widgetResult = resultCode
    }
    /** The motion between this Home and the pages it opens. */
    internal lateinit var motion: HomeMotion
        private set
    private var homeSignal by mutableIntStateOf(0)
    private var homeAgain by mutableIntStateOf(0)
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState); enableEdgeToEdge(statusBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT), navigationBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT))
        // Home keeps its saved page geometry behind the search keyboard. The drawer and reader apply their own insets.
        if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.R) {
            window.setSoftInputMode(android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_NOTHING)
        }
        OpenPages.follow(this)
        // Owner-authorized: screenshots and system captures of the launcher are allowed.
        setContent { MaterialTheme(typography = ObservatoryTypography, colorScheme = ObservatoryColors) {
                CompositionLocalProvider(LocalContentColor provides Ui.ink, LocalOpenPlaces provides motion.places) { Launcher(homeSignal, homeAgain) }
            } }
        motion = HomeMotion(this)
    }
    override fun onEnterAnimationComplete() { super.onEnterAnimationComplete(); motion.seen() }
    // A gesture can resume Home before Android delivers its HOME intent. A fresh touch on Home
    // makes a subsequent Home press deliberate again, even if our activity never stopped.
    private var returning = true
    override fun onUserLeaveHint() { super.onUserLeaveHint(); returning = true }
    override fun onStop() { returning = true; super.onStop() }
    override fun dispatchTouchEvent(event: android.view.MotionEvent): Boolean {
        if (event.actionMasked == android.view.MotionEvent.ACTION_DOWN && hasWindowFocus()) returning = false
        motion.touched(event)
        return super.dispatchTouchEvent(event)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        // A page went back to Home as it was left (ReaderActivity): nothing on it closes.
        if (intent.getBooleanExtra(BACK, false)) return
        // Home pressed while Home is already showing returns to the first page; coming back from an app keeps the page.
        if (intent.action != Intent.ACTION_MAIN || !intent.hasCategory(Intent.CATEGORY_HOME)) return
        if (!returning && hasWindowFocus() && intent.flags and Intent.FLAG_ACTIVITY_BROUGHT_TO_FRONT == 0) homeAgain++
        returning = false
        homeSignal++
    }
    internal companion object { const val BACK = "home.back" }
}
/** Under Home's title once the household refused this phone: a button to where it is connected. */
internal const val CONNECT_AGAIN = "$ACCESS_LOST · Connect\u00A0again"
private val connectAgain = buildAnnotatedString {
    append("$ACCESS_LOST · ")
    withStyle(SpanStyle(color = Ui.mint, fontWeight = FontWeight.Medium)) { append("Connect\u00A0again") }
}
internal const val INSIGHT_LOST = "Connect your household to see insights"
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun Launcher(homeSignal: Int, homeAgain: Int = 0) {
    val context = LocalContext.current
    val store = remember { LauncherStore(context) }
    var profile by remember { mutableStateOf(store.activeProfile) }
    var committed by remember { mutableStateOf(store.load()) }
    var measuredGrid by remember { mutableStateOf(HomeGridSize()) }
    val homeGrid by remember { derivedStateOf {
        if (measuredGrid.height > 0) measuredGrid.fit(committed) else measuredGrid
    } }
    val pageRows by remember { derivedStateOf { homeGrid.count } }
    val layout by remember { derivedStateOf { committed.fit(pageRows) } }
    var origin by remember { mutableStateOf(store.origin) }
    val client = remember(origin) { origin.takeIf { it.isNotEmpty() }?.let { HouseholdClient(it) } }
    var appRevision by remember { mutableIntStateOf(0) }
    var switching by remember { mutableStateOf(false) }
    var sessionError by remember { mutableStateOf("") }
    // Who the household says this phone is signed in as (HouseholdSignIn.kt), read while Settings > Household shows.
    var signedInAs by remember(origin) { mutableStateOf<String?>(null) }
    // Whether the household offers signing in: Open household sign-in and Sign out show only then. Kept from the last
    // answer while the household can't say, and false until it first does.
    var signInOffered by remember(origin) { mutableStateOf(false) }
    var householdNotice by remember { mutableStateOf("") }
    var appsReady by remember { mutableStateOf(false) }
    var previews by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    var apps by remember { mutableStateOf(emptyList<LaunchApp>()) }
    var household by remember(origin) { mutableStateOf<Household?>(null) }
    var searchPage by remember { mutableStateOf(SearchPage()) }
    var searchedWords by remember { mutableStateOf("") }
    // Keep the mounted cards and their action mode while Home verifies access again on return.
    // A missing capability value means the preview documents must be removed.
    // A cold start opens the cards with the last check's answer (LauncherStore.previewsLive), beside the new check, instead
    // of after it; each card checks the household itself, and the new check's answer replaces it.
    var previewActions by remember(origin) { mutableStateOf(store.previewsLive(origin)) }
    var query by remember { mutableStateOf("") }
    val found = if (searchedWords == query.trim()) searchPage.items else emptyList()
    var insight by remember { mutableStateOf<DailyInsight?>(null) }
    var insightState by remember { mutableStateOf("Connect your household") }
    var insightOpen by remember { mutableStateOf(false) }
    var insightRefresh by remember { mutableIntStateOf(0) }
    val searchFocus = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    val focus = LocalFocusManager.current
    val drawerScope=rememberCoroutineScope()
    val drawerMotion=remember { DrawerController(drawerScope) }
    var library by remember { mutableStateOf(false) }
    var categoryKey by remember { mutableStateOf<String?>(null) }
    val libraryScroll = rememberLazyGridState()
    val drawer by remember { derivedStateOf { drawerMotion.exposed } }
    var editHome by remember { mutableStateOf(false) }
    var undoHome by remember { mutableStateOf<HomeRemoval?>(null) }
    val dragState=remember { LauncherDrag() }
    val pager = rememberHomePager(profile) {
        (store.homeAnchor?.let(layout::pageOf) ?: 0).coerceAtLeast(0) to layout.pageCount
    }
    fun rememberPage(page: Int) {
        store.homeAnchor = layout.page(page).firstOrNull()?.key
    }
    SideEffect { dragState.currentPage={pager.page};dragState.pageRows={pageRows} }
    val drawerScroll=rememberLazyGridState()
    var alphabetical by remember { mutableStateOf(store.alphabeticalDrawer) }
    var sky by remember { mutableStateOf(false) }
    var settings by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    var settingsPage by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(SettingsPage.ROOT) }
    var settingsFromDrawer by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    fun showSettings(page: SettingsPage = SettingsPage.ROOT, fromDrawer: Boolean = false) {
        settingsPage = page; settingsFromDrawer = fromDrawer; settings = true
    }
    var folderEditing by remember { mutableStateOf(false) }
    var selected by remember { mutableStateOf<Tile?>(null) }
    var status by remember { mutableStateOf("") }
    var visible by remember { mutableStateOf(false) }
    var online by remember { mutableStateOf(true) }
    var searchRequest by remember(query, client, visible, online) { mutableIntStateOf(0) }
    var searching by remember(query, client, visible, online) { mutableStateOf(false) }
    var searchFailed by remember(query, client, visible, online) { mutableStateOf(false) }
    val activity = androidx.activity.compose.LocalActivity.current as MainActivity
    val measurer = androidx.compose.ui.text.rememberTextMeasurer(1)
    /** [from] is what was tapped on Home: the page grows out of it. */
    fun openReader(url: String, title: String, from: Tile? = null) {
        val page = ReaderPage(origin, url, title)
        // The dashboard's first reads go out with the tap, before the reader's activity and WebView exist (EarlyReads).
        // A page that waits in Recents comes back as it was left and reads for itself.
        if (origin.isNotEmpty() && !OpenPages.isLoaded(page)) EarlyReads.start(origin, EarlyReads.planFor(origin, url))
        val moves = activity.motion.open(page, from) { width ->
            measurer.measure(page.name, PageName, TextOverflow.Ellipsis, maxLines = PAGE_NAME_LINES,
                constraints = androidx.compose.ui.unit.Constraints(maxWidth = width.coerceAtLeast(1)))
        }
        try { OpenPages.show(context, page, if (moves || keepsStill(context)) OpenPages.inPlace(activity.window.decorView) else null) }
        catch (_: RuntimeException) { activity.motion.empty(); status = "The reader couldn’t open" }
    }
    fun localHour() = java.time.ZonedDateTime.now().truncatedTo(java.time.temporal.ChronoUnit.HOURS)
    var rotationHour by remember { mutableStateOf(localHour()) }
    var refresh by remember { mutableIntStateOf(0) }
    var still by remember { mutableStateOf(store.still) }
    var iconStyle by remember { mutableStateOf(store.iconStyle) }
    val appsByKey = remember(apps) { apps.associateBy { it.tile.key } }
    val owner = LocalLifecycleOwner.current
    var preferenceRevision by remember { mutableIntStateOf(0) }
    var captureOpen by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    var widgetProviders by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    var widgetReplacement by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf<String?>(null) }
    fun openPicker(widgets: Boolean = false, replace: String? = null) {
        widgetReplacement = replace
        widgetProviders = widgets
        previews = true
    }
    val host = remember { android.appwidget.AppWidgetHost(context, 1081) }
    val widgetManager = remember { android.appwidget.AppWidgetManager.getInstance(context) }
    val notices by LauncherNotifications.notices.collectAsState()
    var categories by remember { mutableStateOf(store.categories) }
    var overrides by remember { mutableStateOf(store.overrides) }
    var gesture by remember { mutableStateOf(store.doubleTap) }
    var indicators by remember { mutableStateOf(store.indicators) }
    fun reloadPreferences() {
        val restoredLayout = store.load()
        if (restoredLayout != committed || profile != store.activeProfile) {
            profile = store.activeProfile
            committed = restoredLayout
            undoHome = null
            selected = null
            pager.count = layout.pageCount
            pager.snap(store.homeAnchor?.let(layout::pageOf)?.coerceAtLeast(0) ?: 0)
        }
        alphabetical = store.alphabeticalDrawer; still = store.still; iconStyle = store.iconStyle
        categories = store.categories; overrides = store.overrides; gesture = store.doubleTap; indicators = store.indicators
        preferenceRevision++
    }
    fun accessLost() {
        client?.clearDiscovery()
        store.forgetPreviews()
        previewActions = null
        insight = null; insightOpen = false; household = null; searchPage = SearchPage()
        OpenPages.closeAll(context, keepSignIn = true)
        status = CONNECT_AGAIN; insightState = INSIGHT_LOST
    }
    // The reader found household access lost: Home forgets what it loaded and says so, as it does for its own reads.
    val readerAccessLoss by ReaderEvents.accessLost.collectAsState()
    var seenAccessLoss by remember { mutableIntStateOf(ReaderEvents.accessLost.value) }
    LaunchedEffect(readerAccessLoss) { if (readerAccessLoss != seenAccessLoss) { seenAccessLoss = readerAccessLoss; accessLost() } }
    DisposableEffect(context) {
        val unregister = observeApps(context) { appRevision++ }
        onDispose { unregister() }
    }
    DisposableEffect(context, visible) {
        val registered = visible
        val clock = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) {
                rotationHour = localHour()
            }
        }
        if (registered) {
            rotationHour = localHour()
            context.registerReceiver(clock, IntentFilter().apply {
                addAction(Intent.ACTION_TIME_TICK)
                addAction(Intent.ACTION_TIME_CHANGED)
                addAction(Intent.ACTION_TIMEZONE_CHANGED)
            })
        }
        onDispose { if (registered) context.unregisterReceiver(clock) }
    }
    DisposableEffect(context, client) {
        val manager = context.getSystemService(android.net.ConnectivityManager::class.java)
        val handler = android.os.Handler(android.os.Looper.getMainLooper())
        val callback = object : android.net.ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: android.net.Network) { handler.post { online = true } }
            override fun onLost(network: android.net.Network) { handler.post {
                online = manager.activeNetwork != null
                if (!online) { previewActions = null; client?.clearDiscovery(); insight = null; insightOpen = false; household = null; searchPage = SearchPage(); status = "Offline · you can still open apps" }
            } }
        }
        online = manager.activeNetwork != null
        manager.registerDefaultNetworkCallback(callback)
        onDispose { manager.unregisterNetworkCallback(callback) }
    }
    // Only an edit commits page boundaries. A shorter window can display extra pages temporarily.
    fun save(next: HomeLayout) {
        val sameSlots = next.breaks == layout.breaks && next.tiles.map { it.key } == layout.tiles.map { it.key } &&
            next.tiles.zip(layout.tiles).all { (a, b) -> a.span == b.span && a.rows == b.rows }
        committed = if (sameSlots) next.copy(breaks = committed.breaks) else next.fit(pageRows)
        store.save(committed)
        pager.count = layout.pageCount
        if (!sameSlots || dragState.moving) rememberPage(pager.page.coerceAtMost(pager.count - 1))
    }
    LaunchedEffect(pageRows, profile) {
        if (pageRows <= 0) return@LaunchedEffect
        // Migrate the pre-page format once. Current layouts already contain intentional page boundaries.
        if (store.needsPageMigration()) { committed = layout; store.save(committed) }
        pager.count = layout.pageCount
        val anchored = store.homeAnchor?.let(layout::pageOf) ?: -1
        pager.snap(if (anchored >= 0) anchored else pager.page)
    }
    fun widgetOptions(info: android.appwidget.AppWidgetProviderInfo) =
        widgetSpan(info, dragState.cellWidth, dragState.rowStep, pageRows)
    val picker = rememberWidgetPicker(activity, host, add = { id, info ->
        val bounds = widgetOptions(info)
        val previous = layout.tiles.find { it.target == widgetReplacement && it.kind == TileKind.WIDGET }
        val fits = bounds != null && (previous != null || layout.tiles.size < HOME_LIMIT)
        if (fits) {
            val widget = Tile(TileKind.WIDGET, id.toString(), info.loadLabel(context.packageManager).toString(),
                width = bounds.width, height = bounds.height)
            if (previous != null) save(layout.replace(previous, widget)) else run {
                // Give the widget a new page if its default span cannot fit alongside existing pins.
                save(layout.add(widget, pageRows, pager.page))
            }
            pager.go(layout.pageOf(widget.key)); selected = null; widgetProviders = false; settings = false
        }
        widgetReplacement = null
        fits
    }, message = { status = it })
    DisposableEffect(host, visible) {
        if (visible) runCatching { host.startListening() }
        onDispose { if (visible) runCatching { host.stopListening() } }
    }
    LaunchedEffect(layout, undoHome, preferenceRevision) {
        // Only retire previously committed IDs. Android may have newly allocated an ID for a picker in flight.
        val retained = store.profiles().values.flatMap { it.tiles }.filter { it.kind == TileKind.WIDGET }
            .mapNotNull { it.target.toIntOrNull() }.toMutableSet()
        undoHome?.tile?.takeIf { it.kind == TileKind.WIDGET }?.target?.toIntOrNull()?.let(retained::add)
        store.retireWidgets(retained, host)
    }
    fun showPreview(id:String) {
        store.allowPreview(id);save(layout.showPreview(id,pageRows,pager.page))
        layout.pageOf("DASHBOARD:$id").takeIf { it>=0 }?.let(pager::go)
    }
    fun addHome(tile:Tile) { save(layout.add(tile,pageRows));layout.pageOf(tile.key).takeIf { it>=0 }?.let(pager::go) }
    fun removeHome(tile:Tile) {
        val page=layout.pageOf(tile.key)
        if(page<0)return
        val tiles=layout.page(page)
        if(tile.kind==TileKind.PREVIEW || tile.kind==TileKind.DASHBOARD)store.recordPreviewRemoval(tile.target)
        save(layout.removeHome(tile.key));undoHome=HomeRemoval(tile,page,tiles.indexOfFirst { it.key==tile.key },tiles.size==1);selected=null
    }
    fun undoRemoval() {
        val removed=undoHome ?: return
        if(layout.tiles.none { it.key==removed.tile.key }) {
            if(layout.tiles.size>=HOME_LIMIT) {status="Home is full; make room before restoring this item";return}
            if(removed.tile.kind==TileKind.PREVIEW)store.allowPreview(removed.tile.target)
            save(layout.placeHome(removed.tile,removed.page,removed.index,newPage=removed.alone))
            layout.pageOf(removed.tile.key).takeIf { it>=0 }?.let(pager::go)
        }
        undoHome=null
    }
    fun moveTile(next:HomeLayout,key:String) { save(next);layout.pageOf(key).takeIf { it>=0 }?.let(pager::go) }
    LaunchedEffect(undoHome) { if(undoHome!=null){delay(8000);undoHome=null} }
    fun edit(tile:Tile) { keyboard?.hide();focus.clearFocus();folderEditing=tile.kind == TileKind.FOLDER;selected=tile }
    fun close() { captureOpen=false; widgetProviders=false; drawerMotion.snapClosed();dragState.cancel(); editHome=false;insightOpen = false; keyboard?.hide(); focus.clearFocus(); query = ""; selected = null; settings = false; previews = false }
    LaunchedEffect(homeSignal) { if (homeSignal > 0) close() }
    LaunchedEffect(homeAgain) { if (homeAgain > 0) pager.go(0) }
    // Pages left behind by a removal or an ended drag fold back to the last real page.
    val availablePages = layout.pageCount + if (dragState.tile != null) 1 else 0
    SideEffect {
        pager.count = availablePages.coerceAtLeast(1)
        pager.onChoose = { page -> if (dragState.tile == null && page < layout.pageCount) rememberPage(page) }
    }
    LaunchedEffect(pager.count) { if (pager.page >= pager.count) pager.go(pager.count - 1) }
    DisposableEffect(owner, client) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) { visible = true; refresh++; LauncherNotifications.refresh() }
            if (event == Lifecycle.Event.ON_PAUSE) {
                drawerMotion.snapClosed();dragState.cancel();editHome=false;visible = false; insight = null; insightOpen = false; searchPage = SearchPage()
                // Dashboard previews keep their own access checks. Refresh the sky before showing its titles again.
                household = household?.copy(stars = emptyList(), links = emptyList(), coverage = "Loading the household sky.")
                searchRequest = 0
            }
        }
        owner.lifecycle.addObserver(observer)
        visible = owner.lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }
    LaunchedEffect(refresh, appRevision, visible, iconStyle) {
        if (!visible) return@LaunchedEffect
        val listing = withContext(Dispatchers.IO) { listApps(context, iconStyle) }
        apps = listing.apps
        if (!store.initialized && apps.isNotEmpty()) save(HomeLayout(apps.take(8).map { it.tile }, apps.take(6).map { it.tile }))
        appsReady = true
        // Apps and their labels show at once; icons not yet drawn in this process fill in, Home and dock first.
        drawIcons(context, listing, (layout.dock + layout.tiles).mapTo(HashSet()) { it.key }) { apps = it }
    }
    LaunchedEffect(household, appsReady, origin) {
        val loaded = household
        if (appsReady && loaded?.previewsReady == true) committed = store.initialPreviews(committed, loaded.dashboards.map { it.id })
    }
    // As Home first starts, the previews on its page ask for their first reads beside the household's own, so a card's
    // data is on its way before its WebView exists (EarlyReads). Once per process: a return keeps its previews' pages.
    // After Home's first frame, so their connections never hold up what the person sees first.
    LaunchedEffect(origin, pageRows > 0) {
        if (origin.isEmpty() || pageRows <= 0) return@LaunchedEffect
        withFrameNanos { }
        // Previews opened with the last check's answer have asked for their own reads as Home drew (RestrictedWeb), and
        // may have taken them already: asked again here, they would be read twice.
        if (!EarlyReads.firstHome() || previewActions != null) return@LaunchedEffect
        val shown = layout.page(pager.page.coerceIn(0, maxOf(0, layout.pageCount - 1)))
        shown.mapNotNull { tile ->
            val board = when (tile.kind) {
                TileKind.PREVIEW -> tile
                TileKind.STACK -> tile.currentMember?.let { Tile(TileKind.PREVIEW, it) }
                else -> null
            }
            board?.let { runCatching { EarlyReads.planFor(origin, webDestination(origin, it, true)) }.getOrNull() }
        }.distinctBy { it.page }.forEach { EarlyReads.start(origin, it) }
    }
    LaunchedEffect(origin, visible, refresh, online) {
        if (client == null || !online) { previewActions = null; household = null; return@LaunchedEffect }
        if (!visible) return@LaunchedEffect
        while (isActive) {
            // Lost access stays said, with its way out, until the household lets this phone in again.
            if (household == null && status != CONNECT_AGAIN) status = "Connecting to household…"
            try {
                val loaded = client.load { dashboards ->
                    previewActions = dashboards.previewActions
                    store.rememberPreviews(origin, dashboards.previewActions)
                    if (household == null) household = dashboards
                    status = dashboards.warning
                }
                previewActions = loaded.previewActions; household = loaded; status = loaded.warning
                store.rememberPreviews(origin, loaded.previewActions)
            }
            catch (e: CancellationException) { throw e }
            catch (_: HouseholdAccessDenied) { accessLost() }
            catch (e: Exception) { previewActions = null; client.clearDiscovery(unreachable = e is java.io.IOException); household = null; status = "Household unavailable · you can still open apps" }
            delay(60_000)
        }
    }
    DrawerKeyboardEffects(drawerMotion,!library,searchFocus,drawerScroll,{keyboard?.show()},{keyboard?.hide()},
        {query="";library=false;categoryKey=null;drawerMotion.horizontal=false;focus.clearFocus()})
    LaunchedEffect(drawer) {if(drawer)editHome=false}
    LaunchedEffect(origin,visible,online,refresh,insightRefresh) {
        insight=null; insightOpen=false
        insightState=when {
            origin.isBlank() -> "Connect your household"
            !online -> "Offline · reconnect for insights"
            status == CONNECT_AGAIN -> INSIGHT_LOST
            else -> "Loading your insight…"
        }
        if(origin.isBlank() || !visible || !online)return@LaunchedEffect
        while(isActive) {
            try {
                val current = client ?: return@LaunchedEffect
                val generation = current.accessGeneration
                val result = currentDailyInsight(current.insights(), System.currentTimeMillis())
                if (generation == current.accessGeneration) insight = result
                insightState=if(status==CONNECT_AGAIN)INSIGHT_LOST else "No current insight available"
            } catch(e:CancellationException) { throw e }
            catch(e:HouseholdAccessDenied) {
                accessLost();break
            } catch(_:Exception) {
                insight=null;insightOpen=false;insightState="Daily insight unavailable"
            }
            delay(60_000)
        }
    }
    LaunchedEffect(query, client, visible, online, searchRequest) {
        if (searchRequest == 0) {
            searchPage = SearchPage()
            searchedWords = ""
        }
        if (query.isBlank() || origin.isBlank() || !visible || !online) return@LaunchedEffect
        val current = client ?: return@LaunchedEffect
        val generation = current.accessGeneration
        searching = true
        searchFailed = false
        try {
            if (searchRequest == 0) delay(350)
            val result = current.search(query, searchPage.next)
            if (generation == current.accessGeneration) {
                searchPage = searchPage.append(result)
                searchedWords = query.trim()
            }
        }
        catch (e: CancellationException) { throw e }
        catch (_: HouseholdAccessDenied) { accessLost() }
        catch (_: Exception) { if (generation == current.accessGeneration) searchFailed = true }
        finally { searching = false }
    }
    fun title(tile: Tile): String = if (tile.kind == TileKind.WIDGET || tile.kind == TileKind.FOLDER) tile.label.ifBlank { "Folder" }
        else if (tile.kind == TileKind.STACK) household?.dashboards?.find { it.id == tile.currentMember }?.title ?: "Dashboard stack"
        else if (tile.kind == TileKind.APP) appsByKey[tile.key]?.title ?: "App unavailable"
        else if (tile.target == BUILTIN_GLUCOSE) "Glucose"
        else (found + household?.dashboards.orEmpty() + household?.stars.orEmpty()).find { it.id == tile.target }?.title
            ?: if (tile.kind == TileKind.STAR) "Rhythm star" else "Dashboard"
    fun open(tile: Tile) {
        drawerMotion.snapClosed();query="";keyboard?.hide();focus.clearFocus()
        if (tile.kind == TileKind.FOLDER) { folderEditing = false; selected = tile; return }
        if (tile.kind == TileKind.WIDGET) { edit(tile); return }
        if (tile.kind == TileKind.APP) {
            try {
                launchInstalled(context, tile.target, appsByKey[tile.key])
            }
            catch (_: Exception) { status = "This app couldn’t open"; refresh++ }
        } else if (origin.isEmpty()) showSettings(SettingsPage.HOUSEHOLD) else openReader(webDestination(origin, if (tile.kind == TileKind.STACK) Tile(TileKind.DASHBOARD, tile.currentMember ?: return) else tile), title(tile), tile)
    }
    BackHandler {
        when {
            dragState.tile != null -> dragState.cancel()
            insightOpen -> insightOpen = false
            captureOpen -> captureOpen = false
            previews -> previews = false
            settings -> settings = false
            selected != null -> selected = null
            drawer && library && query.isNotEmpty() -> { query = ""; keyboard?.hide(); focus.clearFocus() }
            drawer && library && categoryKey != null -> categoryKey = null
            drawer -> drawerMotion.request(false)
            sky -> sky = false
        }
    }
    val systemStill = android.provider.Settings.Global.getFloat(context.contentResolver,
        android.provider.Settings.Global.ANIMATOR_DURATION_SCALE, 1f) == 0f
    SideEffect {drawerMotion.reduced=still || systemStill;pager.reduced=still || systemStill}
    val skyGraph = rememberHouseholdSky(household)
    val homeInsets=WindowInsets.systemBars.union(WindowInsets.displayCutout)
    val results=remember(apps,query,household,found) {
        (apps.filter { it.title.contains(query.trim(),true) }.sortedBy { when { it.title.equals(query.trim(),true) -> 0; it.title.startsWith(query.trim(),true) -> 1; else -> 2 } }.map { it.tile } +
            (household?.builtins.orEmpty()+household?.dashboards.orEmpty()).filter { it.title.contains(query.trim(),true) }.map { Tile(TileKind.DASHBOARD,it.id) } +
            (if(query.isBlank())household?.stars.orEmpty() else found).map {
                Tile(if (it.dashboard) TileKind.DASHBOARD else TileKind.STAR, it.id)
            }).distinctBy { it.key }
    }
    val drawerTitles = remember(alphabetical, results, apps, household, found) {
        if (alphabetical) results.associate { it.key to title(it) } else emptyMap()
    }
    // A page's height is Home's column without the insight bar and the search handle, with the sky folded
    // away and with room for one status line whether or not one shows.
    var homeHeight by remember { mutableIntStateOf(0) }
    var insightHeight by remember { mutableIntStateOf(0) }
    val density = LocalDensity.current
    var shortcutResults by remember { mutableStateOf(emptyList<android.content.pm.ShortcutInfo>()) }
    LaunchedEffect(drawer, query.isNotBlank(), refresh, appRevision) {
        shortcutResults = emptyList()
        if (drawer && query.isNotBlank()) shortcutResults = withContext(Dispatchers.IO) { queryShortcuts(context) }
    }
    var suggestions by remember { mutableStateOf(emptyList<Tile>()) }
    val groupedDrawer = categories || library
    LaunchedEffect(groupedDrawer, drawer, refresh, appRevision, appsReady) {
        suggestions = if (groupedDrawer && drawer && appsReady) withContext(Dispatchers.IO) { suggestedApps(context, apps) } else emptyList()
    }
    val groups = remember(query, results, found, groupedDrawer, overrides, suggestions, apps) {
        when {
            query.isNotBlank() -> searchGroups(results, found.associate { it.id to it.type })
            groupedDrawer -> drawerGroups(apps, results, overrides, suggestions)
            else -> emptyList()
        }
    }
    val libraryGroup = groups.firstOrNull { it.key == categoryKey }
    val commands = remember(query, shortcutResults, apps) {
        commandMatches(query, shortcutResults, apps, context) { ok ->
            if (ok) close() else status = "Command unavailable"
        }
    }
    val measureHome = visible && !drawer && !settings && selected == null && WindowInsets.ime.getBottom(density) == 0
    LaunchedEffect(homeHeight, insightHeight, measureHome, density) {
        if (!measureHome || homeHeight <= 0 || insightHeight <= 0) return@LaunchedEffect
        val pagePx = homeHeight - insightHeight
        val gridHeight = with(density) { pagePx.toDp().value }
        measuredGrid = HomeGridSize(height = gridHeight, fontScale = density.fontScale)
    }
    val availableDashboards = household?.builtins.orEmpty() + household?.dashboards.orEmpty()
    fun prepareLibrary() {
        drawerMotion.horizontal = true; library = true; categoryKey = null; libraryScroll.requestScrollToItem(0); query = ""; keyboard?.hide(); focus.clearFocus()
        drawerScroll.requestScrollToItem(0)
    }
    fun openLibrary() { prepareLibrary(); drawerMotion.request(true) }
    val rootGestures=launcherGestures(dragState,visible && !previews && !settings && !captureOpen && selected==null && !insightOpen,
        drawerMotion,{!drawerScroll.canScrollBackward},results,pager,!sky && !drawer,layout,{save(it)},::edit,{openPicker()},
        {drawerMotion.snapClosed(false);keyboard?.hide();focus.clearFocus()},{drawerMotion.request(true)}, ::prepareLibrary, library, onDoubleTap = {
            when (gesture) {
                "Search" -> drawerMotion.request(true)
                "Quick capture" -> captureOpen = true
                "Settings" -> showSettings()
            }
        }, cycleStack = { tile, direction -> save(layout.replace(tile, tile.cycle(direction))) })
    BoxWithConstraints(Modifier.fillMaxSize().testTag("launcher-root").background(SkyArt.top).onGloballyPositioned { dragState.root=it.boundsInRoot() }.then(rootGestures)) {
        val revealHeight=skyRevealDp(maxHeight.value).dp
        AmbientSky(skyGraph, household?.links.orEmpty(), still || systemStill, visible && (!drawer || drawerMotion.settledOpen), sky)
        Column(Modifier.fillMaxSize().windowInsetsPadding(homeInsets)
            .then(if(selected?.kind in setOf(TileKind.FOLDER, TileKind.STACK))Modifier.clearAndSetSemantics{} else Modifier)) {
            Row(Modifier.fillMaxWidth().padding(start=Ui.space4,end=Ui.space1).heightIn(min=52.dp), verticalAlignment = Alignment.CenterVertically) {
                RhythmGlyph(Modifier.size(16.dp))
                Spacer(Modifier.width(Ui.space2))
                // Lost access is a button as tall as the header, to where the household is connected.
                Column(Modifier.weight(1f).then(if (status != CONNECT_AGAIN) Modifier else Modifier.clip(RoundedCornerShape(Ui.radiusControl))
                    .clickable(role = Role.Button) { showSettings(SettingsPage.HOUSEHOLD) }.heightIn(min = Ui.target).testTag("connect-again")),
                    verticalArrangement = Arrangement.Center) {
                    Text("Rhythm OS", fontSize = Ui.textSection, fontFamily = ObservatoryTitle, fontWeight = FontWeight.SemiBold,
                        letterSpacing = (-.3).sp, color = Ui.ink, maxLines = 1)
                    if (status.isNotEmpty()) Text(if (status == CONNECT_AGAIN) connectAgain else AnnotatedString(status), color = Ui.soft, fontSize = Ui.textMeta, lineHeight = 16.sp,
                        maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite })
                }
                // While Home is being edited the same button reads Done and looks chosen, so the mode is never colour alone.
                TextButton(onClick = {if(editHome)editHome=false else sky=!sky},contentPadding=PaddingValues(horizontal=Ui.space3),
                    shape=RoundedCornerShape(Ui.radiusControl),
                    border=if(editHome)BorderStroke(1.dp,Ui.mintEdge) else null,
                    colors=ButtonDefaults.textButtonColors(containerColor=if(editHome)Ui.mintFill else Color.Transparent,contentColor=Ui.mint)) {
                    Text(if(editHome)"Done" else if(sky)"Less sky" else "More sky",fontSize=Ui.textSmall,fontWeight=FontWeight.Medium)
                }
                if (!drawer) IconButton(onClick = { drawerMotion.request(true) }, modifier = Modifier.size(Ui.target)
                    .testTag("swipe-search").semantics { contentDescription = "Open apps and search" }) { SearchGlyph() }
                IconButton(onClick = { showSettings() }, modifier = Modifier.size(Ui.target).semantics { contentDescription = "Settings" }) {
                    Canvas(Modifier.size(20.dp)) {
                        drawCircle(Ui.soft, size.width * .32f, style = Stroke(1.4.dp.toPx()))
                        drawCircle(Ui.soft, size.width * .09f)
                        repeat(8) { i ->
                            val angle = i * Math.PI / 4
                            val direction = Offset(kotlin.math.cos(angle).toFloat(), kotlin.math.sin(angle).toFloat())
                            drawLine(Ui.soft, center + direction * size.width * .34f, center + direction * size.width * .47f, 1.4.dp.toPx(), cap = androidx.compose.ui.graphics.StrokeCap.Round)
                        }
                    }
                }
            }
            Box(Modifier.weight(1f).fillMaxWidth().clipToBounds().onGloballyPositioned{drawerMotion.viewport=it.boundsInRoot()}) {
                // Home geometry remains stable throughout drawer entry, dragging and exit.
                Column(Modifier.fillMaxSize().onSizeChanged { homeHeight = it.height }.padding(horizontal=16.dp).graphicsLayer {
                    alpha=1f-drawerMotion.fraction
                    translationX=if(drawerMotion.horizontal) -drawerMotion.fraction*size.width else 0f
                }
                    .pointerInput(drawer){if(drawer)awaitPointerEventScope{while(true){val event=awaitPointerEvent(PointerEventPass.Initial);event.changes.forEach{it.consume()}}}}
                    .then(if(drawer)Modifier.clearAndSetSemantics{} else Modifier)) {
                    AnimatedSkyRegion(sky && !drawer && !(dragState.tile!=null && dragState.source==DragSource.DRAWER),
                        revealHeight,still || systemStill) {
                        SkyExplorer(household,skyGraph,still || systemStill,visible && sky && !drawer){open(it)}
                    }
                    Box(Modifier.weight(1f).fillMaxWidth()) {
                        val previewOrigin = origin.takeIf { it.isNotBlank() && online && previewActions != null }
                        HomePages(layout,pager,dragState,still || systemStill,previewOrigin,homeGrid,Modifier.fillMaxSize(),::openLibrary) { tile,cellModifier,inView ->
                            val page=layout.pageOf(tile.key)
                            val index=layout.tiles.indexOfFirst{it.key==tile.key}
                            if (tile.kind == TileKind.STACK && (tile.rotate || tile.smart != null) && inView && visible && !drawer && selected == null && !settings) {
                                LaunchedEffect(tile.key, tile.members, rotationHour) {
                                    val latest = layout.tiles.firstOrNull { it.key == tile.key && (it.rotate || it.smart != null) } ?: return@LaunchedEffect
                                    val next = latest.forContext(java.time.ZonedDateTime.now())
                                    if (next != latest) save(layout.replace(latest, next))
                                }
                            }
                            CompositionLocalProvider(LocalWidgetHost provides host, LocalOnHome provides inView) {
                            LauncherTile(tile,title(tile),appsByKey[tile.key],origin,
                                previewOrigin != null,online,cellModifier,
                                {if(editHome)edit(tile)else open(tile)},{edit(tile)},
                                if(index>0)({moveTile(layout.shift(tile.key,true,pageRows),tile.key)}) else null,
                                if(index>=0 && index<layout.tiles.lastIndex)({moveTile(layout.shift(tile.key,false,pageRows),tile.key)}) else null,
                                ::accessLost,
                                onRemove=if (tile.kind == TileKind.FOLDER || tile.kind == TileKind.STACK) null else ({removeHome(tile)}),editing=editHome,webActive={inView && previewActions != null && !drawerMotion.covered},
                                folderApps = appsByKey, supportsActions = previewActions == true,
                                noticeCount = if (indicators && visible) appsByKey[tile.key]?.let { notices[AppInstance(it.component.packageName, it.profile)]?.count } else null,
                                cycle = { direction -> save(layout.replace(tile, tile.cycle(direction))) },
                                pageMoves=buildList {
                                    if(page>0)add("Move to previous page" to {moveTile(layout.moveToPage(tile.key,page-1,pageRows),tile.key)})
                                    if(page<layout.pageCount-1 || layout.page(page).size>1)
                                        add("Move to next page" to {moveTile(layout.moveToPage(tile.key,page+1,pageRows),tile.key)})
                                }) }
                        }
                        if(layout.tiles.isEmpty()) Text("Swipe up for apps · hold empty space for previews",fontSize=Ui.textMeta,
                            color=Ui.soft,textAlign=TextAlign.Center,modifier=Modifier.align(Alignment.Center).padding(Ui.space6))
                    }
                    Box(Modifier.fillMaxWidth().onSizeChanged { insightHeight = it.height }) {
                        Box(Modifier.graphicsLayer{alpha=if(undoHome==null)1f else 0f}
                            .then(if(undoHome!=null)Modifier.clearAndSetSemantics{} else Modifier)) {
                            DailyInsightBar(insight,insightState){if(undoHome==null)insightOpen=true}
                        }
                        undoHome?.let {removed->
                            val shape=RoundedCornerShape(Ui.radiusCard)
                            Row(Modifier.matchParentSize().background(Ui.raised,shape).border(1.dp,Ui.line,shape)
                                .padding(start=Ui.space4,end=Ui.space1).semantics{liveRegion=LiveRegionMode.Polite},verticalAlignment=Alignment.CenterVertically) {
                                Text("Removed ${title(removed.tile)} from Home",fontSize=Ui.textMeta,lineHeight=16.sp,maxLines=2,
                                    overflow=TextOverflow.Ellipsis,color=Ui.ink,modifier=Modifier.weight(1f))
                                TextButton(onClick=::undoRemoval){Text("Undo",fontSize=Ui.textBody,fontWeight=FontWeight.SemiBold)}
                                IconButton(onClick={undoHome=null},modifier=Modifier.size(Ui.target).semantics{contentDescription="Dismiss removal notice"}){
                                    Canvas(Modifier.size(12.dp)) {
                                        val stroke=1.6.dp.toPx()
                                        drawLine(Ui.soft,Offset.Zero,Offset(size.width,size.height),stroke,androidx.compose.ui.graphics.StrokeCap.Round)
                                        drawLine(Ui.soft,Offset(size.width,0f),Offset(0f,size.height),stroke,androidx.compose.ui.graphics.StrokeCap.Round)
                                    }
                                }
                            }
                        }
                    }
                }
                DrawerSurface(drawerMotion) {
                    Column(Modifier.fillMaxSize().padding(horizontal=Ui.space2)
                        .drawerImePadding(homeInsets,drawerMotion).testTag("app-drawer").then(if(!drawer)Modifier.clearAndSetSemantics{} else Modifier)) {
                        Box(Modifier.fillMaxWidth().height(20.dp).testTag("drawer-handle")
                            .onGloballyPositioned{drawerMotion.header=it}
                            .semantics{contentDescription="Drag down to close apps"}
                            .clickable(onClickLabel="Close apps"){drawerMotion.request(false)},contentAlignment=Alignment.Center) {
                            Box(Modifier.width(36.dp).height(4.dp).background(Ui.faint,RoundedCornerShape(2.dp)))
                        }
                        if (library) {
                            Row(Modifier.fillMaxWidth().padding(horizontal = Ui.space2), verticalAlignment = Alignment.CenterVertically) {
                                Text("App library",
                                    Modifier.weight(1f).semantics { heading() }, fontFamily = ObservatoryTitle,
                                    fontSize = Ui.textPage, fontWeight = TitleWeight, color = Ui.ink)
                                if (categoryKey == null && query.isBlank()) TextButton(onClick = {
                                    keyboard?.hide(); showSettings(SettingsPage.CATEGORIES, fromDrawer = true)
                                }) { Text("Manage categories", fontSize = Ui.textBody) }
                            }
                        }
                        OutlinedTextField(query,{query=it.take(200)},singleLine=true,shape=RoundedCornerShape(Ui.radiusCard),
                            textStyle=androidx.compose.ui.text.TextStyle(fontSize=Ui.textLead,fontFamily=ObservatoryBody),
                            placeholder={Text("Search apps & Rhythm",fontSize=Ui.textLead,color=Ui.soft)},
                            leadingIcon={ SearchGlyph() },
                            colors=OutlinedTextFieldDefaults.colors(focusedContainerColor=Ui.surface.copy(alpha=.92f),
                                unfocusedContainerColor=Ui.surface.copy(alpha=.86f),focusedBorderColor=Ui.focus,unfocusedBorderColor=Ui.lineStrong,
                                cursorColor=Ui.mint,focusedTextColor=Ui.ink,unfocusedTextColor=Ui.ink),
                            modifier=Modifier.fillMaxWidth().testTag("search-input").focusRequester(searchFocus).onGloballyPositioned{drawerMotion.field=it})
                        if (!library) DrawerToolbar(alphabetical, onLayoutChange = {
                            library = false; alphabetical = it; categories = false; store.categories = false
                            store.alphabeticalDrawer = it
                            drawerScroll.requestScrollToItem(0)
                        }, onAddPreview = { openPicker() }, categorized = groupedDrawer, onCategories = {
                            categories = true; store.categories = true; drawerScroll.requestScrollToItem(0)
                        }, onManage = { keyboard?.hide(); showSettings(SettingsPage.CATEGORIES, fromDrawer = true) })
                        if (library && query.isBlank()) {
                            LibraryCategories(groups, appsByKey, ::title, libraryScroll, drawerMotion, dragState,
                                open = ::open, edit = ::edit, expand = { group ->
                                    categoryKey = group.key
                                })
                        } else {
                            val listRows = alphabetical && !groupedDrawer
                            val footer: (@Composable () -> Unit)? = when {
                                query.isBlank() || origin.isBlank() || !online -> null
                                searching -> ({ Text("Searching Rhythm…", color = Ui.soft) })
                                searchFailed -> ({
                                    Row(verticalAlignment = Alignment.CenterVertically) {
                                        Text("Rhythm search unavailable", color = Ui.soft)
                                        TextButton(onClick = { searchRequest++ }) { Text("Retry") }
                                    }
                                })
                                searchedWords == query.trim() && searchPage.next != null -> ({
                                    TextButton(onClick = { searchRequest++ }) { Text("More Rhythm results") }
                                })
                                searchedWords == query.trim() && results.isEmpty() && commands.isEmpty() ->
                                    ({ Text("No matches", color = Ui.soft) })
                                else -> null
                            }
                            DrawerResults(results, listRows, drawerTitles, drawerScroll, drawerMotion,
                                groups, commands, listRows = listRows, footer = footer) { tile, modifier ->
                                val cell = remember(tile.key) { Any() }
                                DisposableEffect(cell){onDispose{dragState.drawerCoordinates.remove(cell)}}
                                LauncherTile(tile,title(tile),appsByKey[tile.key],origin,false,online,
                                    modifier.onGloballyPositioned{dragState.drawerCoordinates[cell]=tile to it},
                                    {open(tile)},{edit(tile)},null,null,{}, listRow = listRows, noticeCount = if (indicators && visible) appsByKey[tile.key]?.let { notices[AppInstance(it.component.packageName, it.profile)]?.count } else null)
                            }
                        }
                    }
                }
            }
            Row(Modifier.fillMaxWidth().padding(horizontal=Ui.space4,vertical=Ui.space2).height(56.dp).testTag("home-dock")
                .onGloballyPositioned { dragState.dock=it.boundsInRoot() }
                .background(Ui.surface.copy(alpha=.9f),RoundedCornerShape(DOCK_RADIUS)).border(1.dp,Ui.edge,RoundedCornerShape(DOCK_RADIUS)),
                verticalAlignment=Alignment.CenterVertically) {
                repeat(6) { index->
                    val tile=layout.dock.getOrNull(index)
                    val app=apps.find{it.tile.key==tile?.key}
                    Box(Modifier.weight(1f).fillMaxHeight().testTag("dock-slot:$index")
                        .onGloballyPositioned { dragState.slots[index]=it.boundsInRoot() }
                        .graphicsLayer { alpha=if(tile!=null && dragState.tile?.key==tile.key && dragState.source==DragSource.DOCK).25f else 1f }
                        .semantics {
                            contentDescription=if(tile==null)emptyDockSlotName(index) else title(tile)
                            if(tile!=null)customActions=listOf(CustomAccessibilityAction("Edit "+title(tile)){edit(tile);true},
                                CustomAccessibilityAction("Move left"){save(layout.insertDock(tile,(index-1).coerceAtLeast(0)));true},
                                CustomAccessibilityAction("Move right"){save(layout.insertDock(tile,(index+1).coerceAtMost(5)));true},
                                CustomAccessibilityAction("Remove from dock"){save(layout.removeDock(tile.key));true})
                        }.clickable(role=Role.Button,onClickLabel=if(tile==null)"Open apps" else null){if(tile==null)drawerMotion.request(true) else open(tile)},contentAlignment=Alignment.Center) {
                        if(app!=null)Image(app.icon.asImageBitmap(),null,Modifier.size(40.dp))
                        else Text(if(tile==null)"+" else "?",fontSize=20.sp,color=Ui.faint)
                    }
                }
            }
        }
        selected?.takeIf { it.kind == TileKind.FOLDER || it.kind == TileKind.STACK }?.let { group ->
            key(group.key) { HomeGroup(group, layout, appsByKey, availableDashboards, folderEditing, dragState,
                revise = { next -> save(layout.replace(group, next)); selected = next },
                place = { next, focusKey ->
                    selected = null; save(next)
                    pager.count = layout.pageCount; pager.go(layout.pageOf(focusKey).coerceAtLeast(0))
                },
                open = { selected = null; open(it) }, close = { selected = null }) }
        }
        DragOverlay(dragState,::title,apps)
    }
    fun changeOrigin(next: String) {
        if (switching) return
        val old = origin
        OpenPages.closeAll(context); accessLost(); status = ""; origin = ""; store.origin = ""
        switching = true; sessionError = ""; householdNotice = ""
        drawerScope.launch {
            try {
                clearWebSession(context)
                if (old != next) {
                    if (next.isNotEmpty()) { store.forgetHouseholdPins(); committed = store.load() }
                    CaptureStore(context, old).clear()
                }
                store.origin = next; origin = next; refresh++; settings = false
            } catch (e: CancellationException) { throw e }
            catch (_: RuntimeException) {
                sessionError = "Disconnected. Update Android System WebView and retry clearing the web session."
            } finally { switching = false }
        }
    }
    // Signs this phone out of the household: the household ends the session while the cookie can still say which, then
    // the phone forgets its cookies, web storage, the WebViews' cache, Home's previews and pinned stars, and an unsent
    // quick capture. Home keeps its apps and the household's address, for whoever signs in next.
    fun signOut() {
        if (switching || origin.isEmpty()) return
        val from = client; val here = origin
        OpenPages.closeAll(context); client?.clearDiscovery(); store.forgetPreviews()
        previewActions = null; insight = null; insightOpen = false; household = null; searchPage = SearchPage()
        switching = true; sessionError = ""; householdNotice = ""; status = ""
        drawerScope.launch {
            try {
                val ended = try { from?.endSession() == true } catch (e: CancellationException) { throw e } catch (_: Exception) { false }
                clearWebSession(context)
                store.forgetHouseholdPins(); committed = store.load()
                CaptureStore(context, here).clear()
                signedInAs = null; householdNotice = signedOutNotice(ended); refresh++
            } catch (e: CancellationException) { throw e }
            catch (_: RuntimeException) {
                sessionError = "Not signed out on this phone. Update Android System WebView and try Sign out again."
            } finally { switching = false }
        }
    }
    LaunchedEffect(client, settings, settingsPage, refresh) {
        if (client == null || !settings || settingsPage != SettingsPage.HOUSEHOLD) return@LaunchedEffect
        val viewer = try { client.signedIn() } catch (e: CancellationException) { throw e } catch (_: Exception) { null }
        signedInAs = viewer?.label
        if (viewer != null) signInOffered = viewer.offered
    }
    if (drawer && library && query.isBlank() && selected == null && !settings && libraryGroup != null) {
        ExpandedLibraryCategory(libraryGroup, appsByKey, ::title,
            open = { categoryKey = null; open(it) }, edit = ::edit, close = { categoryKey = null })
    }
    if (captureOpen) CaptureForm(origin, client, online, close = { captureOpen = false },
        saved = { message -> captureOpen = false; status = message })
    if (previews) {
      var filter by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf("") }
      AlertDialog(onDismissRequest = { previews = false }, title = {
          Row(horizontalArrangement = Arrangement.spacedBy(Ui.space1)) {
              Choice("Dashboard previews", !widgetProviders) { widgetProviders = false }
              Choice("Android widgets", widgetProviders) { widgetProviders = true }
          }
      },
        shape = RoundedCornerShape(Ui.radiusCard), containerColor = Ui.surface,
        modifier = Modifier.border(1.dp, Ui.edge, RoundedCornerShape(Ui.radiusCard)),
        text = { Column {
            OutlinedTextField(filter, { filter = it }, singleLine = true, label = { Text("Search") },
                modifier = Modifier.fillMaxWidth())
            Spacer(Modifier.height(Ui.space2))
            val matches = availableDashboards.filter { it.title.contains(filter.trim(), true) }
            if (widgetProviders) WidgetProviders(filter, ::widgetOptions) { info ->
                previews = false; picker(info)
            } else when {
                origin.isBlank() -> TextButton(onClick = { previews = false; showSettings(SettingsPage.HOUSEHOLD) }) { Text("Connect your household") }
                household == null -> TextButton(onClick = { refresh++ }) { Text("Reconnect to load dashboards") }
                availableDashboards.isEmpty() -> Text("No dashboards are available from this household.", fontSize = Ui.textBody, color = Ui.soft)
                matches.isEmpty() -> Text("No matching dashboards", color = Ui.soft)
                else -> LazyColumn(Modifier.heightIn(max = 360.dp)) {
                    items(matches, key = { it.id }) { board ->
                        val shown = layout.tiles.any { it.target == board.id && it.kind == TileKind.PREVIEW }
                        TextButton(enabled = !shown, onClick = { showPreview(board.id); previews = false; drawerMotion.request(false) },
                            shape = RoundedCornerShape(Ui.radiusControl), contentPadding = PaddingValues(horizontal = Ui.space2, vertical = Ui.space2),
                            modifier = Modifier.fillMaxWidth().heightIn(min = Ui.target).testTag("preview-choice:${board.id}")) {
                            Column(Modifier.weight(1f)) {
                                Text(if (board.id == BUILTIN_GLUCOSE) "Glucose \u00b7 built-in" else board.title, maxLines = 2, overflow = TextOverflow.Ellipsis,
                                    fontFamily = ObservatoryTitle, fontWeight = TitleWeight, fontSize = Ui.textTitle, color = if (shown) Ui.soft else Ui.ink)
                                Text(if (shown) "Already on Home" else "Add live preview", fontSize = Ui.textMeta, color = if (shown) Ui.faint else Ui.mint)
                            }
                            if (!shown) OpenArrow(Modifier.padding(start = Ui.space2).size(16.dp))
                        }
                    }
                }
            }
        } }, confirmButton = { TextButton(onClick = { previews = false }) { Text("Done") } })
    }
    if (insightOpen && visible && online && client != null) insight?.let { opened ->
        key(client, opened.id) {
            DailyInsightSheet(opened, onSave={ choice, note, until ->
                try {
                    client.saveInsightFeedback(opened.id, choice, note, until)
                    insightOpen=false
                    insightRefresh++
                    android.widget.Toast.makeText(context, "Feedback saved", android.widget.Toast.LENGTH_SHORT).show()
                } catch (_: HouseholdAccessDenied) { accessLost() }
            }, onClose={ insightOpen=false })
        }
    }
    selected?.takeUnless { it.kind == TileKind.FOLDER || it.kind == TileKind.STACK }?.let { tile ->
        val pinned=layout.tiles.any { it.key==tile.key }
        ModalBottomSheet(onDismissRequest={selected=null},containerColor=Ui.surface,
            shape=RoundedCornerShape(topStart=SHEET_RADIUS,topEnd=SHEET_RADIUS)) {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal=Ui.space6).padding(bottom=Ui.space6).testTag("tile-actions")) {
                Row(verticalAlignment=Alignment.CenterVertically) {
                    val icon=apps.find{it.tile.key==tile.key}?.icon
                    if(icon!=null)Image(icon.asImageBitmap(),null,Modifier.size(44.dp))
                    else DashboardGlyph(title(tile),tile.target)
                    Column(Modifier.padding(start=Ui.space3).weight(1f)) {
                        Text(title(tile),fontSize=Ui.textSection,fontFamily=ObservatoryTitle,fontWeight=TitleWeight,lineHeight=24.sp,
                            color=Ui.ink,maxLines=2,overflow=TextOverflow.Ellipsis)
                        Text(when (tile.kind) { TileKind.FOLDER -> if (tile.members.size == 1) "1 app" else "${tile.members.size} apps"; TileKind.STACK -> "Swipe the preview to switch dashboards"; else -> if (pinned) "Pinned to Home" else "Add this to your Home" },
                            fontSize=Ui.textMeta,color=Ui.soft)
                    }
                }
                Spacer(Modifier.height(Ui.space3))
                HorizontalDivider(color=Ui.divider)
                Spacer(Modifier.height(Ui.space2))
                fun revise(next: Tile) { save(layout.replace(tile, next)); selected = next }
                if (tile.kind == TileKind.WIDGET) {
                    val info = tile.target.toIntOrNull()?.let(widgetManager::getAppWidgetInfo)
                    val bounds = info?.let(::widgetOptions)
                    if (info == null) SheetAction("Reconnect widget", null) { selected = null; openPicker(true, tile.target) }
                    fun resize(next: Tile) {
                        val resized = layout.replace(tile, next)
                        val page = resized.page(resized.pageOf(next.key))
                        if (packHomeCells(page).any { it.row + it.rows > pageRows }) {
                            val kept = layout.removeHome(tile.key)
                            save(kept.placeHome(next, kept.pageCount, 0, newPage = true)); selected = null
                            pager.go(layout.pageOf(next.key)); status = "Resized widget on its own page"
                        } else revise(next)
                    }
                    bounds?.cols?.filter { it != tile.width }?.forEach { w ->
                        SheetAction("Resize to $w columns", null) { resize(tile.copy(width = w)) }
                    }
                    bounds?.rows?.filter { it != tile.height }?.forEach { h ->
                        SheetAction("Resize to $h rows", null) { resize(tile.copy(height = h)) }
                    }
                }
                if (tile.kind == TileKind.PREVIEW && pinned && tile.target != BUILTIN_GLUCOSE && (tile.actions || household?.previewActions == true))
                    SheetAction(if (tile.actions) "Use read-only preview" else "Show declared quick actions", null) {
                        revise(tile.copy(actions = !tile.actions)); selected = null
                    }
                if (tile.kind == TileKind.PREVIEW && pinned) SheetAction("Create dashboard stack", null) {
                    revise(Tile(TileKind.STACK, java.util.UUID.randomUUID().toString(), members = listOf(tile.target),
                        actionMembers = if (tile.actions) setOf(tile.target) else emptySet()))
                }
                if (tile.kind == TileKind.APP) {
                    appsByKey[tile.key]?.let { app ->
                        AppActions(app, indicators, notices[AppInstance(app.component.packageName, app.profile)], { status = it }, { selected = null })
                        var choosingCategory by remember(tile.key) { mutableStateOf(false) }
                        PreferenceRow("Drawer category", overrides[tile.target] ?: appCategory(app)) { choosingCategory = !choosingCategory }
                        if (choosingCategory) CategoryPicker(app, overrides) { group ->
                            overrides = if (group == null) overrides - tile.target else overrides + (tile.target to group)
                            store.overrides = overrides; choosingCategory = false
                        }
                    }
                    var choosing by remember(tile.key) { mutableStateOf(false) }
                    PreferenceRow("Create or add to folder") { choosing = !choosing }
                    if (choosing) layout.tiles.filter { it != tile && it.kind in listOf(TileKind.APP, TileKind.FOLDER) }.forEach { other ->
                        PreferenceRow(title(other), if (other.kind == TileKind.FOLDER) "Add to folder" else "Create folder") {
                            save(layout.group(tile, other, java.util.UUID.randomUUID().toString())); selected = null
                        }
                    }
                }
                if(!pinned) SheetAction("Add to Home","＋") {addHome(tile);selected=null}
                if(tile.kind==TileKind.DASHBOARD || tile.kind==TileKind.PREVIEW)
                    SheetAction(if(tile.kind==TileKind.PREVIEW) "Show as icon" else "Show live preview",if(tile.kind==TileKind.PREVIEW) "▦" else "▤") {
                        if(tile.kind==TileKind.DASHBOARD)showPreview(tile.target)else{store.recordPreviewRemoval(tile.target);save(layout.togglePreview(tile.key))};selected=null
                    }
                if(tile.kind==TileKind.APP) SheetAction("Pin to dock","↓") {save(layout.dock(tile));selected=null}
                if(pinned) SheetAction("Remove from Home","−",Ui.alert) {removeHome(tile)}
                if(layout.dock.any{it.key==tile.key}) SheetAction("Remove from dock",null) {save(layout.removeDock(tile.key));selected=null}
                TextButton(onClick={selected=null},modifier=Modifier.align(Alignment.End).padding(top=Ui.space2)) { Text("Done") }
            }
        }
    }
    if (settings) {
        var address by androidx.compose.runtime.saveable.rememberSaveable(origin) { mutableStateOf(origin) }
        var invalid by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
        fun backToParent() {
            when {
                settingsFromDrawer || settingsPage == SettingsPage.ROOT -> settings = false
                else -> settingsPage = SettingsPage.ROOT
            }
        }
        SettingsScreen(settingsPage.title, ::backToParent, root = settingsPage == SettingsPage.ROOT) {
            when (settingsPage) {
                SettingsPage.ROOT -> {
                    PreferenceGroup("Personalize") {
                        PreferenceRow("Appearance", iconStyle.label) { settingsPage = SettingsPage.APPEARANCE }
                        PreferenceRow("Drawer categories", if (categories) "On" else "Off") { settingsPage = SettingsPage.CATEGORIES }
                        PreferenceRow("Home gestures", store.doubleTap) { settingsPage = SettingsPage.GESTURES }
                    }
                    PreferenceGroup("Home layout") {
                        PreferenceRow("Edit Home", modifier = Modifier.testTag("edit-home")) { settings = false; editHome = true }
                        PreferenceRow("Home profiles", store.activeProfile) { settingsPage = SettingsPage.PROFILES }
                        PreferenceRow("Add Android widget") { settings = false; openPicker(true) }
                        PreferenceRow("Layout backup") { settingsPage = SettingsPage.BACKUP }
                    }
                    PreferenceGroup("Household & activity") {
                        PreferenceRow("Household connection", if (origin.isBlank()) "Not connected" else "Configured") { settingsPage = SettingsPage.HOUSEHOLD }
                        PreferenceRow("Notifications", if (indicators) "On" else "Off") { settingsPage = SettingsPage.NOTICES }
                        PreferenceRow("Quick capture") { settings = false; captureOpen = true }
                        PreferenceRow("Add Quick capture to Quick Settings") { requestCaptureTile(context) }
                    }
                }
                SettingsPage.APPEARANCE -> {
                    PreferenceGroup("") { IconStyleChoice(iconStyle) { iconStyle = it; store.iconStyle = it } }
                    PreferenceGroup("Animation") { PreferenceToggle("Reduce motion", still) { still = it; store.still = it } }
                }
                SettingsPage.NOTICES -> NotificationSettings(store, preferenceRevision, ::reloadPreferences)
                SettingsPage.CATEGORIES -> CategorySettings(apps, categories, overrides,
                    setEnabled = { enabled -> categories = enabled; store.categories = enabled },
                    setOverrides = { next -> overrides = next; store.overrides = next }, fromLibrary = settingsFromDrawer && library)
                SettingsPage.PROFILES, SettingsPage.BACKUP -> key(store.activeProfile) {
                    HomeSettings(store, layout, apps, settingsPage, ::reloadPreferences)
                }
                SettingsPage.GESTURES -> PreferenceGroup("Double-tap empty Home") {
                    gestureChoices.forEach { option ->
                        Row(Modifier.fillMaxWidth().clickable(role = Role.RadioButton) {
                            store.doubleTap = option; reloadPreferences()
                        }.heightIn(min = Ui.target).padding(horizontal = Ui.space4).semantics { this.selected = option == store.doubleTap },
                            verticalAlignment = Alignment.CenterVertically) {
                            Text(option, Modifier.weight(1f))
                            if (option == store.doubleTap) Text("✓", color = Ui.mint, modifier = Modifier.clearAndSetSemantics {})
                        }
                    }
                }
                SettingsPage.HOUSEHOLD -> {
                    Text(ADDRESS_HELP,
                        fontSize=Ui.textSmall,lineHeight=18.sp,color=Ui.soft,modifier=Modifier.padding(horizontal=Ui.space3).padding(bottom=Ui.space2))
                    // The error is seen under the field and heard as the field's own error, once: the visible line is kept out of TalkBack.
                    OutlinedTextField(address, { address = it; invalid = false }, label = { Text(ADDRESS_LABEL) },
                        placeholder = { Text(ADDRESS_EXAMPLE, color = Ui.faint) }, isError = invalid,
                        supportingText = if (invalid) {{ Text(ADDRESS_ERROR, modifier = Modifier.clearAndSetSemantics {}) }} else null,
                        shape = RoundedCornerShape(Ui.radiusControl), modifier = Modifier.fillMaxWidth().semantics { if (invalid) error(ADDRESS_ERROR) })
                    // Said before Save, while the entry is an address that differs from the saved one.
                    addressChangeNotice(address, origin, layout)?.let { notice ->
                        Text(notice, fontSize=Ui.textSmall, lineHeight=18.sp, color=Ui.ink,
                            modifier=Modifier.padding(horizontal=Ui.space3).padding(top=Ui.space2).testTag("address-change-notice")
                                .semantics { liveRegion = LiveRegionMode.Polite })
                    }
                    if (origin.isNotEmpty() && signInOffered) {
                        signedInAs?.let { who ->
                            Text("Signed in as $who", fontSize=Ui.textSmall, color=Ui.soft,
                                modifier=Modifier.padding(horizontal=Ui.space3).padding(top=Ui.space2).testTag("household-signed-in"))
                        }
                        TextButton(onClick = { settings = false; openReader(householdSignIn(origin), "Household sign-in") }) { Text("Open household sign-in",fontSize=Ui.textBody) }
                        // Locked things (VaultActivity.kt), for a signed-in person: the page itself says when it can't open.
                        if (signedInAs != null) TextButton(onClick = { settings = false; VaultActivity.open(context) }) { Text("Locked things",fontSize=Ui.textBody) }
                        TextButton(enabled = !switching, onClick = ::signOut) { Text("Sign out",fontSize=Ui.textBody) }
                    }
                    if (householdNotice.isNotEmpty()) Text(householdNotice, fontSize=Ui.textSmall, color=Ui.soft,
                        modifier=Modifier.padding(horizontal=Ui.space3).semantics { liveRegion = LiveRegionMode.Polite })
                    if (sessionError.isNotEmpty()) Text(sessionError,fontSize=Ui.textSmall,color=Ui.alert,modifier=Modifier.padding(horizontal=Ui.space3))
                    TextButton(enabled = !switching, onClick = { changeOrigin("") }) { Text("Disconnect and clear web session",fontSize=Ui.textBody) }
                    Button(enabled = !switching, onClick = {
                        val clean = householdOrigin(address)
                        if (clean == null) invalid = true
                        else if (clean != origin) changeOrigin(clean)
                        else { refresh++; settings = false }
                    }) { Text(addressSaveLabel(address, origin)) }
                }
            }
        }
    }
}

/** The dock's corner: the card radius scaled to the dock's height, as in the design review. */
private val DOCK_RADIUS = 20.dp
private val SHEET_RADIUS = Ui.radiusCard + Ui.space1

/** One choice in a bottom sheet: a full-width row at least 48 dp tall, its mark drawn beside the words and kept out of TalkBack. */
@Composable private fun SheetAction(label:String,mark:String?,color:Color=Ui.ink,onClick:()->Unit) {
    TextButton(onClick=onClick,shape=RoundedCornerShape(Ui.radiusControl),contentPadding=PaddingValues(horizontal=Ui.space2),
        modifier=Modifier.fillMaxWidth().heightIn(min=Ui.target)) {
        Text(mark.orEmpty(),fontSize=Ui.textLead,color=if(color==Ui.ink)Ui.mint else color,textAlign=TextAlign.Center,
            modifier=Modifier.width(28.dp).clearAndSetSemantics{})
        Text(label,fontSize=Ui.textLead,color=color,modifier=Modifier.padding(start=Ui.space2).weight(1f))
    }
}

/** A section's name inside a dialog. */
@Composable internal fun SettingsHeading(text:String) {
    Text(text,fontFamily=ObservatoryTitle,fontWeight=TitleWeight,fontSize=Ui.textTitle,color=Ui.ink,
        modifier=Modifier.padding(horizontal=Ui.space3).padding(bottom=Ui.space1).semantics{heading()})
}

/** The dashboard frame's mint opening arrow: drawn, so it never depends on a font's symbols. */
@Composable internal fun OpenArrow(modifier:Modifier=Modifier,color:Color=Ui.mint) {
    Canvas(modifier.clearAndSetSemantics{}) {
        val s=size.width/16f;val stroke=1.6f*s
        val cap=androidx.compose.ui.graphics.StrokeCap.Round
        drawLine(color,Offset(4*s,12*s),Offset(12*s,4*s),stroke,cap)
        drawLine(color,Offset(6*s,4*s),Offset(12*s,4*s),stroke,cap)
        drawLine(color,Offset(12*s,4*s),Offset(12*s,10*s),stroke,cap)
    }
}

/** The search field's magnifier. */
@Composable private fun SearchGlyph() {
    Canvas(Modifier.size(18.dp).clearAndSetSemantics{}) {
        val s=size.width/18f;val stroke=1.6f*s
        drawCircle(Ui.soft,5.5f*s,Offset(7.5f*s,7.5f*s),style=Stroke(stroke))
        drawLine(Ui.soft,Offset(11.6f*s,11.6f*s),Offset(16f*s,16f*s),stroke,androidx.compose.ui.graphics.StrokeCap.Round)
    }
}

@Composable
private fun RhythmGlyph(modifier: Modifier) {
    Canvas(modifier) {
        val path = Path()
        val w = size.width; val h = size.height
        path.moveTo(0f, h / 2)
        path.lineTo(w * .16f, h / 2)
        path.cubicTo(w * .25f, h * .03f, w * .34f, h * .03f, w * .42f, h / 2)
        path.cubicTo(w * .5f, h * .97f, w * .59f, h * .97f, w * .67f, h / 2)
        path.cubicTo(w * .75f, h * .03f, w * .84f, h * .03f, w * .92f, h / 2)
        path.lineTo(w, h / 2)
        drawPath(path, Ui.mint, style = Stroke(1.5.dp.toPx(), cap = androidx.compose.ui.graphics.StrokeCap.Round))
    }
}

@Composable private fun AnimatedSkyRegion(expanded:Boolean,height:androidx.compose.ui.unit.Dp,reduced:Boolean,content:@Composable ()->Unit) {
    val reveal=animateDpAsState(if(expanded)height else 0.dp,tween(if(reduced)0 else 700,easing=ObservatoryEase),label="Sky reveal")
    Box(Modifier.fillMaxWidth().height(reveal.value).clipToBounds()){if(expanded || reveal.value>0.dp)content()}
}

@Composable private fun DrawerKeyboardEffects(state:DrawerController,focusOnOpen:Boolean,search:FocusRequester,scroll:LazyGridState,
    show:()->Unit,hide:()->Unit,closed:()->Unit) {
    val showNow by rememberUpdatedState(show);val hideNow by rememberUpdatedState(hide);val closeNow by rememberUpdatedState(closed)
    LaunchedEffect(state.settledOpen) {
        if(state.settledOpen && focusOnOpen){withFrameNanos{};if(state.settledOpen){search.requestFocus();showNow()}}
        else hideNow()
    }
    LaunchedEffect(state.fullyClosed){if(state.fullyClosed){closeNow();scroll.scrollToItem(0)}}
}
