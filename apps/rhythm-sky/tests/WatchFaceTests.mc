import Toybox.ActivityMonitor;
import Toybox.Graphics;
import Toybox.Lang;
import Toybox.Test;

(:test)
function privateRelayAuthority(logger as Test.Logger) as Boolean {
    Test.assert(RhythmRelay.validHost("watch.example"));
    Test.assert(RhythmRelay.validHost("watch.example:8444"));
    Test.assert(RhythmRelay.validHost("watch.example:65535"));
    var bad = ["", ":443", "watch:", "watch:0", "watch:65536", "watch:12:34",
               "watch:abc", "user@watch:443", "watch:443/path", "watch?key", "watch#section"];
    for (var i = 0; i < bad.size(); i++) {
        Test.assert(!RhythmRelay.validHost(bad[i]));
    }
    return true;
}

(:test)
function glucoseAgeAndSync(logger as Test.Logger) as Boolean {
    var now = 1750000000;
    var record = Sample.record(now, 0) as Dictionary;
    record["fetched"] = now - 899;
    record["observed"] = now - 1200;
    var fresh = Glucose.view(record, now);
    Test.assertEqual(Glucose.KIND_FRESH, fresh.kind);
    Test.assertEqual("DEMO", fresh.meta1);
    Test.assertEqual("20 min", fresh.meta2);
    Test.assertEqual(1, fresh.arrows);

    record["fetched"] = now - 900;
    var noSync = Glucose.view(record, now);
    Test.assertEqual(Glucose.KIND_NO_SYNC, noSync.kind);
    Test.assertEqual("128", noSync.value);
    Test.assertEqual(1, noSync.arrows);

    record["observed"] = now - 1201;
    var stale = Glucose.view(record, now);
    Test.assertEqual(Glucose.KIND_STALE, stale.kind);
    Test.assertEqual(Layout.SOFT, stale.colour);
    Test.assertEqual(0, stale.arrows);

    record["observed"] = now - 3600;
    var old = Glucose.view(record, now);
    Test.assertEqual(Glucose.KIND_TOO_OLD, old.kind);
    Test.assertEqual("1 hr", old.meta2);
    Test.assert(old.value == null);
    return true;
}

(:test)
function glucoseLimitsAndMissingData(logger as Test.Logger) as Boolean {
    var now = 1750000000;
    var record = Sample.record(now, 3) as Dictionary;
    var high = Glucose.view(record, now);
    Test.assertEqual(">400", high.value);
    Test.assertEqual(Layout.VERY_HIGH, high.colour);
    Test.assertEqual(0, high.arrows);

    record["mgdl"] = 40;
    record["limit"] = "<";
    var low = Glucose.view(record, now);
    Test.assertEqual("<40", low.value);
    Test.assertEqual(Layout.VERY_LOW, low.colour);

    record["observed"] = now + 61;
    Test.assertEqual(Glucose.KIND_NO_DATA, Glucose.view(record, now).kind);
    record["observed"] = now;
    record["source"] = "unavailable";
    Test.assertEqual(Glucose.KIND_NO_DATA, Glucose.view(record, now).kind);
    Test.assertEqual(Glucose.KIND_NO_DATA, Glucose.view(null, now).kind);
    return true;
}

(:test)
function relayCacheTransitions(logger as Test.Logger) as Boolean {
    var now = 1750000000;
    var packet = {"source"=>"available", "observed"=>now-400, "mgdl"=>121, "trend"=>"up", "arrows"=>1};
    var cache = receivedGlucose(null, 200, packet, now);
    var reread = receivedGlucose(cache, 200, packet, now+200);
    Test.assertEqual(now-400, reread["observed"]);
    Test.assertEqual(Glucose.KIND_STALE, Glucose.frame(reread, now+200, 300, true).kind);
    Test.assertEqual(Glucose.KIND_NO_SYNC, Glucose.frame(reread, now+200, 1200, false).kind);
    var failed = receivedGlucose(reread, -1, null, now+250);
    Test.assertEqual(now+200, failed["fetched"]);
    Test.assertEqual(Glucose.KIND_NO_SYNC, Glucose.view(failed, now+250).kind);
    Test.assert(Glucose.view(receivedGlucose(cache, 401, null, now), now).value == null);
    Test.assert(Glucose.view(receivedGlucose(cache, 200, {"source"=>"missing"}, now), now).value == null);
    packet["observed"] = now+1;
    var invalid = receivedGlucose(cache, 200, packet, now);
    Test.assert(Glucose.view(invalid, now+60).value == null);
    packet["observed"] = now;
    packet["mgdl"] = 40;
    packet["limit"] = "<";
    Test.assertEqual("<40", Glucose.view(receivedGlucose(cache,200,packet,now),now).value);
    return true;
}

(:test)
function faceDrawsOnTarget(logger as Test.Logger) as Boolean {
    var canvas = new Graphics.BufferedBitmap({:width=>280,:height=>280,:palette=>[0,0xffffff,0xaaaaaa,0xffaa55]});
    var dc = canvas.getDc();
    var face = new RhythmSkyView();
    face.onLayout(dc);
    face.onUpdate(dc);
    return true;
}

(:test)
function nativeFormatting(logger as Test.Logger) as Boolean {
    Test.assertEqual("00:05", Format.time(0, 5, true));
    Test.assertEqual("12:05", Format.time(0, 5, false));
    Test.assertEqual("12:05", Format.time(12, 5, false));
    Test.assertEqual("7:05", Format.time(19, 5, false));
    Test.assertEqual("8,214 STEPS", Format.steps(8214));
    Test.assertEqual("123K STEPS", Format.steps(123456));
    Test.assert(!Native.valid(ActivityMonitor.INVALID_HR_SAMPLE));
    return true;
}
