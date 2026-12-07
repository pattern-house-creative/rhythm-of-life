package io.github.pattern_house_creative.rhythm.launcher

import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File

class ServiceWorkersTest {
    @get:Rule val folder = TemporaryFolder()

    private fun kept(path: String) = File(folder.root, path).apply { parentFile!!.mkdirs(); writeText("kept") }

    @Test fun removesEveryServiceWorkerAndItsFilesAndNothingElse() {
        val workers = listOf("Default/Service Worker/Database/000003.log", "Default/Service Worker/ScriptCache/index",
            "Default/Service Worker/CacheStorage/0a1b/2c3d/index", "Service Worker/Database/CURRENT").map(::kept)
        val others = listOf("Default/Cookies", "Default/Local Storage/leveldb/000003.log", "Cookies", "webview_data.lock").map(::kept)
        removeServiceWorkers(folder.root)
        assertTrue(workers.none { it.exists() })
        assertFalse(File(folder.root, "Default/Service Worker").exists())
        assertTrue(others.all { it.readText() == "kept" })
        // Again, as at every later start, and on a phone where WebView has not run yet.
        removeServiceWorkers(folder.root)
        removeServiceWorkers(File(folder.root, "app_webview"))
        assertTrue(others.all { it.exists() })
        assertFalse(File(folder.root, "app_webview").exists())
    }

    @Test fun knowsAServiceWorkersScriptByTheBrowsersOwnHeader() {
        assertTrue(isServiceWorkerScript(mapOf("Accept" to "*/*", "Service-Worker" to "script")))
        assertTrue(isServiceWorkerScript(mapOf("service-worker" to "script")))
        assertFalse(isServiceWorkerScript(mapOf("Accept" to "*/*", "Sec-Fetch-Dest" to "script")))
        assertFalse(isServiceWorkerScript(emptyMap()))
    }
}
