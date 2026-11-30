package io.github.pattern_house_creative.rhythm.launcher

import android.app.AppOpsManager
import android.app.usage.UsageStatsManager
import android.content.Context
import android.content.pm.ApplicationInfo
import android.content.pm.ShortcutInfo
import android.os.Process


internal fun appCategory(app: LaunchApp): String = when (app.category) {
    ApplicationInfo.CATEGORY_AUDIO -> "Audio"
    ApplicationInfo.CATEGORY_GAME -> "Games"
    ApplicationInfo.CATEGORY_IMAGE -> "Photos"
    ApplicationInfo.CATEGORY_MAPS -> "Maps"
    ApplicationInfo.CATEGORY_NEWS -> "News"
    ApplicationInfo.CATEGORY_PRODUCTIVITY -> "Productivity"
    ApplicationInfo.CATEGORY_SOCIAL -> "Social"
    ApplicationInfo.CATEGORY_VIDEO -> "Video"
    else -> "Uncategorized"
}
internal fun suggestedApps(context: Context, apps: List<LaunchApp>): List<Tile> {
    val end = System.currentTimeMillis()
    @Suppress("DEPRECATION")
    if (context.getSystemService(AppOpsManager::class.java).checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS,
            Process.myUid(), context.packageName) != AppOpsManager.MODE_ALLOWED) return emptyList()
    val stats = context.getSystemService(UsageStatsManager::class.java).queryAndAggregateUsageStats(end - 7L * 86400000, end)
    return apps.filter { it.profile == Process.myUserHandle() && (stats[it.component.packageName]?.totalTimeInForeground ?: 0) > 0 }
        .sortedByDescending { stats[it.component.packageName]?.totalTimeInForeground }.take(4).map { it.tile }
}

internal data class DrawerGroup(val title: String, val tiles: List<Tile>, val key: String = "category:$title")
internal fun drawerGroups(apps: List<LaunchApp>, results: List<Tile>, groups: Map<String, String>, suggested: List<Tile>): List<DrawerGroup> = buildList {
    if (suggested.isNotEmpty()) add(DrawerGroup("Suggestions", suggested, "suggestions"))
    val cutoff = System.currentTimeMillis() - 30L * 86400000
    apps.filter { it.installedAt >= cutoff }.sortedByDescending { it.installedAt }.take(8).map { it.tile }.let {
        if (it.isNotEmpty()) add(DrawerGroup("Recently added", it, "recent"))
    }
    apps.groupBy { groups[it.tile.target] ?: appCategory(it) }.toSortedMap().forEach { (label, rows) ->
        add(DrawerGroup(label, rows.map { it.tile }))
    }
    results.filter { it.kind != TileKind.APP }.let { if (it.isNotEmpty()) add(DrawerGroup("Rhythm", it, "rhythm")) }
}
internal fun searchGroups(results: List<Tile>, types: Map<String, String>) = results.groupBy { tile ->
    when (tile.kind) {
        TileKind.APP -> "Apps"
        TileKind.DASHBOARD -> "Dashboards"
        else -> types[tile.target]?.replaceFirstChar(Char::uppercase) ?: "Indexed resources"
    }
}.map { DrawerGroup(it.key, it.value) }

internal data class SearchAction(val name: String, val subtitle: String, val perform: () -> Unit)
internal fun commandMatches(query: String, shortcuts: List<ShortcutInfo>, apps: List<LaunchApp>, context: Context,
    launch: (Boolean) -> Unit): List<SearchAction> {
    val q = query.trim()
    if (q.isEmpty()) return emptyList()
    val shortcutsFound = shortcuts.mapNotNull { shortcut ->
        val app = apps.firstOrNull { it.profile == shortcut.userHandle && it.component.packageName == shortcut.`package` }
            ?: return@mapNotNull null
        val label = shortcut.shortLabel?.toString() ?: return@mapNotNull null
        if (!label.contains(q, true) && !app.title.contains(q, true)) null else
            SearchAction(label, "Shortcut · " + app.title) { launch(startShortcut(context, shortcut)) }
    }
    return shortcutsFound + settingsCommands.filterKeys { it.contains(q, true) }.map { (name, action) ->
        SearchAction(name, "Android settings") { launch(openSetting(context, action)) }
    }
}
