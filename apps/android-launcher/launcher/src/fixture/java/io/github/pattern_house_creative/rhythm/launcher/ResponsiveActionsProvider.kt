package io.github.pattern_house_creative.rhythm.launcher

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.RemoteViews

/** A real RemoteViews provider for device tests. Both dimensions govern the wide action layout. */
class ResponsiveActionsProvider : AppWidgetProvider() {
    override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
        for (id in ids) render(context, manager, id, manager.getAppWidgetOptions(id))
    }

    override fun onAppWidgetOptionsChanged(context: Context, manager: AppWidgetManager, id: Int, options: Bundle) {
        render(context, manager, id, options)
    }

    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == "fixture.WIDGET_ACTION") {
            val action = intent.getStringExtra("action") ?: return
            context.getSharedPreferences("fixture-widget-actions", Context.MODE_PRIVATE)
                .edit().putString(intent.getIntExtra("widget", -1).toString(), action).apply()
        } else super.onReceive(context, intent)
    }

    private fun render(context: Context, manager: AppWidgetManager, id: Int, options: Bundle) {
        val wide = options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_WIDTH) >= 240 &&
            options.getInt(AppWidgetManager.OPTION_APPWIDGET_MIN_HEIGHT) >= 62
        val views = RemoteViews(context.packageName, R.layout.responsive_actions)
        val actions = mapOf(R.id.type_action to "Type", R.id.voice_action to "Voice",
            R.id.camera_action to "Camera", R.id.files_action to "Files")
        for ((view, action) in actions) {
            views.setViewVisibility(view, if (wide || action == "Voice") View.VISIBLE else View.GONE)
            val intent = Intent(context, ResponsiveActionsProvider::class.java).setAction("fixture.WIDGET_ACTION")
                .putExtra("widget", id).putExtra("action", action)
                .setData(android.net.Uri.parse("fixture://widget/$id/$action"))
            views.setOnClickPendingIntent(view, PendingIntent.getBroadcast(context, 0, intent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE))
        }
        manager.updateAppWidget(id, views)
    }
}
