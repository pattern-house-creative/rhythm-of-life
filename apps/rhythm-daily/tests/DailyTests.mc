import Toybox.Application;
import Toybox.Graphics;
import Toybox.Time;
import Toybox.Test;
import Toybox.Lang;
(:test)
function dailyViewsOnTarget(logger as Test.Logger) as Boolean {
    var now = Time.now().value();
    var data = {"title"=>"A synthetic focus for today", "detail"=>"Open the note for the fictional check.",
        "checked"=>now, "asOf"=>now-600, "expires"=>now+600};
    Application.Storage.setValue("summary",data);
    var app = Application.getApp() as RhythmWidget;
    var glance = app.getGlanceView()[0];
    var small = new Graphics.BufferedBitmap({:width=>180,:height=>64});
    glance.onUpdate(small.getDc());
    var detail = app.getInitialView()[0];
    var full = new Graphics.BufferedBitmap({:width=>280,:height=>280});
    detail.onUpdate(full.getDc());
    return true;
}

(:test)
function dailyOfflineAndReturn(logger as Test.Logger) as Boolean {
    var now = 1750000000;
    var data = {"title"=>"A fictional focus", "detail"=>"A short detail", "checked"=>now, "asOf"=>now-180, "expires"=>now+900};
    var cached = SummaryCache.receive(null,200,data,now);
    Test.assert(SummaryCache.usable(cached,now));
    var lost = SummaryCache.receive(cached,-1,null,now+1);
    Test.assert(lost["offline"] == true && lost["asOf"] == now-180);
    Test.assert(!SummaryCache.usable(lost,now+900));
    var newer = {"title"=>"No insight today","detail"=>"","checked"=>now+1000,"asOf"=>now+1000,"expires"=>now+86400};
    var next = SummaryCache.receive(lost,200,newer,now+1000);
    Test.assertEqual("No insight today",next["title"]);
    Test.assert(!SummaryCache.usable(SummaryCache.receive(next,403,null,now+1000),now+1000));
    return true;
}
