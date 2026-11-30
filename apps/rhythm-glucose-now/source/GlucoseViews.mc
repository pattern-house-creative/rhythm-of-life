import Toybox.Application;
import Toybox.Graphics;
import Toybox.Lang;
import Toybox.System;
import Toybox.Time;
import Toybox.Timer;
import Toybox.WatchUi;

(:glance)
module GlucoseDisplay {
    function stored() as Dictionary? {
        var record = Application.Storage.getValue("summary");
        return record instanceof Dictionary ? record : null;
    }

    function status(record as Dictionary?, frame as GlucoseView, connected as Boolean, now as Number) as String {
        if (record != null && record["setup"] == true) { return "Set up relay"; }
        if (frame.kind == Glucose.KIND_FRESH) { return "Fresh"; }
        if (frame.kind == Glucose.KIND_STALE || frame.kind == Glucose.KIND_TOO_OLD) {
            var fetched = record["fetched"];
            var unsynced = !connected || record["offline"] == true || !(fetched instanceof Number) ||
                now - fetched >= Glucose.NO_SYNC_AFTER_S;
            return unsynced ? "Stale/no sync" : "Stale";
        }
        if (frame.kind == Glucose.KIND_NO_SYNC) { return "No sync"; }
        return record == null ? "Open to sync" : "No data";
    }

    // Draw chevrons rather than relying on Unicode coverage of a watch font.
    function reading(dc as Graphics.Dc, x as Number, y as Number, font, frame as GlucoseView, scale as Number) as Number {
        var value = frame.value != null ? frame.value : "--";
        dc.setColor(frame.colour, Graphics.COLOR_TRANSPARENT);
        dc.drawText(x,y,font,value,Graphics.TEXT_JUSTIFY_LEFT);
        x += dc.getTextWidthInPixels(value,font) + 3;
        if (frame.arrows > 0 && frame.kind == Glucose.KIND_FRESH) {
            var mid = y + dc.getFontHeight(font)/2 - (frame.arrows-1)*2*scale;
            dc.setPenWidth(2);
            for (var i = 0; i < frame.arrows; i++) {
                var dy = frame.up ? -2*scale : 2*scale;
                dc.drawLine(x,mid,x+3*scale,mid+dy);
                dc.drawLine(x+3*scale,mid+dy,x+6*scale,mid);
                mid += 4*scale;
            }
            dc.setPenWidth(1);
            x += 6*scale + 3;
        }
        return x;
    }
}

(:glance)
class SummaryGlance extends WatchUi.GlanceView {
    function initialize() { GlanceView.initialize(); }
    function onUpdate(dc as Graphics.Dc) as Void {
        var data = GlucoseDisplay.stored();
        var connected = System.getDeviceSettings().phoneConnected;
        var now = Time.now().value();
        var frame = Glucose.frame(data,now,Glucose.STALE_AFTER_S,connected);
        var status = GlucoseDisplay.status(data,frame,connected,now);
        var small = Graphics.FONT_XTINY;
        dc.setColor(Graphics.COLOR_WHITE,Graphics.COLOR_BLACK);
        dc.clear();
        var title = WristFeature.NAME + "  " + status;
        if (dc.getTextWidthInPixels(title,small) > dc.getWidth()-4) { title = WristFeature.SHORT_NAME + "  " + status; }
        if (dc.getTextWidthInPixels(title,small) > dc.getWidth()-4) { title = status; }
        dc.drawText(2,0,small,title,Graphics.TEXT_JUSTIFY_LEFT);
        var y = dc.getFontHeight(small);
        var x = GlucoseDisplay.reading(dc,2,y,Graphics.FONT_TINY,frame,1);
        dc.setColor(Graphics.COLOR_LT_GRAY,Graphics.COLOR_TRANSPARENT);
        var age = frame.meta2 != null ? frame.meta2 : "";
        var meta = frame.value != null ? "mg/dL  " + age : age;
        if (dc.getTextWidthInPixels(meta,small) > dc.getWidth()-x) { meta = age; }
        dc.drawText(x,y+1,small,meta,Graphics.TEXT_JUSTIFY_LEFT);
    }
}

class SummaryDetail extends WatchUi.View {
    private var _request;
    private var _timer as Timer.Timer?;
    function initialize() { View.initialize(); }
    function onShow() as Void {
        tick();
        _timer = new Timer.Timer();
        _timer.start(method(:tick),60000,true);
    }
    function onHide() as Void {
        if (_timer != null) { _timer.stop(); _timer = null; }
    }
    function tick() as Void {
        WatchUi.requestUpdate();
        if (_request == null) {
            _request = new SummaryRequest(method(:finished));
            _request.start();
        }
    }
    function finished() as Void { _request = null; WatchUi.requestUpdate(); }

