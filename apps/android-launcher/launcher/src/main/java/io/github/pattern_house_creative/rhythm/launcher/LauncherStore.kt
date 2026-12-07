package io.github.pattern_house_creative.rhythm.launcher

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject

class LauncherStore(context: Context) {
    private val prefs = context.getSharedPreferences("phone-home-v1", Context.MODE_PRIVATE)
    var origin: String
        get() = prefs.getString("origin", "").orEmpty().let { householdOrigin(it).orEmpty() }
        set(value) { prefs.edit().putString("origin", value).apply() }
    var still: Boolean
        get() = prefs.getBoolean("still", false)
        set(value) { prefs.edit().putBoolean("still", value).apply() }
    var alphabeticalDrawer: Boolean
        get() = prefs.getBoolean("alphabetical-drawer", false)
        set(value) { prefs.edit().putBoolean("alphabetical-drawer", value).apply() }
    internal var iconStyle: IconStyle
        get() = IconStyle.of(prefs.getString("icon-style", null))
        set(value) { prefs.edit().putString("icon-style", value.name).apply() }
    val initialized get() = prefs.contains("layout")
    fun initialPreviews(layout: HomeLayout, dashboardIds: List<String>): HomeLayout {
        if (origin.isBlank() || dashboardIds.isEmpty() || prefs.getString("preview-setup-origin", null) == origin) return layout
        val next = layout.initialPreviews(dashboardIds.filterNot { it in removedPreviews() })
        save(next)
        // Once a person removes a preview, reconnecting must not add it back.
        prefs.edit().putString("preview-setup-origin", origin).apply()
        return next
    }
    private fun previewRemovals()=runCatching {JSONObject(prefs.getString("removed-previews-v1","{}").orEmpty())}.getOrDefault(JSONObject())
    private fun removedPreviews():Set<String> {
        val rows=previewRemovals().optJSONArray(origin) ?: return emptySet()
        return (0 until rows.length()).map{rows.optString(it)}.toSet()
    }
    fun recordPreviewRemoval(id:String) {
        if(origin.isBlank())return
        val records=previewRemovals();records.put(origin,JSONArray((removedPreviews()+id).toList()))
        prefs.edit().putString("removed-previews-v1",records.toString()).putString("preview-setup-origin",origin).apply()
    }
    fun allowPreview(id:String) {
        if(origin.isBlank() || id !in removedPreviews())return
        val records=previewRemovals();records.put(origin,JSONArray((removedPreviews()-id).toList()))
        prefs.edit().putString("removed-previews-v1",records.toString()).apply()
    }
    /**
     * Whether the last household check on this phone found Home's previews live at [origin], and whether with quick
     * actions; null when none did, or access was lost or the phone signed out or moved household since. Only that, never
     * anything a preview showed. A cold start opens Home's previews with it, beside the new check (MainActivity), and
     * each preview still checks the household itself.
     */
    internal fun previewsLive(origin: String): Boolean? =
        if (origin.isNotEmpty() && prefs.getString("previews-live-origin", null) == origin)
            prefs.getBoolean("previews-live-actions", false) else null
    internal fun rememberPreviews(origin: String, actions: Boolean) {
        if (origin.isEmpty() || previewsLive(origin) == actions) return
        prefs.edit().putString("previews-live-origin", origin).putBoolean("previews-live-actions", actions).apply()
    }
    internal fun forgetPreviews() {
        if (prefs.contains("previews-live-origin"))
            prefs.edit().remove("previews-live-origin").remove("previews-live-actions").apply()
    }
    internal var indicators: Boolean
        get() = prefs.getBoolean("indicators", false)
        set(value) { prefs.edit().putBoolean("indicators", value).apply() }
    internal var previewText: Boolean
        get() = prefs.getBoolean("notification-preview", false)
        set(value) { prefs.edit().putBoolean("notification-preview", value).apply() }
    internal var doubleTap: String
        get() = prefs.getString("double-tap", "Off") ?: "Off"
        set(value) { prefs.edit().putString("double-tap", value).apply() }
    internal var categories: Boolean
        get() = prefs.getBoolean("categories", false)
        set(value) { prefs.edit().putBoolean("categories", value).apply() }
    internal var overrides: Map<String, String>
        get() = JSONObject(prefs.getString("app-groups", "{}")!!).let { obj -> obj.keys().asSequence().associateWith(obj::getString) }
        set(value) { prefs.edit().putString("app-groups", JSONObject(value).toString()).apply() }
    internal var suggestProfiles: Boolean
        get() = prefs.getBoolean("suggest-profiles", false)
        set(value) { prefs.edit().putBoolean("suggest-profiles", value).apply() }
    val activeProfile: String get() = prefs.getString("profile", DEFAULT_PROFILE) ?: DEFAULT_PROFILE
    internal var homeAnchor: String?
        get() = prefs.getString("page-anchor:$activeProfile", null)
        set(value) { prefs.edit().putString("page-anchor:$activeProfile", value).apply() }
    internal fun needsPageMigration(): Boolean = prefs.getString("layout", null)?.let {
        runCatching { !JSONObject(it).has("pages") }.getOrDefault(false)
    } ?: false

