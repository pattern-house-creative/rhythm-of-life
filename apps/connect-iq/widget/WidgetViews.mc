import Toybox.Application;
import Toybox.Graphics;
import Toybox.Lang;
import Toybox.System;
import Toybox.Time;
import Toybox.Time.Gregorian;
import Toybox.WatchUi;

(:glance)
module WristDisplay {
    function fit(dc, value as String, width as Number, font) as String {
        if (dc.getTextWidthInPixels(value,font) <= width) { return value; }
        var count = value.length();
        while (count > 0 && dc.getTextWidthInPixels(value.substring(0,count)+"...",font) > width) { count--; }
        return value.substring(0,count)+"...";
    }
    function timeOf(seconds as Number) as String {
        var info = Gregorian.info(new Time.Moment(seconds), Time.FORMAT_SHORT);
        return info.hour.format("%02d")+":"+info.min.format("%02d");
    }
    function render(dc as Graphics.Dc, glance as Boolean) as Void {
        var record = Application.Storage.getValue("summary");
        var data = record instanceof Dictionary ? record : null;
        var now = Time.now().value();
        var usable = SummaryCache.usable(data, now);
        var offline = !System.getDeviceSettings().phoneConnected || (data != null && data["offline"] == true);
        var title = "Open to refresh", detail = "", status = "Open to sync";
        if (usable) {
            title = data["title"] as String;
            detail = data["detail"] as String;
            var cached = now - data["checked"] >= 2700;
            status = (offline ? "Offline " : cached ? "Cached " : "As of ") + timeOf(data["asOf"]);
        } else if (data != null && data["setup"] == true) { title = "Set up Rhythm"; status = "Check settings"; }
        else if (offline) { title = "Offline"; status = "Open to retry"; }
        else if (!glance) { title = "Waiting for sync"; status = "Check relay settings"; }
        var width = dc.getWidth(), height = dc.getHeight();
        var font = Graphics.FONT_XTINY;
        dc.setColor(Graphics.COLOR_WHITE,Graphics.COLOR_BLACK);
        dc.clear();
        if (glance) {
            var header = offline ? status + "  " + WristFeature.NAME : WristFeature.NAME + "  " + status;
            dc.drawText(2,0,font,fit(dc,header,width-4,font),Graphics.TEXT_JUSTIFY_LEFT);
            dc.drawText(2,dc.getFontHeight(font),Graphics.FONT_TINY,
                fit(dc,title,width-4,Graphics.FONT_TINY),Graphics.TEXT_JUSTIFY_LEFT);
            return;
        }
        var cx = width/2;
        dc.setColor(0x55CCCC, Graphics.COLOR_TRANSPARENT);
        dc.drawText(cx,height*12/100,font,WristFeature.NAME,Graphics.TEXT_JUSTIFY_CENTER);
        dc.setColor(Graphics.COLOR_WHITE,Graphics.COLOR_TRANSPARENT);
        drawLines(dc,title,cx,height*24/100,width*82/100,Graphics.FONT_SMALL,2);
        if (usable && data.hasKey("recovery")) {
            var recovery = data["recovery"], sync = data["sync"];
            drawLines(dc,detail,cx,height*46/100,width*86/100,font,2);
            if (recovery instanceof String) {
                dc.drawText(cx,height*63/100,font,fit(dc,recovery,width*82/100,font),Graphics.TEXT_JUSTIFY_CENTER);
            }
            if (sync instanceof String) {
                dc.drawText(cx,height*71/100,font,fit(dc,sync,width*80/100,font),Graphics.TEXT_JUSTIFY_CENTER);
            }
        } else {
            drawLines(dc,detail,cx,height*48/100,width*86/100,font,3);
        }
        dc.setColor(Graphics.COLOR_LT_GRAY,Graphics.COLOR_TRANSPARENT);
        dc.drawText(cx,height*80/100,font,status,Graphics.TEXT_JUSTIFY_CENTER);
    }
    function drawLines(dc, text as String, x as Number, y as Number, width as Number, font, lines as Number) as Void {
        var remaining = text;
        for (var row=0; row<lines && remaining.length()>0; row++) {
            var line = fit(dc,remaining,width,font);
            if (!line.equals(remaining) && row < lines-1) {
                var end = line.length()-3;
                var space = end;
                while (space>0 && !remaining.substring(space-1,space).equals(" ")) { space--; }
                if (space>0) { end=space; }
                line=remaining.substring(0,end);
                remaining=remaining.substring(end,remaining.length());
            } else { remaining=""; }
            dc.drawText(x,y,font,line,Graphics.TEXT_JUSTIFY_CENTER);
            y += dc.getFontHeight(font);
        }
    }
}

(:glance)
class SummaryGlance extends WatchUi.GlanceView {
    function initialize() { GlanceView.initialize(); }
    function onUpdate(dc as Graphics.Dc) as Void { WristDisplay.render(dc,true); }
}

class SummaryDetail extends WatchUi.View {
    private var _request;
    function initialize() { View.initialize(); }
    function onShow() as Void {
        _request = new SummaryRequest(method(:finished));
        _request.start();
    }
    function finished() as Void { _request = null; WatchUi.requestUpdate(); }
    function onUpdate(dc as Graphics.Dc) as Void { WristDisplay.render(dc,false); }
}
