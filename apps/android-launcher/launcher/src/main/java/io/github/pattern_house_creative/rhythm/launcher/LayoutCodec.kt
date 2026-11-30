package io.github.pattern_house_creative.rhythm.launcher

import org.json.JSONArray
import org.json.JSONObject

internal fun JSONArray.strings(): List<String> = (0 until length()).map { getString(it) }
internal fun encodeLayout(layout: HomeLayout, local: Boolean = true): JSONObject {
    fun rows(tiles: List<Tile>) = JSONArray().apply {
        tiles.forEach { t ->
            val row = JSONObject().put("kind", t.kind.name).put("target", t.target)
            if (t.kind == TileKind.PREVIEW && t.actions) row.put("actions", true)
            if (t.kind == TileKind.STACK && t.actionMembers.isNotEmpty()) row.put("actionMembers", JSONArray(t.actionMembers))
            if (t.kind == TileKind.STACK && t.rotate && t.rotationHour != null) row.put("rotationHour", t.rotationHour)
            if (t.kind == TileKind.STACK) t.smart?.let { smart ->
                row.put("smartRotate", true).put("locked", smart.locked)
                if (local && smart.choices.isNotEmpty()) row.put("choices", JSONObject().apply {
                    smart.choices.filterValues { it in t.members }.forEach { (period, member) -> put(period.toString(), member) }
                })
            }
            when (t.kind) {
                TileKind.FOLDER, TileKind.STACK -> row.put("label", t.label).put("members", JSONArray(t.members))
                    .put("position", t.position).put("rotate", t.rotate)
                TileKind.WIDGET -> row.put("label", t.label).put("width", t.width).put("height", t.height)
                else -> Unit
            }
            put(row)
        }
    }
    val clean = layout.normalized()
    val pages = JSONArray()
    clean.pageLists().forEach { pages.put(JSONObject().put("kind", HomePageKind.GRID.name).put("size", it.size)) }
    return JSONObject().put("tiles", rows(clean.tiles)).put("dock", rows(clean.dock)).put("pages", pages)
}

internal fun decodeLayout(json: JSONObject, strict: Boolean = false): HomeLayout {
    fun read(name: String, limit: Int): List<Tile> {
        val list = if (strict) json.getJSONArray(name) else json.optJSONArray(name) ?: return emptyList()
        if (strict) require(list.length() <= limit)
        return (0 until list.length()).mapNotNull { index ->
            val decoded = runCatching {
                val row = list.getJSONObject(index)
                val kind = TileKind.valueOf(row.getString("kind"))
                val target = row.getString("target").also { require(it.length in 1..1000) }
                val members = row.optJSONArray("members")?.strings().orEmpty()
                if (kind == TileKind.FOLDER || kind == TileKind.STACK) require(members.size in 1..HOME_LIMIT &&
                    members.all { it.length in 1..1000 } && members.distinct().size == members.size)
                val actionMembers = if (kind == TileKind.STACK) row.optJSONArray("actionMembers")?.strings().orEmpty().toSet() else emptySet()
                require(members.containsAll(actionMembers))
                val position = row.optInt("position", 0)
                val width = row.optInt("width", 2)
                val height = row.optInt("height", 2)
                require(width in 1..4 && height in 1..6 && (members.isEmpty() || position in members.indices))
                require(name != "dock" || kind == TileKind.APP)
                val smart = if (kind == TileKind.STACK && row.optBoolean("smartRotate")) {
                    // Imported layouts carry preferences, never a record of use.
                    val history = if (strict) null else row.optJSONObject("choices")
                    val choices = history?.keys()?.asSequence()?.mapNotNull { key ->
                        val member = history.optString(key)
                        key.toLongOrNull()?.takeIf { member in members }?.let { it to member }
                    }?.sortedByDescending { it.first }?.take(112)?.toMap().orEmpty()
                    SmartRotation(row.optBoolean("locked"), choices)
                } else null
                Tile(kind, target, row.optString("label").take(80), members, position, smart == null && row.optBoolean("rotate"), width, height, kind == TileKind.PREVIEW && row.optBoolean("actions"), actionMembers,
                    if (kind == TileKind.STACK && row.has("rotationHour")) row.getLong("rotationHour") else null, smart)
            }
            if (strict) decoded.getOrThrow() else decoded.getOrNull()
        }
    }
    val tiles = read("tiles", HOME_LIMIT)
    val dock = read("dock", 6)
    val pages = json.optJSONArray("pages")
    var count = 0
    val breaks = (0 until (pages?.length() ?: 0)).mapNotNull { i ->
        val page = pages!!.optJSONObject(i)
        if (page?.optString("kind") != HomePageKind.GRID.name) {
            require(!strict)
            null
        } else {
            val size = page.getInt("size")
            require(size >= 0 && (!strict || size <= tiles.size - count))
            count += size
            count
        }
    }.dropLast(1)
    if (strict) {
        require(pages == null || count == tiles.size)
        require(tiles.distinctBy { it.key }.size == tiles.size && dock.distinctBy { it.key }.size == dock.size)
    }
    return HomeLayout(tiles, dock, breaks).normalized()
}