    internal fun profiles(): Map<String, HomeLayout> {
        val obj = JSONObject(prefs.getString("profiles", "{}")!!)
        return obj.keys().asSequence().associateWith { decodeLayout(obj.getJSONObject(it)) } + (activeProfile to load())
    }
    internal fun switchProfile(name: String, next: HomeLayout) {
        require(name.isNotBlank() && name.length <= 40)
        val existing = profiles()
        val scoped = if (name in existing) next else next.copy(tiles = next.tiles.map { tile ->
            tile.copy(smart = tile.smart?.copy(choices = emptyMap()))
        })
        val layouts = profileJson(existing + (name to scoped))
        prefs.edit().putString("profiles", layouts.toString()).putString("profile", name)
            .putString("layout", encodeLayout(scoped).toString()).apply()
    }
    internal fun renameProfile(name: String) {
        require(activeProfile != DEFAULT_PROFILE && name.isNotBlank() && name.length <= 40 && name !in profiles())
        val layouts = profiles().toMutableMap()
        layouts[name] = layouts.remove(activeProfile)!!
        prefs.edit().putString("profiles", profileJson(layouts).toString()).putString("profile", name)
            .putString("page-anchor:$name", homeAnchor).remove("page-anchor:$activeProfile").apply()
    }
    internal fun forgetHouseholdPins() {
        val layouts = profiles().mapValues { it.value.withoutHousehold() }
        prefs.edit().putString("profiles", profileJson(layouts).toString())
            .putString("layout", encodeLayout(layouts.getValue(activeProfile)).toString()).apply()
    }
    fun load(): HomeLayout = runCatching {
        decodeLayout(JSONObject(prefs.getString("layout", "{}")!!))
    }.getOrDefault(HomeLayout())
    internal fun retireWidgets(retained: Set<Int>, host: android.appwidget.AppWidgetHost) {
        val known = prefs.getStringSet("committed-widget-ids", emptySet()).orEmpty().mapNotNull(String::toIntOrNull)
        val retry = (known - retained).filter { runCatching { host.deleteAppWidgetId(it) }.isFailure }
        prefs.edit().putStringSet("committed-widget-ids", (retained + retry).map(Int::toString).toSet()).apply()
    }
    fun save(layout: HomeLayout) {
        prefs.edit().putString("layout", encodeLayout(layout).toString()).apply()
    }

    // Device-bound widget identifiers, household connection details and web data never cross the file boundary.
    internal fun exportHome(): String {
        val layouts = profiles().mapValues { (_, layout) ->
            layout.copy(tiles = layout.tiles.map { if (it.kind == TileKind.WIDGET)
                it.copy(target = "unbound-" + java.util.UUID.randomUUID()) else it })
        }
        return JSONObject().put("format", "rhythm-home").put("version", 1)
            .put("profiles", profileJson(layouts, local = false)).put("active", activeProfile)
            .put("style", iconStyle.name).put("still", still).put("alphabetical", alphabeticalDrawer)
            .put("doubleTap", doubleTap).put("categories", categories).put("groups", JSONObject(overrides))
            .put("suggestProfiles", suggestProfiles).toString()
    }
    internal fun restore(backup: HomeBackup) {
        prefs.edit().also { editor -> prefs.all.keys.filter { it.startsWith("page-anchor:") }.forEach(editor::remove) }
            .putString("layout", encodeLayout(backup.profiles.getValue(backup.active)).toString())
            .putString("profile", backup.active).putString("profiles", profileJson(backup.profiles).toString())
            .putString("icon-style", backup.style.name).putBoolean("still", backup.still)
            .putBoolean("alphabetical-drawer", backup.alphabetical).putString("double-tap", backup.gesture)
            .putBoolean("categories", backup.categories).putString("app-groups", JSONObject(backup.groups).toString())
            .putBoolean("suggest-profiles", backup.suggestProfiles).putString("preview-setup-origin", origin).apply()
    }
}

internal const val DEFAULT_PROFILE = "Default"
internal val householdKinds = setOf(TileKind.STAR, TileKind.PREVIEW, TileKind.DASHBOARD, TileKind.STACK)
internal val gestureChoices = listOf("Off", "Search", "Quick capture", "Settings")
private fun profileJson(layouts: Map<String, HomeLayout>, local: Boolean = true) = JSONObject().apply {
    layouts.forEach { (name, layout) -> put(name, encodeLayout(layout, local)) }
}
internal data class HomeBackup(
    val profiles: Map<String, HomeLayout>, val active: String, val style: IconStyle, val still: Boolean,
    val alphabetical: Boolean, val gesture: String, val categories: Boolean, val groups: Map<String, String>,
    val suggestProfiles: Boolean,
)
internal fun parseBackup(text: String): HomeBackup {
    val obj = JSONObject(text)
    require(obj.getString("format") == "rhythm-home" && obj.getInt("version") == 1)
    val all = obj.getJSONObject("profiles")
    require(all.length() in 1..64)
    val profiles = all.keys().asSequence().associateWith { name ->
        require(name.isNotBlank() && name.length <= 40)
        val layout = decodeLayout(all.getJSONObject(name), strict = true)
        // Always bind a new widget through Android. An imported integer belongs to a different installation.
        layout.copy(tiles = layout.tiles.map { if (it.kind == TileKind.WIDGET)
            it.copy(target = "unbound-" + java.util.UUID.randomUUID()) else it })
    }
    val active = obj.getString("active")
    require(active in profiles && DEFAULT_PROFILE in profiles)
    val groups = obj.optJSONObject("groups") ?: JSONObject()
    val overrides = groups.keys().asSequence().associateWith { key ->
        groups.getString(key).also { require(key.length in 1..1000 && it.length in 1..80) }
    }
    return HomeBackup(profiles, active, IconStyle.of(obj.optString("style")), obj.optBoolean("still"),
        obj.optBoolean("alphabetical"), obj.optString("doubleTap").takeIf { it in gestureChoices } ?: "Off",
        obj.optBoolean("categories"), overrides, obj.optBoolean("suggestProfiles"))
}
