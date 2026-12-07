package io.github.pattern_house_creative.rhythm.launcher

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import java.io.File
import java.util.concurrent.Executor
import java.util.concurrent.Executors

/**
 * How each open page looked when it was last left, by its card ([ReaderPage.document]): in memory, and as one small file
 * each in this app's private cache, for a page whose process Android ended. Android shows an app's icon then, not its own
 * picture of the card. A file's name says nothing of the page, and no file is made for the household's sign-in.
 *
 * What is kept is decided on the main thread, where all of this is called. The files follow on one thread of their own, in
 * the same order, so a picture forgotten here is neither read again nor left behind by a write that was still on its way.
 */
internal class PagePictures(private val disk: Executor = Executors.newSingleThreadExecutor { Thread(it, "page-pictures") }) {
    private class Picture(val url: String, val bitmap: Bitmap)
    /** The one taken last at the end. */
    private val shown = LinkedHashMap<String, Picture>()
    /** Each card's file. The folder is read once, when the app starts, and only written from then on. */
    private val files = mutableMapOf<String, String>()
    private var folder: File? = null

    /**
     * The files an earlier process of the app left for pages still [open] count from now on. A card swiped away while the app
     * did not run took none with it: its file is gone before any picture is shown.
     */
    fun follow(context: Context, open: List<ReaderPage>) {
        val left = File(context.cacheDir, FOLDER).also { folder = it }
        val cards = open.mapTo(mutableSetOf()) { key(it) }
        left.listFiles()?.forEach { file ->
            val card = file.name.substringBefore('-')
            if (card in cards && !file.name.endsWith(PART)) files[card] = file.name else file.delete()
        }
    }

    fun of(page: ReaderPage): Bitmap? {
        shown[page.document]?.takeIf { it.url == page.url }?.let { return it.bitmap }
        val file = files[key(page)]?.takeIf { it == name(page) } ?: return null
        return runCatching { BitmapFactory.decodeFile(File(folder, file).path) }.getOrNull()?.also { remember(page, it) }
    }

    fun keep(page: ReaderPage, picture: Bitmap) {
        remember(page, picture)
        val name = name(page)
        val folder = folder ?: return
        val before = files.put(key(page), name)
        disk.execute {
            runCatching {
                folder.mkdirs()
                if (before != null && before != name) File(folder, before).delete()
                // Whole or not at all: the process may end at any moment, which is what this file is for.
                val part = File(folder, name + PART)
                part.outputStream().use { picture.compress(Bitmap.CompressFormat.JPEG, 85, it) }
                part.renameTo(File(folder, name))
            }
        }
    }

    /** The pages that are open: every other picture goes. */
    fun only(open: List<ReaderPage>) {
        shown.keys.retainAll(open.mapTo(mutableSetOf()) { it.document })
        if (!files.keys.retainAll(open.mapTo(mutableSetOf()) { key(it) })) return
        val folder = folder ?: return
        val left = files.values.toSet()
        disk.execute { folder.listFiles()?.filterNot { it.name in left }?.forEach { it.delete() } }
    }

    fun forget() {
        shown.clear(); files.clear()
        val folder = folder ?: return
        disk.execute { folder.deleteRecursively() }
    }

    private fun remember(page: ReaderPage, picture: Bitmap) {
        shown.remove(page.document)
        shown[page.document] = Picture(page.url, picture)
        if (shown.size > IN_MEMORY) shown.remove(shown.keys.first())
    }
    private fun key(page: ReaderPage) = page.document.substringAfter(':')
    /** The card, and the page in it: the sky's can show another star. */
    private fun name(page: ReaderPage) = key(page) + "-" + java.security.MessageDigest.getInstance("SHA-256")
        .digest(page.url.toByteArray(Charsets.UTF_8)).take(8).joinToString("") { "%02x".format(it) }

    companion object {
        /** A picture's longer side in pixels, whatever the phone's: about 2 MB each in memory, some 100 KB as a file. */
        const val SIDE = 1024
        const val FOLDER = "open-pages"
        private const val PART = ".part"
        private const val IN_MEMORY = 10
    }
}
