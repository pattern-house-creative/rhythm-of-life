import Toybox.Lang;
import Toybox.Application;
import Toybox.Graphics;
import Toybox.Time;
import Toybox.Test;

(:test)
function trainingViewsOnTarget(logger as Test.Logger) as Boolean {
    var now = Time.now().value();
    var data = {"title"=>"Plan: Bike 20 km", "detail"=>"Logged: Ride 20 km", "recovery"=>"Resting HR 60 bpm",
        "sync"=>"Sync 17 Oct, 09:30", "checked"=>now, "asOf"=>now-120, "expires"=>now+300};
    Application.Storage.setValue("summary",data);
    var app = Application.getApp() as RhythmWidget;
    var small = new Graphics.BufferedBitmap({:width=>180,:height=>64});
    app.getGlanceView()[0].onUpdate(small.getDc());
    var full = new Graphics.BufferedBitmap({:width=>280,:height=>280});
    app.getInitialView()[0].onUpdate(full.getDc());
    return true;
}

(:test)
function planLogOfflineAndRest(logger as Test.Logger) as Boolean {
    var now = 1750000000;
    var planned = {"title"=>"Plan: Bike 20 km","detail"=>"None logged","checked"=>now,"asOf"=>now,"expires"=>now+60};
    var current = SummaryCache.receive(null,200,planned,now);
    Test.assertEqual("None logged",current["detail"]);
    var recorded = {"title"=>"Plan: Bike 20 km","detail"=>"Logged: Ride","checked"=>now+10,"asOf"=>now+10,"expires"=>now+60};
    current = SummaryCache.receive(current,200,recorded,now+10);
    Test.assertEqual("Plan: Bike 20 km",current["title"]);
    Test.assertEqual("Logged: Ride",current["detail"]);
    current = SummaryCache.receive(current,-1,null,now+20);
    Test.assert(current["offline"] == true);
    Test.assert(!SummaryCache.usable(current,now+60));
    var rest = {"title"=>"Plan: Rest","detail"=>"None logged","checked"=>now+70,"asOf"=>now+70,"expires"=>now+86400};
    Test.assertEqual("Plan: Rest",SummaryCache.receive(current,200,rest,now+70)["title"]);
    return true;
}
