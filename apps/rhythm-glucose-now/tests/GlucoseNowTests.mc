import Toybox.Application;
import Toybox.Graphics;
import Toybox.Lang;
import Toybox.Test;
import Toybox.Time;

(:test)
function observationAgeAcrossReplay(logger as Test.Logger) as Boolean {
    var now = 1750000000;
    var packet = RhythmRelay.packet(now);
    var cache = SummaryCache.receive(null,200,packet,now);
    var observed = packet["observed"];
    var replay = SummaryCache.receive(cache,200,packet,observed+1201);
    var stale = Glucose.view(replay,observed+1201);
    Test.assertEqual("20 min",stale.meta2);
    Test.assertEqual(Glucose.KIND_STALE,stale.kind);
    Test.assert(stale.arrows == 0);
    Test.assertEqual("Stale",GlucoseDisplay.status(replay,stale,true,observed+1201));
    Test.assertEqual("Stale/no sync",GlucoseDisplay.status(replay,stale,true,observed+2200));
    Test.assert(Glucose.view(replay,observed+3600).value == null);
    var lost = SummaryCache.receive(cache,503,null,now+10);
    Test.assertEqual(Glucose.KIND_NO_SYNC, Glucose.view(lost,now+10).kind);
    Test.assertEqual(observed,lost["observed"]);
    var fresh = SummaryCache.receive(lost,200,packet,now+15);
    Test.assertEqual(Glucose.KIND_FRESH,Glucose.view(fresh,now+15).kind);
    Test.assertEqual(Glucose.KIND_NO_SYNC,Glucose.frame(fresh,now+15,1200,false).kind);
    Test.assertEqual(Glucose.KIND_NO_SYNC,Glucose.view(fresh,now+915).kind);
    return true;
}

(:test)
function invalidMissingAndRevoked(logger as Test.Logger) as Boolean {
    var now = 1750000000;
    var packet = RhythmRelay.packet(now);
    var old = SummaryCache.receive(null,200,packet,now);
    var missing = [{"source"=>"missing"},null,"bad",
        {"source"=>"available","observed"=>now+1,"mgdl"=>126},
        {"source"=>"available","observed"=>0,"mgdl"=>126},
        {"source"=>"available","observed"=>now,"mgdl"=>401},
        {"source"=>"available","observed"=>now,"mgdl"=>120,"limit"=>"<"}];
    for (var i=0; i<missing.size(); i++) {
        var invalid = SummaryCache.receive(old,200,missing[i],now);
        Test.assert(Glucose.view(invalid,now+60).value == null && invalid["chart"] == null);
    }
    var codes = [401,403,502];
    for (var j=0; j<codes.size(); j++) {
        var cleared = SummaryCache.receive(old,codes[j],null,now);
        Test.assert(Glucose.view(cleared,now).value == null && cleared["chart"] == null);
    }
    packet["limit"] = ">";
    packet["mgdl"] = 400;
    var bound = SummaryCache.receive(old,200,packet,now);
    Test.assertEqual(">400",Glucose.view(bound,now).value);
    Test.assert(bound["chart"] == null && Glucose.view(bound,now).arrows == 0);
    return true;
}

(:test)
function historyValidation(logger as Test.Logger) as Boolean {
    var now = 1750000000;
    var packet = RhythmRelay.packet(now);
    var at = packet["observed"];
    Test.assert(SummaryCache.validChart(packet["chart"],at,137));
    var bad = [null, [], [[at,137]], [[at-10,120],[at-10,137]], [[at-10,120],[at+1,137]],
        [[at-3601,120],[at,137]], [[at-10,401],[at,137]], [[at-10,117],[at,110]],
        [[at-10,"bad"],[at,137]], [[at-10,120,1],[at,137]], [false,[at,137]]];
    for (var i=0; i<bad.size(); i++) {
        packet["chart"] = bad[i];
        var record = SummaryCache.receive(null,200,packet,now);
        Test.assert(record["chart"] == null && record["mgdl"] == 137);
    }
    return true;
}

(:test)
class RefreshProbe {
    function done() as Void {}
}

(:test)
function requestCadenceAndFencing(logger as Test.Logger) as Boolean {
    var now = Time.now().value();
    Application.Storage.deleteValue("lastAttempt");
    Application.Storage.deleteValue("summary");
    RhythmRelay.calls = 0;
    var done = new RefreshProbe().method(:done);
    var request = new SummaryRequest(done);
    request.startIfDue(true,true,now);
    request.startIfDue(true,true,now+60);
    request.startIfDue(true,true,now+299);
    Test.assertEqual(1,RhythmRelay.calls);
    request.startIfDue(true,true,now+300);
    Test.assertEqual(2,RhythmRelay.calls);
    request.startIfDue(true,false,now+330);
    Test.assertEqual(2,RhythmRelay.calls);
    var offline = Application.Storage.getValue("summary") as Dictionary;
    Test.assert(offline["offline"] == true);
    request.startIfDue(true,true,now+331);
    Test.assertEqual(3,RhythmRelay.calls);
    RhythmRelay.replyCode = 503;
    request.startIfDue(true,true,now+631);
    Test.assertEqual(4,RhythmRelay.calls);
    request.startIfDue(true,true,now+660);
    Test.assertEqual(4,RhythmRelay.calls);
    RhythmRelay.replyCode = 200;
    RhythmRelay.defer = true;
    request.startIfDue(true,true,now+661);
    Test.assertEqual(5,RhythmRelay.calls);
    var newer = new SummaryRequest(done);
    newer.startIfDue(true,true,now+931);
    newer.received(403,null);
    request.received(200,RhythmRelay.packet(now));
    var denied = Application.Storage.getValue("summary") as Dictionary;
    Test.assert(denied["setup"] == true && denied["chart"] == null);
    (Application.getApp() as RhythmWidget).onSettingsChanged();
    newer.received(200,RhythmRelay.packet(now));
    Test.assert(Application.Storage.getValue("summary") == null);
    RhythmRelay.defer = false;
    return true;
}

(:test)
function targetViewsAndDrawBudget(logger as Test.Logger) as Boolean {
    var now = Time.now().value();
    var app = Application.getApp() as RhythmWidget;
    var glance = app.getGlanceView()[0];
    var detail = app.getInitialView()[0];
    Test.assert(glance instanceof SummaryGlance && detail instanceof SummaryDetail);
    var small = new Graphics.BufferedBitmap({:width=>191,:height=>63});
    var full = new Graphics.BufferedBitmap({:width=>280,:height=>280});
    var packet = RhythmRelay.packet(now);
    var fresh = SummaryCache.receive(null,200,packet,now);
    packet["observed"] = now-1201;
    var stale = SummaryCache.receive(null,200,packet,now);
    var cases = [fresh,stale,{"setup"=>true},{"source"=>"missing"},{"offline"=>true}];
    var requests = RhythmRelay.calls;
    for (var i=0; i<cases.size(); i++) {
        Application.Storage.setValue("summary",cases[i]);
        glance.onUpdate(small.getDc());
        detail.onUpdate(full.getDc());
    }
    Test.assertEqual(requests,RhythmRelay.calls);
    Application.Storage.setValue("summary",fresh);
    Application.Storage.deleteValue("lastAttempt");
    return true;
}