    function onUpdate(dc as Graphics.Dc) as Void {
        var data = GlucoseDisplay.stored();
        var connected = System.getDeviceSettings().phoneConnected;
        var now = Time.now().value();
        var frame = Glucose.frame(data,now,Glucose.STALE_AFTER_S,connected);
        var state = GlucoseDisplay.status(data,frame,connected,now);
        var cx = dc.getWidth()/2;
        var font = Graphics.FONT_XTINY;
        dc.setColor(Graphics.COLOR_WHITE,Graphics.COLOR_BLACK);
        dc.clear();
        dc.setColor(0x55CCCC,Graphics.COLOR_TRANSPARENT);
        dc.drawText(cx,26,Graphics.FONT_TINY,WristFeature.NAME,Graphics.TEXT_JUSTIFY_CENTER);
        var value = frame.value != null ? frame.value : "--";
        var units = frame.value != null ? "mg/dL" : "";
        var w = dc.getTextWidthInPixels(value,Graphics.FONT_LARGE) + 3 + dc.getTextWidthInPixels(units,font);
        if (frame.arrows > 0 && frame.kind == Glucose.KIND_FRESH) { w += 15; }
        var x = GlucoseDisplay.reading(dc,cx-w/2,53,Graphics.FONT_LARGE,frame,2);
        dc.setColor(Graphics.COLOR_WHITE,Graphics.COLOR_TRANSPARENT);
        dc.drawText(x,72,font,units,Graphics.TEXT_JUSTIFY_LEFT);
        var meta = state;
        if (frame.meta2 != null) { meta += "  /  " + frame.meta2; }
        var metaFont = dc.getTextWidthInPixels(meta,Graphics.FONT_TINY) <= dc.getWidth()-28 ? Graphics.FONT_TINY : font;
        dc.drawText(cx,105,metaFont,meta,Graphics.TEXT_JUSTIFY_CENTER);
        if (frame.value != null && data != null && SummaryCache.validChart(data["chart"],data["observed"],data["mgdl"])) {
            drawChart(dc,data["chart"],data["observed"]);
        } else {
            dc.setColor(Graphics.COLOR_LT_GRAY,Graphics.COLOR_TRANSPARENT);
            dc.drawText(cx,165,font,"History unavailable",Graphics.TEXT_JUSTIFY_CENTER);
        }
        dc.setColor(Graphics.COLOR_LT_GRAY,Graphics.COLOR_TRANSPARENT);
        dc.drawText(cx,235,font,"Information only",Graphics.TEXT_JUSTIFY_CENTER);
    }

    private function drawChart(dc as Graphics.Dc, points as Array<Array<Number>>, observed as Number) as Void {
        var low = points[0][1], high = low;
        for (var i=1; i<points.size(); i++) {
            var value = points[i][1];
            if (value < low) { low=value; }
            if (value > high) { high=value; }
        }
        var left=66, right=233, top=145, bottom=196;
        dc.setColor(Graphics.COLOR_LT_GRAY,Graphics.COLOR_TRANSPARENT);
        dc.drawText(left-5,top-7,Graphics.FONT_XTINY,high.toString(),Graphics.TEXT_JUSTIFY_RIGHT);
        if (low != high) { dc.drawText(left-5,bottom-12,Graphics.FONT_XTINY,low.toString(),Graphics.TEXT_JUSTIFY_RIGHT); }
        dc.drawText(left,bottom+5,Graphics.FONT_XTINY,"-1h",Graphics.TEXT_JUSTIFY_LEFT);
        dc.drawText(right,bottom+5,Graphics.FONT_XTINY,"Sample",Graphics.TEXT_JUSTIFY_RIGHT);
        dc.setColor(0x555555,Graphics.COLOR_TRANSPARENT);
        dc.drawLine(left,top,right,top);
        dc.drawLine(left,bottom,right,bottom);
        dc.setColor(0x55CCCC,Graphics.COLOR_TRANSPARENT);
        var prevX=0, prevY=0;
        for (var n=0; n<points.size(); n++) {
            var point = points[n];
            var x = right - (observed-point[0])*(right-left)/3600;
            var y = high == low ? top : bottom - (point[1]-low)*(bottom-top)/(high-low);
            if (n>0 && point[0]-points[n-1][0] <= 450) { dc.drawLine(prevX,prevY,x,y); }
            dc.fillCircle(x,y,2);
            prevX=x;
            prevY=y;
        }
    }
}
